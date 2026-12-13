using System.Text.Json;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record MonopolyPoolState
{
    public string ModuleId { get; set; } = "";
    public byte MapType { get; set; }
    public byte NextMapType { get; set; }
    public string LastCellId { get; set; } = "None";
    public string LastAwardItemId { get; set; } = "None";
    public int CardPollCount { get; set; }
    public int NewRolePollCount { get; set; }
    public int ExtraPollCount { get; set; }
    public int TotalPollCount { get; set; }
    public bool SelectedCharacter { get; set; }
    public int TenDiceNum { get; set; }
    public string ChooseItemId { get; set; } = "None";
    public List<string> ClaimedGifts { get; set; } = [];
}

public sealed record MonopolyRecordState(
    string ModuleId,
    string ItemId,
    int DiceNum,
    int CellClass,
    string PoolId,
    long Time);

public sealed record BlindBoxPoolState
{
    public string BoxId { get; set; } = "";
    public int DrawsDone { get; set; }
    public Dictionary<string, int> DrawnCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record BlindBoxRecordState(
    string LotteryId,
    string ItemId,
    int DiceNum,
    sbyte GashaponType,
    long Time);

public sealed class PersistentGachaState
{
    public Dictionary<string, MonopolyPoolState> MonopolyPools { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MonopolyRecordState> MonopolyRecords { get; set; } = [];
    public Dictionary<string, BlindBoxPoolState> BlindBoxes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BlindBoxRecordState> BlindBoxRecords { get; set; } = [];
    public List<string> UnlockedDiceSkins { get; set; } = [];
    public string CurrentDiceSkin { get; set; } = "LotteryDiceSkin";
    public bool SkipBlindBoxAnim { get; set; }
    public int RoundIndex { get; set; }
}

public sealed record GachaDrawOutcome(bool Success, string? FailureReason, IReadOnlyList<GachaItemAmount> Rewards);

/// <summary>Executes Gacha/Monopoly, Gashapon machine, and Blind-box draws with durable persistence.</summary>
public sealed class GachaService(MintServerWorld world)
{
    private const string FeatureKey = "gacha.v1";
    private readonly Random _rng = new();

    private PersistentGachaState LoadState(PlayerPersistence persistence)
    {
        PersistentGachaState state;
        if (persistence.Snapshot.Features.TryGetValue(FeatureKey, out var el))
        {
            state = el.Deserialize<PersistentGachaState>() ?? new PersistentGachaState();
        }
        else
        {
            state = new PersistentGachaState();
        }
        EnsureDefaults(state);
        return state;
    }

    private void SaveState(PlayerPersistence persistence, PersistentGachaState state) =>
        persistence.SetFeature(FeatureKey, JsonSerializer.SerializeToElement(state));

    private void EnsureDefaults(PersistentGachaState state)
    {
        foreach (var skin in world.Assets.Gacha.DiceSkins.Values.Where(s => s.IsDefault || s.AutoUnlock))
        {
            if (!state.UnlockedDiceSkins.Contains(skin.SkinId, StringComparer.OrdinalIgnoreCase))
                state.UnlockedDiceSkins.Add(skin.SkinId);
        }
        if (state.UnlockedDiceSkins.Count == 0)
            state.UnlockedDiceSkins.Add("LotteryDiceSkin");
        if (string.IsNullOrWhiteSpace(state.CurrentDiceSkin))
            state.CurrentDiceSkin = state.UnlockedDiceSkins[0];
        foreach (var modId in world.Assets.Gacha.OrderedModuleIds)
        {
            if (!state.MonopolyPools.ContainsKey(modId))
                state.MonopolyPools[modId] = new() { ModuleId = modId };
        }
    }

    public void QueueInitialState(NetworkGuid stateGuid)
    {
        if (world.Profile.UsesReferenceLayouts || world.Player.Persistence is not { } persistence || !stateGuid.Valid)
            return;
        var state = LoadState(persistence);
        var target = world.ActorObject(stateGuid).Rpcs;

        if (world.Profile.TryRpc(MintServerRpc.ClientInitAndReliableLotteryInfo, out var initIdx))
        {
            var mapBytes = BuildMonopolyMapArrayBytes(state);
            var chaseBytes = SocialAndGachaWire.BuildBytes(ms => SocialAndGachaWire.WriteInt32(ms, 0));
            var items = new ParameterWrapperEntry[]
            {
                new(ParameterWrapperType.Array, "FMonopolyMapData", mapBytes),
                new(ParameterWrapperType.Array, "FMonopolyCachedChaseData", chaseBytes),
                SocialAndGachaWire.WrapNameArray(state.UnlockedDiceSkins),
                SocialAndGachaWire.WrapBool(state.SkipBlindBoxAnim),
                SocialAndGachaWire.WrapNameArray([]),
                SocialAndGachaWire.WrapName(state.CurrentDiceSkin),
            };
            target.Add(world.PacketProjection.BuildPlayerRpc(initIdx, w => SocialAndGachaWire.WriteWrapperArray(w, items)));
        }

        if (world.Profile.TryRpc(MintServerRpc.ClientSyncMonopolyLotteryGiftDatas, out var giftIdx))
        {
            var giftBytes = BuildMonopolyGiftArrayBytes(state);
            var items = new ParameterWrapperEntry[]
            {
                new(ParameterWrapperType.Array, "FMonopolyLotteryGiftData", giftBytes),
            };
            target.Add(world.PacketProjection.BuildPlayerRpc(giftIdx, w => SocialAndGachaWire.WriteWrapperArray(w, items)));
        }
    }

    public GachaDrawOutcome HandleGashapon(NetworkGuid stateGuid, int msgType, IReadOnlyList<ParameterWrapperEntry> args)
    {
        var persistence = world.Player.Persistence ?? throw new InvalidOperationException("Gacha requires active player persistence.");
        var catalog = world.Assets.Gacha;
        switch ((GashaponMsgCToS)msgType)
        {
            case GashaponMsgCToS.OpenMainUiOver:
                QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.ActiveGashaponMessage, [SocialAndGachaWire.WrapName("GashaponMachine")]);
                return new(true, null, []);

            case GashaponMsgCToS.Raffle:
            {
                if (args.Count < 2) throw new InvalidDataException("Invalid Gashapon raffle arguments.");
                var isOne = SocialAndGachaWire.UnwrapBool(args[0]);
                var poolId = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (!catalog.GashaponPools.TryGetValue(poolId, out var pool))
                    throw new InvalidDataException($"Unknown Gashapon pool: {poolId}");

                var draws = isOne ? 1 : 10;
                var costQty = isOne ? catalog.GashaponBase.OneCurrencyNum : catalog.GashaponBase.TenCurrencyNum;
                var costId = catalog.GashaponBase.CurrencyId;
                var rewards = new List<GachaItemAmount>(draws);

                var committed = false;
                persistence.Update(data =>
                {
                    if (!TrySpendItem(data, costId, costQty))
                        return;
                    for (var i = 0; i < draws; i++)
                    {
                        var rolled = catalog.RollDrop(pool.DropId, _rng) ?? new(catalog.GashaponBase.ReplacementId, 1);
                        GrantReward(data, rolled.ItemId, rolled.Quantity, rewards);
                    }
                    committed = true;
                });

                if (!committed)
                {
                    QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.SynRaffleFailedResult, [SocialAndGachaWire.WrapName(poolId)]);
                    return new(false, "Insufficient Gashapon currency.", []);
                }

                world.Mail.SyncInventory();
                var rewardNames = rewards.Select(r => r.ItemId).ToArray();
                QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.SynRaffleResult,
                    [SocialAndGachaWire.WrapName(poolId), SocialAndGachaWire.WrapBool(isOne), SocialAndGachaWire.WrapNameArray(rewardNames)]);
                return new(true, null, rewards);
            }

            case GashaponMsgCToS.Recycle:
            {
                if (args.Count < 1) throw new InvalidDataException("Missing recycle item list.");
                var toRecycle = SocialAndGachaWire.UnwrapCycleItems(args[0]);
                if (toRecycle.Count == 0)
                    return new(false, "Empty recycle list.", []);
                var rewards = new List<GachaItemAmount>();
                var committed = false;
                persistence.Update(data =>
                {
                    foreach (var (itemId, qty) in toRecycle)
                    {
                        if (!TrySpendItem(data, itemId, qty))
                            return;
                    }
                    var totalUnits = toRecycle.Sum(x => x.Quantity);
                    var creditQty = Math.Max(1L, checked(totalUnits * catalog.GashaponBase.ReplacementFraction));
                    GrantReward(data, catalog.GashaponBase.ReplacementId, creditQty, rewards);
                    committed = true;
                });
                if (!committed)
                    return new(false, "Insufficient items to recycle.", []);

                world.Mail.SyncInventory();
                QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.SynConfirmSwitch,
                    [SocialAndGachaWire.WrapName(catalog.GashaponBase.ReplacementId)]);
                return new(true, null, rewards);
            }

            default:
                throw new InvalidDataException($"Unknown Gashapon message type {msgType}.");
        }
    }

    public GachaDrawOutcome HandleGashaponLottery(NetworkGuid stateGuid, GashaponLotteryMsgCTS msgType,
        IReadOnlyList<ParameterWrapperEntry> args)
    {
        var persistence = world.Player.Persistence ?? throw new InvalidOperationException("Blind box requires active player persistence.");
        var catalog = world.Assets.Gacha;
        var state = LoadState(persistence);

        switch (msgType)
        {
            case GashaponLotteryMsgCTS.LotteryReq:
            {
                if (args.Count < 2) throw new InvalidDataException("Invalid blind-box draw request.");
                var count = SocialAndGachaWire.UnwrapInt32(args[0]);
                var boxId = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (count is < 1 or > 15 || !catalog.BlindBoxes.TryGetValue(boxId, out var box))
                    throw new InvalidDataException($"Invalid blind-box pool {boxId} or count {count}.");

                if (!state.BlindBoxes.TryGetValue(boxId, out var boxState))
                    state.BlindBoxes[boxId] = boxState = new() { BoxId = boxId };

                var totalAvailable = box.Gifts.Sum(g => Math.Max(0, g.GiftAmount - boxState.DrawnCounts.GetValueOrDefault(g.ItemId)));
                if (totalAvailable <= 0)
                    return new(false, "Blind box exhausted.", []);
                var draws = Math.Min(count, totalAvailable);

                // Compute step price for draws [drawsDone + 1 .. drawsDone + draws] using first matching currency step.
                var costsByItem = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                for (var step = boxState.DrawsDone + 1; step <= boxState.DrawsDone + draws; step++)
                {
                    var pay = box.PaySteps.FirstOrDefault(p => step >= p.MinCount && (p.MaxCount <= 0 || step <= p.MaxCount));
                    if (pay != null && pay.Price > 0)
                    {
                        costsByItem[pay.ItemId] = checked(costsByItem.GetValueOrDefault(pay.ItemId) + pay.Price);
                    }
                }

                // Choose affordable currency tier from PaySteps grouped by ItemId.
                string? chosenCurrency = null;
                long chosenCost = 0;
                var candidateCurrencies = box.PaySteps.Select(p => p.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var currencyId in candidateCurrencies)
                {
                    long totalForCurrency = 0;
                    for (var step = boxState.DrawsDone + 1; step <= boxState.DrawsDone + draws; step++)
                    {
                        var pay = box.PaySteps.FirstOrDefault(p =>
                            string.Equals(p.ItemId, currencyId, StringComparison.OrdinalIgnoreCase)
                            && step >= p.MinCount && (p.MaxCount <= 0 || step <= p.MaxCount));
                        if (pay != null) totalForCurrency += pay.Price;
                    }
                    if (totalForCurrency > 0 && HasItem(persistence.Snapshot, currencyId, totalForCurrency))
                    {
                        chosenCurrency = currencyId;
                        chosenCost = totalForCurrency;
                        break;
                    }
                }
                if (chosenCurrency == null && candidateCurrencies.Length > 0)
                    return new(false, "Insufficient blind-box currency.", []);

                var rewards = new List<GachaItemAmount>();
                var newRecords = new List<BlindBoxRecordState>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                persistence.Update(data =>
                {
                    if (chosenCurrency != null && chosenCost > 0 && !TrySpendItem(data, chosenCurrency, chosenCost))
                        throw new InvalidOperationException("Currency balance changed before commit.");

                    for (var i = 0; i < draws; i++)
                    {
                        var stepIdx = Math.Clamp(boxState.DrawsDone, 0, 14);
                        var eligible = box.Gifts
                            .Select(g => (Gift: g, Rem: Math.Max(0, g.GiftAmount - boxState.DrawnCounts.GetValueOrDefault(g.ItemId)),
                                Weight: g.WeightList.Count > 0 ? g.WeightList[Math.Min(stepIdx, g.WeightList.Count - 1)] : 1))
                            .Where(x => x.Rem > 0 && x.Weight > 0)
                            .ToArray();
                        if (eligible.Length == 0)
                        {
                            eligible = box.Gifts
                                .Select(g => (Gift: g, Rem: Math.Max(0, g.GiftAmount - boxState.DrawnCounts.GetValueOrDefault(g.ItemId)), Weight: 1))
                                .Where(x => x.Rem > 0)
                                .ToArray();
                        }
                        if (eligible.Length == 0) break;

                        var totalWeight = eligible.Sum(x => x.Weight);
                        var pick = _rng.Next(totalWeight);
                        var acc = 0;
                        var selected = eligible[0].Gift;
                        foreach (var candidate in eligible)
                        {
                            acc += candidate.Weight;
                            if (pick < acc) { selected = candidate.Gift; break; }
                        }

                        boxState.DrawsDone++;
                        boxState.DrawnCounts[selected.ItemId] = boxState.DrawnCounts.GetValueOrDefault(selected.ItemId) + 1;
                        GrantReward(data, selected.ItemId, selected.ItemAmount, rewards);
                        newRecords.Add(new(boxId, selected.ItemId, boxState.DrawsDone, (sbyte)box.LotteryType, now));
                    }
                });

                state.BlindBoxRecords.InsertRange(0, newRecords);
                if (state.BlindBoxRecords.Count > 200)
                    state.BlindBoxRecords.RemoveRange(200, state.BlindBoxRecords.Count - 200);
                SaveState(persistence, state);
                world.Mail.SyncInventory();

                QueueBlindBoxRpc(stateGuid, GashaponLotteryMsgSTC.LotteryRec, [
                    SocialAndGachaWire.WrapName(boxId),
                    SocialAndGachaWire.WrapGashaponRecordArray(newRecords.Select(r =>
                        new GashaponLotteryRecordWire(r.ItemId, r.DiceNum, r.GashaponType, r.Time, r.LotteryId, false)).ToArray()),
                ]);
                return new(true, null, rewards);
            }

            case GashaponLotteryMsgCTS.LotteryRecordPageInfoReq:
            {
                if (args.Count < 2) throw new InvalidDataException("Invalid blind-box page info request.");
                var boxId = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                var pageSize = Math.Max(1, SocialAndGachaWire.UnwrapInt32(args[1]));
                var count = state.BlindBoxRecords.Count(r => string.Equals(r.LotteryId, boxId, StringComparison.OrdinalIgnoreCase));
                var pages = Math.Max(1, (count + pageSize - 1) / pageSize);
                QueueBlindBoxRpc(stateGuid, GashaponLotteryMsgSTC.LotteryRecordPageInfoRec,
                    [SocialAndGachaWire.WrapInt32(pages), SocialAndGachaWire.WrapName(boxId)]);
                return new(true, null, []);
            }

            case GashaponLotteryMsgCTS.LotteryRecordReq:
            {
                if (args.Count < 3) throw new InvalidDataException("Invalid blind-box record request.");
                var pageIndex = Math.Max(0, SocialAndGachaWire.UnwrapInt32(args[0]));
                var boxId = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                var pageSize = Math.Clamp(SocialAndGachaWire.UnwrapInt32(args[2]), 1, 50);
                var slice = state.BlindBoxRecords
                    .Where(r => string.Equals(r.LotteryId, boxId, StringComparison.OrdinalIgnoreCase))
                    .Skip(pageIndex * pageSize)
                    .Take(pageSize)
                    .Select(r => new GashaponLotteryRecordWire(r.ItemId, r.DiceNum, r.GashaponType, r.Time, r.LotteryId, false))
                    .ToArray();
                QueueBlindBoxRpc(stateGuid, GashaponLotteryMsgSTC.LotteryRecordRec, [
                    SocialAndGachaWire.WrapInt32(pageIndex),
                    SocialAndGachaWire.WrapName(boxId),
                    SocialAndGachaWire.WrapGashaponRecordArray(slice),
                ]);
                return new(true, null, []);
            }

            case GashaponLotteryMsgCTS.LotteryRecordSkipAnim:
                if (args.Count >= 1)
                {
                    state.SkipBlindBoxAnim = SocialAndGachaWire.UnwrapBool(args[0]);
                    SaveState(persistence, state);
                }
                return new(true, null, []);

            default:
                throw new InvalidDataException($"Unknown blind-box RPC {msgType}.");
        }
    }

    public GachaDrawOutcome HandleMonopoly(NetworkGuid stateGuid, MonopolyRpcMsgCToS msgType,
        IReadOnlyList<ParameterWrapperEntry> args)
    {
        var persistence = world.Player.Persistence ?? throw new InvalidOperationException("Monopoly requires active player persistence.");
        var catalog = world.Assets.Gacha;
        var state = LoadState(persistence);

        switch (msgType)
        {
            case MonopolyRpcMsgCToS.PreRollDiceRequest:
            case MonopolyRpcMsgCToS.RollDiceRequest:
            case MonopolyRpcMsgCToS.ValidationDiceRequest:
            {
                if (args.Count < 2) throw new InvalidDataException("Invalid Monopoly roll arguments.");
                var moduleId = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                var isTen = SocialAndGachaWire.UnwrapBool(args[1]);
                if (!catalog.Modules.TryGetValue(moduleId, out var module))
                    throw new InvalidDataException($"Unknown Monopoly module {moduleId}.");
                if (!state.MonopolyPools.TryGetValue(moduleId, out var poolState))
                    state.MonopolyPools[moduleId] = poolState = new() { ModuleId = moduleId };

                var draws = isTen ? 10 : 1;
                var cost = module.SuperCostItem != null && HasItem(persistence.Snapshot, module.SuperCostItem.ItemId, module.SuperCostItem.Quantity * draws)
                    ? module.SuperCostItem
                    : module.MainCostItem;
                if (cost != null && !HasItem(persistence.Snapshot, cost.ItemId, cost.Quantity * draws))
                {
                    QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.RollDiceFailedResponse, [SocialAndGachaWire.WrapName(moduleId)]);
                    return new(false, "Insufficient Monopoly dice currency.", []);
                }

                var rewards = new List<GachaItemAmount>();
                var rounds = new List<(int RoundIndex, bool Ten, GachaItemAmount Reward, int DiceVal, int GuaranteeCount, byte CellClass)>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                persistence.Update(data =>
                {
                    if (cost != null && !TrySpendItem(data, cost.ItemId, checked(cost.Quantity * draws)))
                        throw new InvalidOperationException("Dice currency changed before commit.");

                    for (var i = 0; i < draws; i++)
                    {
                        poolState.CardPollCount++;
                        poolState.TotalPollCount++;
                        state.RoundIndex++;

                        // Pity curve: hard pity at PoolGuaranteeCount (90), soft pity starting at PoolUpgradeCount (70).
                        var hitSsr = poolState.CardPollCount >= module.PoolGuaranteeCount;
                        if (!hitSsr && poolState.CardPollCount >= module.PoolUpgradeCount)
                        {
                            var pityBoost = 0.008 + (poolState.CardPollCount - module.PoolUpgradeCount + 1) * 0.05;
                            hitSsr = _rng.NextDouble() < pityBoost;
                        }
                        else if (!hitSsr)
                        {
                            hitSsr = _rng.NextDouble() < 0.008;
                        }

                        GachaItemAmount rolled;
                        byte cellClass;
                        if (hitSsr)
                        {
                            poolState.CardPollCount = 0;
                            rolled = catalog.RollDrop(module.GuaranteeDropId, _rng)
                                ?? (module.CharacterIds.Count > 0 ? new(module.CharacterIds[0], 1) : new(catalog.GashaponBase.ReplacementId, 1));
                            cellClass = 50; // EMBCT_Cell_Guarantee
                        }
                        else if (poolState.TotalPollCount % 10 == 0 && !string.IsNullOrWhiteSpace(module.DiceExtraDropId))
                        {
                            poolState.ExtraPollCount++;
                            rolled = catalog.RollDrop(module.DiceExtraDropId, _rng)
                                ?? new(catalog.GashaponBase.ReplacementId, 1);
                            cellClass = 4; // EMBCT_Character_4
                        }
                        else
                        {
                            var normalDrops = module.DropDatas.Where(d => d.CellClass is 5 or 6 or 7).ToArray();
                            var pickDrop = normalDrops.Length > 0 ? normalDrops[_rng.Next(normalDrops.Length)] : null;
                            rolled = (pickDrop != null ? catalog.RollDrop(pickDrop.DropId, _rng) : null)
                                ?? (module.NormalIds.Count > 0 ? new(module.NormalIds[_rng.Next(module.NormalIds.Count)], 1) : new(catalog.GashaponBase.ReplacementId, 1));
                            cellClass = pickDrop?.CellClass ?? 6;
                        }

                        GrantReward(data, rolled.ItemId, rolled.Quantity, rewards);
                        poolState.LastAwardItemId = rolled.ItemId;
                        var diceVal = _rng.Next(1, 7);
                        rounds.Add((state.RoundIndex, isTen, rolled, diceVal, poolState.CardPollCount, cellClass));
                        state.MonopolyRecords.Insert(0, new(moduleId, rolled.ItemId, diceVal, cellClass, module.GuaranteeDropId, now));
                    }
                });

                if (state.MonopolyRecords.Count > 300)
                    state.MonopolyRecords.RemoveRange(300, state.MonopolyRecords.Count - 300);
                SaveState(persistence, state);
                world.Mail.SyncInventory();

                if (msgType == MonopolyRpcMsgCToS.PreRollDiceRequest)
                {
                    QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.PreRollDiceResponse, [SocialAndGachaWire.WrapName(moduleId)]);
                }
                else
                {
                    var roundArrayBytes = BuildMonopolyRoundArrayBytes(moduleId, poolState, rounds);
                    var mapBytes = BuildSingleMonopolyMapBytes(moduleId, module, poolState);
                    QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.RollDiceResponse, [
                        new(ParameterWrapperType.Array, "FMonopolyRoundData", roundArrayBytes),
                        new(ParameterWrapperType.Custom, "FMonopolyMapData", mapBytes),
                        SocialAndGachaWire.WrapName(moduleId),
                        SocialAndGachaWire.WrapBool(false),
                    ]);
                }
                return new(true, null, rewards);
            }

            case MonopolyRpcMsgCToS.LotteryPageInfoRequest:
            {
                var moduleId = args.Count > 0 ? SocialAndGachaWire.UnwrapNameOrString(args[0]) : "";
                var pageSize = args.Count > 1 ? Math.Max(1, SocialAndGachaWire.UnwrapInt32(args[1])) : 5;
                var total = string.IsNullOrWhiteSpace(moduleId)
                    ? state.MonopolyRecords.Count
                    : state.MonopolyRecords.Count(r => string.Equals(r.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase));
                var pages = Math.Max(1, (total + pageSize - 1) / pageSize);
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.LotteryPageInfoResponse,
                    [SocialAndGachaWire.WrapInt32(pages), SocialAndGachaWire.WrapInt32(total)]);
                return new(true, null, []);
            }

            case MonopolyRpcMsgCToS.LotteryRecordRequest:
            {
                var pageIndex = args.Count > 0 ? Math.Max(0, SocialAndGachaWire.UnwrapInt32(args[0])) : 0;
                var moduleId = args.Count > 1 ? SocialAndGachaWire.UnwrapNameOrString(args[1]) : "";
                var pageSize = args.Count > 2 ? Math.Clamp(SocialAndGachaWire.UnwrapInt32(args[2]), 1, 50) : 10;
                var slice = state.MonopolyRecords
                    .Where(r => string.IsNullOrWhiteSpace(moduleId) || string.Equals(r.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase))
                    .Skip(pageIndex * pageSize)
                    .Take(pageSize)
                    .ToArray();
                var recordArrayBytes = BuildMonopolyRecordArrayBytes(slice);
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.LotteryRecordResponse, [
                    SocialAndGachaWire.WrapInt32(pageIndex),
                    new(ParameterWrapperType.Array, "FMonopolyLotteryRecordData", recordArrayBytes),
                ]);
                return new(true, null, []);
            }

            case MonopolyRpcMsgCToS.SendChooseSsrRequest:
            {
                if (args.Count < 2) throw new InvalidDataException("Invalid SendChooseSSR arguments.");
                var moduleId = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                var chosenItem = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (!catalog.Modules.TryGetValue(moduleId, out var module))
                    throw new InvalidDataException($"Unknown Monopoly module {moduleId}.");
                if (!state.MonopolyPools.TryGetValue(moduleId, out var poolState))
                    state.MonopolyPools[moduleId] = poolState = new() { ModuleId = moduleId };
                poolState.SelectedCharacter = true;
                poolState.ChooseItemId = chosenItem;
                SaveState(persistence, state);

                var mapBytes = BuildSingleMonopolyMapBytes(moduleId, module, poolState);
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.SendChooseSsrResponse, [
                    SocialAndGachaWire.WrapName(moduleId),
                    new(ParameterWrapperType.Custom, "FMonopolyMapData", mapBytes),
                ]);
                return new(true, null, []);
            }

            case MonopolyRpcMsgCToS.SetCurDiceSkinRequest:
            {
                if (args.Count < 1) throw new InvalidDataException("Missing dice skin ID.");
                var skinId = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                if (!state.UnlockedDiceSkins.Contains(skinId, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Dice skin {skinId} is not unlocked.");
                state.CurrentDiceSkin = skinId;
                SaveState(persistence, state);
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.SetCurDiceSkinResponse, [SocialAndGachaWire.WrapName(skinId)]);
                return new(true, null, []);
            }

            case MonopolyRpcMsgCToS.NextRoundRequest:
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.NextRoundResponse, []);
                return new(true, null, []);

            case MonopolyRpcMsgCToS.MonopolyEndRequest:
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.RewardResultResponse, []);
                return new(true, null, []);

            case MonopolyRpcMsgCToS.CloseActivityRecordRequest:
            case MonopolyRpcMsgCToS.SaveActivityRecordRequest:
            case MonopolyRpcMsgCToS.ClearActivityRecordRequest:
            case MonopolyRpcMsgCToS.RefreshPoolRedPointRequest:
                return new(true, null, []);

            default:
                throw new InvalidDataException($"Unknown Monopoly RPC {msgType}.");
        }
    }

    private void GrantReward(PlayerData data, string itemId, long quantity, List<GachaItemAmount> outRewards)
    {
        if (string.IsNullOrWhiteSpace(itemId) || itemId == "None" || quantity <= 0) return;

        // Unlock matching character entity if drawn directly by CharacterID ("1019") or card ("CharacterCard_1019").
        var charKey = FindCharacterKey(itemId);
        if (charKey != null)
        {
            if (data.Characters.All(c => !string.Equals(c.Key, charKey, StringComparison.OrdinalIgnoreCase)))
            {
                data.Characters.Add(new()
                {
                    Key = charKey,
                    Slot = checked(data.Characters.Count == 0 ? 1u : data.Characters.Max(c => c.Slot) + 1u),
                });
                outRewards.Add(new(itemId, 1));
                return;
            }
            // Duplicate character grants ExchangeTicket if not already a stackable card.
            if (!itemId.StartsWith("CharacterCard_", StringComparison.OrdinalIgnoreCase))
            {
                AddStackOrCapital(data, "ExchangeTicket", 10);
                outRewards.Add(new("ExchangeTicket", 10));
                return;
            }
        }

        AddStackOrCapital(data, itemId, quantity);
        outRewards.Add(new(itemId, quantity));
    }

    private string? FindCharacterKey(string itemId)
    {
        foreach (var (key, def) in world.Assets.Characters)
        {
            if (string.Equals(def.CharacterId, itemId, StringComparison.OrdinalIgnoreCase))
                return key;
        }
        return null;
    }

    private void AddStackOrCapital(PlayerData data, string itemId, long quantity)
    {
        if (world.Assets.Inventory.Available && world.Assets.Inventory.OrdinarySavedItemId(itemId) is { } canonical)
        {
            BackpackStacks.Add(data, world.Assets.Inventory, canonical, InventoryCatalog.Backpack, quantity);
            return;
        }
        var existing = data.Inventory.FirstOrDefault(i => i.Container == InventoryCatalog.Backpack
            && string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Quantity = checked(existing.Quantity + quantity);
            return;
        }
        var nextId = data.Inventory.Count == 0 ? 1L : data.Inventory.Max(i => i.InstanceId) + 1L;
        data.NextItemId = Math.Max(data.NextItemId, checked(nextId + 1));
        data.Inventory.Add(new()
        {
            InstanceId = nextId,
            Container = InventoryCatalog.Backpack,
            TemplateId = itemId,
            Quantity = quantity,
        });
    }

    private static bool HasItem(PlayerData data, string itemId, long needed)
    {
        if (needed <= 0) return true;
        var total = data.Inventory
            .Where(i => i.Container == InventoryCatalog.Backpack && !i.Locked && string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase))
            .Sum(i => i.Quantity);
        return total >= needed;
    }

    private static bool TrySpendItem(PlayerData data, string itemId, long needed)
    {
        if (needed <= 0) return true;
        if (!HasItem(data, itemId, needed)) return false;
        var remaining = needed;
        foreach (var stack in data.Inventory
            .Where(i => i.Container == InventoryCatalog.Backpack && !i.Locked && string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.InstanceId)
            .ToArray())
        {
            var take = Math.Min(stack.Quantity, remaining);
            stack.Quantity -= take;
            remaining -= take;
            if (stack.Quantity == 0) data.Inventory.Remove(stack);
            if (remaining == 0) break;
        }
        return remaining == 0;
    }

    private void QueueGashaponRpc(NetworkGuid stateGuid, int msgType, ParameterWrapperEntry[] args)
    {
        if (world.Profile.TryRpc(MintServerRpc.ClientGashaponRPC, out var idx))
        {
            world.ActorObject(stateGuid).Rpcs.Add(world.PacketProjection.BuildPlayerRpc(idx, w =>
            {
                w.U32(unchecked((uint)msgType));
                SocialAndGachaWire.WriteWrapperArray(w, args);
            }));
        }
    }

    private void QueueBlindBoxRpc(NetworkGuid stateGuid, GashaponLotteryMsgSTC msgType, ParameterWrapperEntry[] args)
    {
        if (world.Profile.TryRpc(MintServerRpc.ClientGashaponLotteryRpc, out var idx))
        {
            world.ActorObject(stateGuid).Rpcs.Add(world.PacketProjection.BuildPlayerRpc(idx, w =>
            {
                w.Write(2, (byte)msgType);
                SocialAndGachaWire.WriteWrapperArray(w, args);
            }));
        }
    }

    private void QueueMonopolyRpc(NetworkGuid stateGuid, MonopolyRpcMsgSToC msgType, ParameterWrapperEntry[] args)
    {
        if (world.Profile.TryRpc(MintServerRpc.ClientMonopolyRpc, out var idx))
        {
            world.ActorObject(stateGuid).Rpcs.Add(world.PacketProjection.BuildPlayerRpc(idx, w =>
            {
                w.Write(4, (byte)msgType);
                SocialAndGachaWire.WriteWrapperArray(w, args);
            }));
        }
    }

    private byte[] BuildMonopolyMapArrayBytes(PersistentGachaState state) => SocialAndGachaWire.BuildBytes(ms =>
    {
        SocialAndGachaWire.WriteInt32(ms, state.MonopolyPools.Count);
        foreach (var (moduleId, poolState) in state.MonopolyPools)
        {
            world.Assets.Gacha.Modules.TryGetValue(moduleId, out var mod);
            WriteMonopolyMapBody(ms, moduleId, mod, poolState);
            SocialAndGachaWire.WriteTaggedStructEnd(ms);
        }
    });

    private static byte[] BuildSingleMonopolyMapBytes(string moduleId, LotteryModuleDefinition? mod, MonopolyPoolState poolState) =>
        SocialAndGachaWire.BuildBytes(ms =>
        {
            WriteMonopolyMapBody(ms, moduleId, mod, poolState);
            SocialAndGachaWire.WriteTaggedStructEnd(ms);
        });

    private static void WriteMonopolyMapBody(MemoryStream ms, string moduleId, LotteryModuleDefinition? mod, MonopolyPoolState s)
    {
        SocialAndGachaWire.WriteTaggedName(ms, "ModuleID", moduleId);
        SocialAndGachaWire.WriteTaggedEnumByte(ms, "MapType", "EMonopolyMapType", s.MapType);
        SocialAndGachaWire.WriteTaggedName(ms, "LastPlayerCellId", s.LastCellId);
        SocialAndGachaWire.WriteTaggedName(ms, "LastAwardItemId", s.LastAwardItemId);
        SocialAndGachaWire.WriteTaggedEnumByte(ms, "NextMapType", "EMonopolyMapType", s.NextMapType);
        SocialAndGachaWire.WriteTaggedInt32(ms, "CardPollCount", s.CardPollCount);
        SocialAndGachaWire.WriteTaggedInt32(ms, "NewRolePollCount", s.NewRolePollCount);
        SocialAndGachaWire.WriteTaggedInt32(ms, "ExtraPollCount", s.ExtraPollCount);
        SocialAndGachaWire.WriteTaggedInt32(ms, "TotalPollCount", s.TotalPollCount);
        SocialAndGachaWire.WriteTaggedBool(ms, "bSelectedCharacter", s.SelectedCharacter);
        SocialAndGachaWire.WriteTaggedInt32(ms, "TenDiceNum", s.TenDiceNum);
        SocialAndGachaWire.WriteTaggedName(ms, "ChooseItemID", s.ChooseItemId);
    }

    private byte[] BuildMonopolyGiftArrayBytes(PersistentGachaState state) => SocialAndGachaWire.BuildBytes(ms =>
    {
        SocialAndGachaWire.WriteInt32(ms, state.MonopolyPools.Count);
        foreach (var (moduleId, poolState) in state.MonopolyPools)
        {
            world.Assets.Gacha.Modules.TryGetValue(moduleId, out var mod);
            var canGet = mod?.GiftDatas
                .Where(g => poolState.TotalPollCount >= g.NeedMaxCount && !poolState.ClaimedGifts.Contains(g.DropId))
                .Select(g => g.DropId)
                .ToArray() ?? [];
            SocialAndGachaWire.WriteTaggedInt32(ms, "RollCount", poolState.TotalPollCount);
            SocialAndGachaWire.WriteTaggedNameArray(ms, "CanGetGiftAward", canGet);
            SocialAndGachaWire.WriteTaggedNameArray(ms, "HasGetGiftAward", poolState.ClaimedGifts);
            SocialAndGachaWire.WriteTaggedName(ms, "ModuleID", moduleId);
            SocialAndGachaWire.WriteTaggedStructEnd(ms);
        }
    });

    private static byte[] BuildMonopolyRoundArrayBytes(string moduleId, MonopolyPoolState poolState,
        IReadOnlyList<(int RoundIndex, bool Ten, GachaItemAmount Reward, int DiceVal, int GuaranteeCount, byte CellClass)> rounds) =>
        SocialAndGachaWire.BuildBytes(ms =>
        {
            SocialAndGachaWire.WriteInt32(ms, rounds.Count);
            foreach (var r in rounds)
            {
                SocialAndGachaWire.WriteTaggedInt32(ms, "RoundIndex", r.RoundIndex);
                SocialAndGachaWire.WriteTaggedBool(ms, "bTenDraws", r.Ten);
                SocialAndGachaWire.WriteTaggedName(ms, "ModuleID", moduleId);
                SocialAndGachaWire.WriteTaggedInt32(ms, "GuaranteeCount", r.GuaranteeCount);
                SocialAndGachaWire.WriteTaggedInt32(ms, "TotalRollCount", poolState.TotalPollCount);
                SocialAndGachaWire.WriteTaggedStruct(ms, "DiceAward", "FLotteryAward", aw =>
                {
                    SocialAndGachaWire.WriteTaggedStruct(aw, "AwardItem", "FLotteryItem", it =>
                    {
                        SocialAndGachaWire.WriteTaggedName(it, "ItemID", r.Reward.ItemId);
                        SocialAndGachaWire.WriteTaggedInt64(it, "ItemCount", r.Reward.Quantity);
                    });
                });
                SocialAndGachaWire.WriteTaggedStruct(ms, "DiceData", "FMonopolyDiceData", dd =>
                {
                    SocialAndGachaWire.WriteTaggedInt32(dd, "DiceNum", r.DiceVal);
                    SocialAndGachaWire.WriteTaggedInt32(dd, "Value", r.DiceVal);
                });
                SocialAndGachaWire.WriteTaggedStructEnd(ms);
            }
        });

    private static byte[] BuildMonopolyRecordArrayBytes(IReadOnlyList<MonopolyRecordState> records) =>
        SocialAndGachaWire.BuildBytes(ms =>
        {
            SocialAndGachaWire.WriteInt32(ms, records.Count);
            foreach (var r in records)
            {
                SocialAndGachaWire.WriteTaggedInt32(ms, "DiceNum", r.DiceNum);
                SocialAndGachaWire.WriteTaggedName(ms, "ItemID", r.ItemId);
                SocialAndGachaWire.WriteTaggedInt32(ms, "CellClass", r.CellClass);
                SocialAndGachaWire.WriteTaggedName(ms, "PoolID", r.PoolId);
                SocialAndGachaWire.WriteTaggedInt64(ms, "Time", r.Time);
                SocialAndGachaWire.WriteTaggedName(ms, "ModuleID", r.ModuleId);
                SocialAndGachaWire.WriteTaggedStructEnd(ms);
            }
        });
}
