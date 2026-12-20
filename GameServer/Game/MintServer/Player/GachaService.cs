using System.Text.Json;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Domain;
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
    internal const string FeatureKey = "gacha.v1";
    private readonly Random _rng = new();

    private PersistentGachaState LoadState(PlayerPersistence persistence)
    {
        PersistentGachaState state;
        if (persistence.Current.Features.TryGetValue(FeatureKey, out var el))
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

    private static void SaveState(PlayerPersistence persistence, PersistentGachaState state) =>
        persistence.Update(data => StoreState(data, state));

    private static void StoreState(PlayerData candidate, PersistentGachaState state) =>
        candidate.Features[FeatureKey] = JsonSerializer.SerializeToElement(state);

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
            target.Add(world.PacketProjection.BuildPlayerRpc(initIdx, w => SocialAndGachaWire.WriteWrapperArray(w, items, includePresence: false)));
        }

        if (world.Profile.TryRpc(MintServerRpc.ClientSyncMonopolyLotteryGiftDatas, out var giftIdx))
        {
            var giftBytes = BuildMonopolyGiftArrayBytes(state);
            var items = new ParameterWrapperEntry[]
            {
                new(ParameterWrapperType.Array, "FMonopolyLotteryGiftData", giftBytes),
            };
            target.Add(world.PacketProjection.BuildPlayerRpc(giftIdx, w => SocialAndGachaWire.WriteWrapperArray(w, items, includePresence: false)));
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
                if (args.Count != 2) throw new InvalidDataException("Invalid Gashapon raffle arguments.");
                var isOne = SocialAndGachaWire.UnwrapBool(args[0]);
                var poolId = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (!catalog.GashaponPools.TryGetValue(poolId, out var pool))
                    throw new InvalidDataException($"Unknown Gashapon pool: {poolId}");

                var draws = isOne ? 1 : 10;
                var costQty = isOne ? catalog.GashaponBase.OneCurrencyNum : catalog.GashaponBase.TenCurrencyNum;
                var costId = catalog.GashaponBase.CurrencyId;
                var rewards = new List<GachaItemAmount>(draws);
                var acquired = new List<string>();

                if (!HasItem(persistence.Current, costId, costQty))
                {
                    QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.SynRaffleFailedResult, [SocialAndGachaWire.WrapName(poolId)]);
                    return new(false, "Insufficient Gashapon currency.", []);
                }
                persistence.Update(data =>
                {
                    BackpackStacks.Spend(data, costId, costQty);
                    for (var i = 0; i < draws; i++)
                    {
                        var rolled = catalog.RollDrop(pool.DropId, _rng)
                            ?? throw new InvalidDataException($"Missing Gashapon drop for {pool.PoolId}.");
                        GrantReward(data, rolled.ItemId, rolled.Quantity, rewards, acquired);
                    }
                });
                PublishAcquired(acquired);

                world.Mail.SyncInventory();
                var rewardNames = rewards.Select(r => r.ItemId).ToArray();
                QueueGashaponRpc(stateGuid, (int)GashaponMsgSToC.SynRaffleResult,
                    [SocialAndGachaWire.WrapName(poolId), SocialAndGachaWire.WrapBool(isOne), SocialAndGachaWire.WrapNameArray(rewardNames)]);
                return new(true, null, rewards);
            }

            case GashaponMsgCToS.Recycle:
            {
                if (args.Count != 1) throw new InvalidDataException("Expected one recycle item list.");
                var toRecycle = SocialAndGachaWire.UnwrapCycleItems(args[0]);
                if (toRecycle.Count == 0)
                    return new(false, "Empty recycle list.", []);
                var rewards = new List<GachaItemAmount>();
                var acquired = new List<string>();
                var costs = toRecycle.GroupBy(item => item.ItemId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity), StringComparer.OrdinalIgnoreCase);
                if (costs.Keys.Any(id => !catalog.GashaponPrizeIds.Contains(id)))
                    return new(false, "Only prizes from configured Gashapon pools can be recycled.", []);
                if (costs.Any(item => !HasItem(persistence.Current, item.Key, item.Value)))
                    return new(false, "Insufficient items to recycle.", []);
                var creditQty = checked(costs.Values.Sum() * catalog.GashaponBase.ReplacementFraction);
                persistence.Update(data =>
                {
                    foreach (var (itemId, qty) in costs) BackpackStacks.Spend(data, itemId, qty);
                    GrantReward(data, catalog.GashaponBase.ReplacementId, creditQty, rewards, acquired);
                });
                PublishAcquired(acquired);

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
                if (args.Count != 2) throw new InvalidDataException("Invalid blind-box draw request.");
                var count = SocialAndGachaWire.UnwrapInt32(args[0]);
                var boxId = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (count is < 1 or > 15 || !catalog.BlindBoxes.TryGetValue(boxId, out var box))
                    throw new InvalidDataException($"Invalid blind-box pool {boxId} or count {count}.");

                boxId = box.BoxId;
                if (!state.BlindBoxes.TryGetValue(boxId, out var boxState))
                    state.BlindBoxes[boxId] = boxState = new() { BoxId = boxId };

                if (boxState.DrawsDone < 0 || boxState.DrawnCounts.Values.Any(n => n < 0))
                    throw new InvalidDataException("Invalid saved blind-box count.");
                // Some prizes share an ID at different quantities. Preserve the previous conservative
                // limit for ambiguous legacy counts, then track each tier independently.
                var tiers = box.Gifts.Select(gift => (Gift: gift, Key: box.Gifts.Count(other =>
                    string.Equals(other.ItemId, gift.ItemId, StringComparison.OrdinalIgnoreCase)) > 1
                        ? FormattableString.Invariant($"{gift.ItemId}:{gift.ItemAmount}") : gift.ItemId)).ToArray();
                int Drawn((BlindBoxGiftDefinition Gift, string Key) tier) => boxState.DrawnCounts.GetValueOrDefault(
                    tier.Key, boxState.DrawnCounts.GetValueOrDefault(tier.Gift.ItemId));
                if (tiers.Sum(t => Math.Max(0, t.Gift.GiftAmount - Drawn(t))) < count)
                    return new(false, "Not enough blind-box prizes remaining.", []);
                var draws = count;
                var payment = BlindBoxPayment(box, boxState.DrawsDone, draws, persistence.Current);
                if (payment == null) return new(false, "Incomplete blind-box price or insufficient currency.", []);

                var rewards = new List<GachaItemAmount>();
                var acquired = new List<string>();
                var newRecords = new List<BlindBoxRecordState>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                persistence.Update(data =>
                {
                    BackpackStacks.Spend(data, payment.ItemId, payment.Quantity);

                    for (var i = 0; i < draws; i++)
                    {
                        var stepIdx = boxState.DrawsDone;
                        var eligible = tiers.Where(t => Drawn(t) < t.Gift.GiftAmount)
                            .Select(t => (Tier: t, Weight: t.Gift.WeightList.Count > 0
                                ? t.Gift.WeightList[Math.Min(stepIdx, t.Gift.WeightList.Count - 1)] : 1))
                            .Where(x => x.Weight > 0).ToArray();
                        if (eligible.Length == 0) throw new InvalidDataException("No eligible blind-box gift at this step.");

                        var totalWeight = eligible.Sum(x => x.Weight);
                        var pick = _rng.Next(totalWeight);
                        var acc = 0;
                        var selected = eligible[0].Tier;
                        foreach (var candidate in eligible)
                        {
                            acc += candidate.Weight;
                            if (pick < acc) { selected = candidate.Tier; break; }
                        }

                        boxState.DrawsDone++;
                        boxState.DrawnCounts[selected.Key] = checked(Drawn(selected) + 1);
                        GrantReward(data, selected.Gift.ItemId, selected.Gift.ItemAmount, rewards, acquired);
                        newRecords.Add(new(boxId, selected.Gift.ItemId, boxState.DrawsDone, (sbyte)box.LotteryType, now));
                    }
                    state.BlindBoxRecords.InsertRange(0, newRecords);
                    if (state.BlindBoxRecords.Count > 200)
                        state.BlindBoxRecords.RemoveRange(200, state.BlindBoxRecords.Count - 200);
                    StoreState(data, state);
                });
                PublishAcquired(acquired);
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

    private static GachaItemAmount? BlindBoxPayment(BlindBoxPoolDefinition box, int previous, int draws, PlayerData data)
    {
        foreach (var currency in box.PaySteps.GroupBy(p => p.ItemId, StringComparer.OrdinalIgnoreCase))
        {
            long amount = 0;
            for (var offset = 1; offset <= draws; offset++)
            {
                var step = checked(previous + offset);
                var price = currency.FirstOrDefault(p => step >= p.MinCount && (p.MaxCount <= 0 || step <= p.MaxCount));
                if (price == null) { amount = 0; break; }
                amount = checked(amount + price.Price);
            }
            if (amount > 0 && HasItem(data, currency.Key, amount)) return new(currency.Key, amount);
        }
        return null;
    }

    public GachaDrawOutcome HandleMonopoly(NetworkGuid stateGuid, MonopolyRpcMsgCToS msgType,
        IReadOnlyList<ParameterWrapperEntry> args)
    {
        var persistence = world.Player.Persistence ?? throw new InvalidOperationException("Monopoly requires active player persistence.");
        var catalog = world.Assets.Gacha;
        var state = LoadState(persistence);

        switch (msgType)
        {
            case MonopolyRpcMsgCToS.ValidationDiceRequest:
                throw new InvalidDataException("Dice validation is not a draw; its response requires wire evidence.");
            case MonopolyRpcMsgCToS.PreRollDiceRequest:
            case MonopolyRpcMsgCToS.RollDiceRequest:
            {
                if (args.Count != 2) throw new InvalidDataException("Invalid Monopoly roll arguments.");
                var moduleId = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                var isTen = SocialAndGachaWire.UnwrapBool(args[1]);
                if (!catalog.Modules.TryGetValue(moduleId, out var module))
                    throw new InvalidDataException($"Unknown Monopoly module {moduleId}.");
                moduleId = module.ModuleId;
                if (!state.MonopolyPools.TryGetValue(moduleId, out var poolState))
                    state.MonopolyPools[moduleId] = poolState = new() { ModuleId = moduleId };

                var draws = isTen ? 10 : 1;
                var cost = module.SuperCostItem != null && HasItem(persistence.Current, module.SuperCostItem.ItemId, checked(module.SuperCostItem.Quantity * draws))
                    ? module.SuperCostItem
                    : module.MainCostItem;
                if (cost == null || !HasItem(persistence.Current, cost.ItemId, checked(cost.Quantity * draws)))
                {
                    QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.RollDiceFailedResponse, [SocialAndGachaWire.WrapName(moduleId)]);
                    return new(false, "Insufficient Monopoly dice currency.", []);
                }

                if (msgType == MonopolyRpcMsgCToS.PreRollDiceRequest)
                {
                    QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.PreRollDiceResponse, [SocialAndGachaWire.WrapName(moduleId)]);
                    return new(true, null, []);
                }
                var rewards = new List<GachaItemAmount>();
                var acquired = new List<string>();
                var rounds = new List<(int RoundIndex, bool Ten, GachaItemAmount Reward, int DiceVal, int GuaranteeCount, byte CellClass)>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                persistence.Update(data =>
                {
                    BackpackStacks.Spend(data, cost.ItemId, checked(cost.Quantity * draws));

                    for (var i = 0; i < draws; i++)
                    {
                        checked
                        {
                            poolState.CardPollCount++;
                            poolState.TotalPollCount++;
                            state.RoundIndex++;
                        }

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

                        GrantReward(data, rolled.ItemId, rolled.Quantity, rewards, acquired);
                        poolState.LastAwardItemId = rolled.ItemId;
                        var diceVal = _rng.Next(1, 7);
                        rounds.Add((state.RoundIndex, isTen, rolled, diceVal, poolState.CardPollCount, cellClass));
                        state.MonopolyRecords.Insert(0, new(moduleId, rolled.ItemId, diceVal, cellClass, module.GuaranteeDropId, now));
                    }
                    if (state.MonopolyRecords.Count > 300)
                        state.MonopolyRecords.RemoveRange(300, state.MonopolyRecords.Count - 300);
                    StoreState(data, state);
                });
                PublishAcquired(acquired);
                world.Mail.SyncInventory();

                var roundArrayBytes = BuildMonopolyRoundArrayBytes(moduleId, poolState, rounds);
                var mapBytes = BuildSingleMonopolyMapBytes(moduleId, module, poolState);
                QueueMonopolyRpc(stateGuid, MonopolyRpcMsgSToC.RollDiceResponse, [
                    new(ParameterWrapperType.Array, "FMonopolyRoundData", roundArrayBytes),
                    new(ParameterWrapperType.Custom, "FMonopolyMapData", mapBytes),
                    SocialAndGachaWire.WrapName(moduleId),
                    SocialAndGachaWire.WrapBool(false),
                ]);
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
                moduleId = module.ModuleId;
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

    private void GrantReward(PlayerData data, string itemId, long quantity, List<GachaItemAmount> outRewards, List<string>? acquired = null)
    {
        if (string.IsNullOrWhiteSpace(itemId) || itemId == "None" || quantity <= 0)
            throw new InvalidDataException("Missing or invalid gacha reward.");

        // Only direct character IDs unlock actors. Character cards are separate inventory items.
        var charKey = FindCharacterKey(itemId);
        if (charKey != null)
        {
            if (data.Characters.All(c => !string.Equals(c.Key, charKey, StringComparison.OrdinalIgnoreCase)))
            {
                PlayerPersistence.AddOwnedCharacter(data, world.Assets, charKey, checked(data.Characters.Max(c => c.Slot) + 1u));
                acquired?.Add(charKey);
                outRewards.Add(new(itemId, 1));
                return;
            }
            AddStackOrCapital(data, "ExchangeTicket", 10);
            outRewards.Add(new("ExchangeTicket", 10));
            return;
        }

        if (world.Assets.Equipment.Find(itemId) is { } equipment)
            EquipmentService.Grant(data, world.Assets, equipment, quantity);
        else
            AddStackOrCapital(data, itemId, quantity);
        outRewards.Add(new(itemId, quantity));
    }

    private void PublishAcquired(IReadOnlyList<string> acquired)
    {
        if (acquired.Count == 0) return;
        world.Events.Publish(new CharactersAcquiredEvent(acquired.Distinct(StringComparer.Ordinal).ToArray()));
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
        var rule = world.Assets.Inventory.SavedItemLimit(itemId);
        BackpackStacks.Credit(data, rule?.Id ?? itemId, quantity, rule?.Maximum ?? long.MaxValue);
    }

    private static bool HasItem(PlayerData data, string itemId, long needed)
    {
        if (needed <= 0) return false;
        var total = data.Inventory
            .Where(i => i.Container == InventoryCatalog.Backpack && !i.Locked && string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase))
            .Sum(i => i.Quantity);
        return total >= needed;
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
