using MintServer.GameServer.Game.MintServer.Domain;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Recv.Player;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class GachaAndSupplementTests
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, Action action)
        {
            action();
            count++;
            Console.WriteLine("[PASS] Gacha/Supplement " + name);
        }

        static void Require(bool condition,
            [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
        {
            if (!condition) throw new InvalidOperationException("Gacha/Supplement assertion failed: " + expression);
        }

        static string FindResourcesDir()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Resources/resource_manifest.jsonl")))
                root = root.Parent;
            return Path.Combine(root?.FullName ?? throw new DirectoryNotFoundException("Resources"), "Resources");
        }

        Check("actual 1.6.5 resources resolve Adler weapon, Elyms abilities, CurveTables, Localization, WorldEntities, and GachaCatalog", () =>
        {
            var dir = FindResourcesDir();
            var assets = GameAssets.Load(dir);
            Require(assets.Characters["player_033_adler"].WeaponAssociationCaptured && assets.WeaponFor("player_033_adler") != null);
            Require(assets.Characters["player_090_elyms"].AbilitiesCaptured && assets.Characters["player_090_elyms"].WeaponAssociationCaptured);
            Require(assets.Characters["Player_019_Mint"].AbilitiesCaptured && assets.Characters["Player_020_Haniel"].AbilitiesCaptured);
            Require(assets.CurveTables.Available && assets.CurveTables.TableCount > 0);
            Require(assets.CurveTables.Evaluate("CoolDwonCurveTable", "GA_Mint019_Skill", 1.0) is > 0);
            Require(assets.Localization.Available && assets.Localization.StringTableCount > 0);
            Require(assets.WorldEntities.MapPackages.Count > 0 && assets.WorldEntities.Entities.Count > 0);
            Require(assets.WorldEntities.ByMap["/Game/Maps/Map_bigworld/XL_map_bigworld_test"]
                .Any(entity => entity.Type == "HTPlayerStart" && entity.Location.HasValue));
            Require(assets.Gacha.Available && assets.Gacha.Modules.Count > 0 && assets.Gacha.GashaponPools.Count > 0
                && assets.Gacha.BlindBoxes.Count > 0 && assets.Gacha.DiceSkins.Count > 0);
            var skill = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_019_Mint/GA_Mint019_Skill.GA_Mint019_Skill_C"];
            Require(skill.Cooldown is > 0);
            Require(CombatRules.CalculateNativeDamage(1000, 1.5, 500, 0.2, 0.1, 0.15) > 0);
        });

        Check("SocialAndGachaWire codecs roundtrip wrappers, HottaRpcMessage, FText, records, and emojis", () =>
        {
            var cycleWriter = new BitWriter();
            var items = new ParameterWrapperEntry[]
            {
                SocialAndGachaWire.WrapBool(true),
                SocialAndGachaWire.WrapInt32(-42),
                SocialAndGachaWire.WrapInt64(9876543210L),
                SocialAndGachaWire.WrapString("Hello你好"),
                SocialAndGachaWire.WrapName("Pool_01"),
                SocialAndGachaWire.WrapNameArray(["ItemA", "ItemB"]),
                SocialAndGachaWire.WrapGashaponRecordArray([new("RewardX", 3, 1, 1700000000L, "MangHe_01", false)]),
            };
            SocialAndGachaWire.WriteHottaRpcMessage(cycleWriter, new(items, 50));
            var parsedMsg = SocialAndGachaWire.ReadHottaRpcMessage(cycleWriter.Buffer.Reader());
            Require(parsedMsg.MessageType == 50 && parsedMsg.Parameters.Count == 7);
            Require(SocialAndGachaWire.UnwrapBool(parsedMsg.Parameters[0]));
            Require(SocialAndGachaWire.UnwrapInt32(parsedMsg.Parameters[1]) == -42);
            Require(SocialAndGachaWire.UnwrapInt64(parsedMsg.Parameters[2]) == 9876543210L);
            Require(SocialAndGachaWire.UnwrapNameOrString(parsedMsg.Parameters[3]) == "Hello你好");
            Require(SocialAndGachaWire.UnwrapNameOrString(parsedMsg.Parameters[4]) == "Pool_01");

            // FText roundtrip for HistoryType=-1 (culture invariant, both non-empty and empty)
            var tw = new BitWriter();
            SocialAndGachaWire.WriteText(tw, "表情测试");
            Require(SocialAndGachaWire.ReadText(tw.Buffer.Reader()) == "表情测试");

            var twEmpty = new BitWriter();
            SocialAndGachaWire.WriteText(twEmpty, "");
            Require(SocialAndGachaWire.ReadText(twEmpty.Buffer.Reader()) == "");

            // FText HistoryType=0 (Base) decode check
            var baseText = new BitWriter();
            baseText.U32(0); // Flags
            baseText.Write(8, 0); // Base
            baseText.String("ns");
            baseText.String("key");
            baseText.String("源文本");
            Require(SocialAndGachaWire.ReadText(baseText.Buffer.Reader()) == "源文本");

            // Emoji message & saved array
            var ew = new BitWriter();
            SocialAndGachaWire.WriteClientChatEmojiMessage(ew, true, "emoji_hi");
            var er = ew.Buffer.Reader();
            Require(er.Bit() && er.Bit() && SocialAndGachaWire.ReadText(er) == "emoji_hi" && er.Remaining == 0);

            var sw = new BitWriter();
            SocialAndGachaWire.WriteSaveChatEmojis(sw, ["Emoji_1", "Emoji_2"]);
            var sr = SocialAndGachaWire.ReadSaveChatEmojis(sw.Buffer.Reader());
            Require(sr.SequenceEqual(["Emoji_1", "Emoji_2"]));

            // Independent native FParameterWrapperArray layout check (1.5.14 0x6bdc7c0 / 1.6.5 0x6c10810):
            // presence bit + uint32 count + items (no trailing ReadParameterIndex), plus Object(35)/ObjectArray(37).
            var objBytes = BitConverter.GetBytes(123U);
            var objArrBytes = new byte[12];
            BitConverter.TryWriteBytes(objArrBytes.AsSpan(0, 4), 2U);
            BitConverter.TryWriteBytes(objArrBytes.AsSpan(4, 4), 10U);
            BitConverter.TryWriteBytes(objArrBytes.AsSpan(8, 4), 20U);
            var nativeItems = new ParameterWrapperEntry[]
            {
                SocialAndGachaWire.WrapInt32(42),
                new(ParameterWrapperType.Object, null, objBytes),
                new(ParameterWrapperType.ObjectArray, "UObject", objArrBytes),
                SocialAndGachaWire.WrapName("LotteryDiceSkin"),
            };
            var nw = new BitWriter();
            SocialAndGachaWire.WriteWrapperArray(nw, nativeItems);
            var nr = nw.Buffer.Reader();
            Require(nr.Bit() && nr.U32() == 4U);
            Require(nr.Read(8) == (byte)ParameterWrapperType.Int32 && nr.U32() == 4U && nr.U32() == 42U);
            Require(nr.Read(8) == (byte)ParameterWrapperType.Object && nr.Packed() == 123U);
            Require(nr.Read(8) == (byte)ParameterWrapperType.ObjectArray && nr.Name().Text == "UObject"
                && nr.U32() == 2U && nr.Packed() == 10U && nr.Packed() == 20U);
            Require(nr.Read(8) == (byte)ParameterWrapperType.Name && nr.U32() == 20U);
            nr.Bytes(20);
            Require(nr.Remaining == 0);
            // Cross-check against CharacterActionWire.ParameterWrapperArrayParam (independent native decoder).
            Require(CharacterActionWire.ParameterWrapperArrayParam(nw.Buffer.Reader()) == 4);
            var decodedNative = SocialAndGachaWire.ReadWrapperArray(nw.Buffer.Reader());
            Require(decodedNative.Count == 4 && SocialAndGachaWire.UnwrapInt32(decodedNative[0]) == 42
                && decodedNative[1].BinaryData.SequenceEqual(objBytes)
                && decodedNative[2].BinaryData.SequenceEqual(objArrBytes)
                && SocialAndGachaWire.UnwrapNameOrString(decodedNative[3]) == "LotteryDiceSkin");
        });

        Check("Client165 entry withholds unverified Gacha and Social post-init RPCs while helpers keep single presence framing", () =>
        {
            var profile = MintServerProtocolProfiles.Client165;
            Require(profile.ClientSha256 == "6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3");
            Require(profile.TryRpc(MintServerRpc.ClientInitAndReliableLotteryInfo, out var initLottery));
            Require(profile.TryRpc(MintServerRpc.ClientSyncMonopolyLotteryGiftDatas, out var giftDatas));
            Require(profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var chId));
            Require(profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var savedEmojis));

            var dir = Directory.CreateTempSubdirectory("mintserver-1514-init-");
            try
            {
                var assets = GameAssets.Load(FindResourcesDir());
                using var db = new MintServerDatabase(Path.Combine(dir.FullName, "test.sqlite3"));
                var accountId = db.CreatePasswordAccount("gacha1514", "pw", 20001);
                var config = new MintServerConfiguration { ProtocolProfile = profile.ClientVersion };
                using var world = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection());
                world.Player.LoadAccount(db, accountId);
                var conn = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                var session = new MintServerSession(conn, world);
                session.Login("gacha1514");
                session.Join();
                PlayerInitializationSender.QueueActorItems(world, conn);
                var stateRpcs = world.ActorObject(world.Player.StateGuid).Rpcs;
                Require(!stateRpcs.Any(r => r.Index == initLottery || r.Index == giftDatas || r.Index == chId || r.Index == savedEmojis));

                stateRpcs.Clear();
                world.Gacha.QueueInitialState(world.Player.StateGuid);
                SocialInitializationSender.QueueInitialState(world, world.Player.StateGuid);
                var lotteryRpc = stateRpcs.Single(r => r.Index == initLottery);
                Require(CharacterActionWire.ParameterWrapperArrayParam(lotteryRpc.Data.Reader()) == 6);
                var giftRpc = stateRpcs.Single(r => r.Index == giftDatas);
                Require(CharacterActionWire.ParameterWrapperArrayParam(giftRpc.Data.Reader()) == 1);
                var chatRpc = stateRpcs.Single(r => r.Index == chId);
                var chatReader = chatRpc.Data.Reader();
                Require(chatReader.Bit() && chatReader.String().StartsWith("mint-world-") && chatReader.Remaining == 0);
                var emojiRpc = stateRpcs.Single(r => r.Index == savedEmojis);
                Require(SocialAndGachaWire.ReadSaveChatEmojis(emojiRpc.Data.Reader()).Count == 0);

                // New accounts receive every public playable character plus StarterRoster entries, keeping Mint + Elyms + Nitsa first.
                var saved = db.LoadPlayer(accountId)!;
                var expectedPublicKeys = assets.Characters.Values
                    .Where(character => character.IsPublic)
                    .Select(character => character.Key)
                    .ToHashSet(StringComparer.Ordinal);
                var expectedStarterKeys = assets.StartingRoster(MintServerConfiguration.DefaultPlayerCharacter, true)
                    .ToHashSet(StringComparer.Ordinal);
                Require(expectedPublicKeys.Count == 27
                    && saved.Characters.Count == expectedStarterKeys.Count
                    && saved.Characters.Select(character => character.Key).ToHashSet(StringComparer.Ordinal).SetEquals(expectedStarterKeys)
                    && saved.ActiveCharacter == MintServerConfiguration.DefaultPlayerCharacter
                    && saved.Formations[0].CharacterKeys.SequenceEqual(["Player_019_Mint", "player_090_elyms", "player_078_Nitsa", "Player_003_Sagiri"]));
                Require(saved.Formations[0].CharacterKeys.Contains("player_090_elyms")
                    && saved.Formations[0].CharacterKeys.Contains("player_078_Nitsa"));
                using var older = new MintServerWorld(assets, new MintServerConfiguration(),
                    HistoricalClientProfiles.Client1513, db, packetProjection: new PlayerPacketProjection());
                older.Player.LoadAccount(db, accountId);
                var legacyConnection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12346)), 100, 200, _ => { });
                using var legacySession = new MintServerSession(legacyConnection, older);
                legacySession.Login("gacha1514");
                legacySession.Join();
                var roster = older.Player.GetFormationsSnapshot().Formations[0].Slots;
                Require(roster[0]?.CharacterId == "1019" && roster[1] == null);
                Require(older.Player.GetActorItemsSnapshot().Items.Any(item => item.CharacterId == "1090"));
                var after = db.LoadPlayer(accountId)!;
                Require(after.Revision == saved.Revision && after.Formations[0].CharacterKeys.SequenceEqual(saved.Formations[0].CharacterKeys));
                Require(!older.Player.ExchangeFormationCharacters(0, 1, 2));
                Require(older.Player.ReplaceFormation(0, [("1019", roster[0]!.Slot, roster[0]!.Serial), ("None", 0, 0)]));
                Require(db.LoadPlayer(accountId)!.Formations[0].CharacterKeys.SequenceEqual(saved.Formations[0].CharacterKeys));
            }
            finally { dir.Delete(recursive: true); }
        });

        Check("GachaRPC Gashapon, BlindBox, Monopoly, and Social RPCs mutate persistent state and survive reconnect", () =>
        {
            var profile = MintServerProtocolProfiles.Client165;
            var assets = GameAssets.Load(FindResourcesDir());
            var dir = Directory.CreateTempSubdirectory("mintserver-gacha-social-");
            try
            {
                using var db = new MintServerDatabase(Path.Combine(dir.FullName, "test.sqlite3"));
                var alice = db.CreatePasswordAccount("alice", "pw", 30001);
                var bob = db.CreatePasswordAccount("bob", "pw", 30002);

                void GrantCurrency(PlayerPersistence p, string itemId, long qty)
                {
                    var canonical = assets.Inventory.Available ? assets.Inventory.OrdinarySavedItemId(itemId) : null;
                    p.SetInventoryQuantity(InventoryCatalog.Backpack, canonical ?? itemId, qty);
                }

                var config = new MintServerConfiguration { ProtocolProfile = profile.ClientVersion };
                var peers = new List<MintServerSession>();
                using (var world = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection()))
                {
                    world.Player.LoadAccount(db, alice);
                    var conn = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                    var session = new MintServerSession(conn, world, peers);
                    session.Login("alice");
                    session.Join();
                    world.Player.AcknowledgePossession(conn.Controller, world.Player.PawnGuid);
                    var stateGuid = world.Player.StateGuid;
                    var stateArchetype = world.Actors[stateGuid].Archetype;
                    var persistence = world.Player.Persistence!;

                    ParameterWrapperEntry RecycleItems(params (string Id, long Quantity)[] entries) =>
                        new(ParameterWrapperType.Array, null, SocialAndGachaWire.BuildBytes(ms =>
                        {
                            SocialAndGachaWire.WriteInt32(ms, entries.Length);
                            foreach (var (id, quantity) in entries)
                            {
                                SocialAndGachaWire.WriteTaggedName(ms, "CycleItemID", id);
                                SocialAndGachaWire.WriteTaggedInt64(ms, "Num", quantity);
                                SocialAndGachaWire.WriteTaggedStructEnd(ms);
                            }
                        }));
                    var currency = assets.Gacha.GashaponPrizeIds.First();
                    GrantCurrency(persistence, currency, 2);
                    var before = persistence.Snapshot;
                    var otherPrize = assets.Gacha.GashaponPrizeIds.First(id => id != currency);
                    var missing = world.Gacha.HandleGashapon(stateGuid, (int)GashaponMsgCToS.Recycle,
                        [RecycleItems((currency, 1), (otherPrize, 1))]);
                    Require(!missing.Success && persistence.Snapshot.Revision == before.Revision);
                    var recycle = world.Gacha.HandleGashapon(stateGuid, (int)GashaponMsgCToS.Recycle,
                        [RecycleItems((currency, 1), (currency.ToUpperInvariant(), 2))]);
                    Require(!recycle.Success && recycle.Rewards.Count == 0);
                    Require(persistence.Snapshot.Revision == before.Revision && db.LoadPlayer(alice)!.Revision == before.Revision);
                    Require(persistence.Snapshot.Inventory.Single().Quantity == 2);
                    var invalid = RecycleItems((currency, 1), (currency, 0));
                    foreach (var malformed in new[] { invalid, invalid with { BinaryData = invalid.BinaryData[..^1] } })
                    {
                        try
                        {
                            world.Gacha.HandleGashapon(stateGuid, (int)GashaponMsgCToS.Recycle, [malformed]);
                            throw new InvalidOperationException("Invalid recycle entry accepted.");
                        }
                        catch (InvalidDataException) { }
                        Require(persistence.Snapshot.Revision == before.Revision);
                    }
                    var recycled = world.Gacha.HandleGashapon(stateGuid, (int)GashaponMsgCToS.Recycle,
                        [RecycleItems((currency, 1), (currency, 1))]);
                    Require(recycled.Success && persistence.Snapshot.Revision == before.Revision + 1);
                    var credit = persistence.Snapshot.Inventory.Single();
                    Require(credit.InstanceId == before.NextItemId && credit.TemplateId == assets.Gacha.GashaponBase.ReplacementId);
                    Require(credit.Quantity == 2L * assets.Gacha.GashaponBase.ReplacementFraction);

                    // 1. Gashapon machine draw & insufficient currency rejection
                    var gashaPool = assets.Gacha.GashaponPools.Keys.First();
                    var openGasha = new BitWriter();
                    openGasha.Bit(true);
                    openGasha.U32((uint)GashaponMsgCToS.OpenMainUiOver);
                    SocialAndGachaWire.WriteWrapperArray(openGasha, []);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), openGasha.Buffer.Reader());

                    before = persistence.Snapshot;
                    var gashaDrawFail = new BitWriter();
                    gashaDrawFail.Bit(false); // Omitted MsgType defaults to GashaponMsgCToS.Raffle (0).
                    SocialAndGachaWire.WriteWrapperArray(gashaDrawFail, [SocialAndGachaWire.WrapBool(true), SocialAndGachaWire.WrapName(gashaPool)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), gashaDrawFail.Buffer.Reader());
                    Require(persistence.Snapshot.Revision == before.Revision);
                    var clientGashaIdx = profile.Rpc(MintServerRpc.ClientGashaponRPC);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientGashaIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && unchecked((int)rr.U32()) == (int)GashaponMsgSToC.SynRaffleFailedResult;
                    }));

                    GrantCurrency(persistence, assets.Gacha.GashaponBase.CurrencyId, 20);
                    before = persistence.Snapshot;
                    var ticket = world.Gacha.HandleGashapon(stateGuid, (int)GashaponMsgCToS.Recycle,
                        [RecycleItems((assets.Gacha.GashaponBase.CurrencyId, 1))]);
                    Require(!ticket.Success && persistence.Snapshot.Revision == before.Revision);
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var gashaDrawOk = new BitWriter();
                    gashaDrawOk.Bit(false); // Omitted MsgType defaults to GashaponMsgCToS.Raffle (0).
                    SocialAndGachaWire.WriteWrapperArray(gashaDrawOk, [SocialAndGachaWire.WrapBool(true), SocialAndGachaWire.WrapName(gashaPool)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), gashaDrawOk.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientGashaIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && unchecked((int)rr.U32()) == (int)GashaponMsgSToC.SynRaffleResult;
                    }));

                    // 2. Blind-box draw, skip anim toggle & paginated records
                    var box = assets.Gacha.BlindBoxes["MangHe_bsj"];
                    if (box.PaySteps.Count > 0)
                        GrantCurrency(persistence, box.PaySteps[0].ItemId, 10000);
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    before = persistence.Snapshot;
                    var bbDraw = new BitWriter();
                    bbDraw.Bit(false); // Omitted InMessageType defaults to GashaponLotteryMsgCTS.LotteryReq (0).
                    SocialAndGachaWire.WriteWrapperArray(bbDraw, [SocialAndGachaWire.WrapInt32(1), SocialAndGachaWire.WrapName(box.BoxId)]);
                    void Sql(string sql)
                    {
                        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                            { DataSource = Path.Combine(dir.FullName, "test.sqlite3"), Pooling = false }.ToString());
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = sql;
                        command.ExecuteNonQuery();
                    }
                    var acquiredEvents = 0;
                    using var acquiredSubscription = world.Events.Subscribe<CharactersAcquiredEvent>(_ => acquiredEvents++);
                    Sql("CREATE TRIGGER reject_gacha BEFORE INSERT ON player_features WHEN NEW.feature_key='gacha.v1' BEGIN SELECT RAISE(ABORT,'fixture gacha'); END;");
                    var acquiredEventsBeforeFailure = acquiredEvents;
                    var pendingInventory = world.ActorObject(conn.Controller).Rpcs.Count;
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbDraw.Buffer.Reader());
                    Require(before.Revision == db.LoadPlayer(alice)!.Revision && before.Revision == persistence.Snapshot.Revision);
                    Require(acquiredEvents == acquiredEventsBeforeFailure);
                    Require(world.ActorObject(conn.Controller).Rpcs.Count == pendingInventory && world.ActorObject(stateGuid).Rpcs.Count == 0);
                    Sql("DROP TRIGGER reject_gacha");
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbDraw.Buffer.Reader());
                    var clientBbIdx = profile.Rpc(MintServerRpc.ClientGashaponLotteryRpc);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientBbIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && rr.Read(2) == (byte)GashaponLotteryMsgSTC.LotteryRec;
                    }));

                    Require(persistence.Snapshot.Revision == before.Revision + 1);
                    Require(db.LoadPlayer(alice)!.Features["gacha.v1"].Deserialize<PersistentGachaState>()!.BlindBoxRecords.Count == 1);
                    var payId = box.PaySteps[0].ItemId;
                    var restCost = box.PaySteps.Where(p => p.ItemId == payId && p.MinCount > 1).Sum(p => p.Price);
                    GrantCurrency(persistence, payId, restCost);
                    before = persistence.Snapshot;
                    var remainder = world.Gacha.HandleGashaponLottery(stateGuid, GashaponLotteryMsgCTS.LotteryReq,
                        [SocialAndGachaWire.WrapInt32(14), SocialAndGachaWire.WrapName(box.BoxId.ToUpperInvariant())]);
                    Require(remainder.Success && remainder.Rewards.Count == 14 && persistence.Snapshot.Revision == before.Revision + 1);
                    var boxSave = db.LoadPlayer(alice)!.Features["gacha.v1"].Deserialize<PersistentGachaState>()!.BlindBoxes[box.BoxId];
                    Require(boxSave.DrawsDone == 15 && boxSave.DrawnCounts["DiceNormal:10"] == 1 && boxSave.DrawnCounts["DiceNormal:3"] == 1);
                    Require(!persistence.Snapshot.Inventory.Any(i => i.TemplateId == payId));
                    var exhausted = world.Gacha.HandleGashaponLottery(stateGuid, GashaponLotteryMsgCTS.LotteryReq,
                        [SocialAndGachaWire.WrapInt32(1), SocialAndGachaWire.WrapName(box.BoxId)]);
                    Require(!exhausted.Success && persistence.Snapshot.Revision == before.Revision + 1);
                    var bbSkip = new BitWriter();
                    bbSkip.Bit(true);
                    bbSkip.Write(3, (ulong)GashaponLotteryMsgCTS.LotteryRecordSkipAnim);
                    SocialAndGachaWire.WriteWrapperArray(bbSkip, [SocialAndGachaWire.WrapBool(true)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbSkip.Buffer.Reader());

                    var bbPageReq = new BitWriter();
                    bbPageReq.Bit(true);
                    bbPageReq.Write(3, (ulong)GashaponLotteryMsgCTS.LotteryRecordPageInfoReq);
                    SocialAndGachaWire.WriteWrapperArray(bbPageReq, [SocialAndGachaWire.WrapName(box.BoxId), SocialAndGachaWire.WrapInt32(5)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbPageReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientBbIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && rr.Read(2) == (byte)GashaponLotteryMsgSTC.LotteryRecordPageInfoRec;
                    }));

                    // 3. Monopoly choose SSR, invalid skin rejection, valid roll & history
                    var mod = assets.Gacha.Modules.Values.First();
                    if (mod.MainCostItem != null)
                        GrantCurrency(persistence, mod.MainCostItem.ItemId, 50);

                    var choose = new BitWriter();
                    choose.Bit(true);
                    choose.Write(4, (ulong)MonopolyRpcMsgCToS.SendChooseSsrRequest);
                    SocialAndGachaWire.WriteWrapperArray(choose, [SocialAndGachaWire.WrapName(mod.ModuleId), SocialAndGachaWire.WrapName("1019")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), choose.Buffer.Reader());

                    world.ActorObject(stateGuid).Rpcs.Clear();
                    before = persistence.Snapshot;
                    var preview = world.Gacha.HandleMonopoly(stateGuid, MonopolyRpcMsgCToS.PreRollDiceRequest,
                        [SocialAndGachaWire.WrapName(mod.ModuleId), SocialAndGachaWire.WrapBool(true)]);
                    Require(preview.Success && preview.Rewards.Count == 0 && persistence.Snapshot.Revision == before.Revision);
                    var rollTen = new BitWriter();
                    rollTen.Bit(true);
                    rollTen.Write(4, (ulong)MonopolyRpcMsgCToS.RollDiceRequest);
                    SocialAndGachaWire.WriteWrapperArray(rollTen, [SocialAndGachaWire.WrapName(mod.ModuleId), SocialAndGachaWire.WrapBool(true)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), rollTen.Buffer.Reader());
                    Require(persistence.Snapshot.Revision == before.Revision + 1);
                    Require(db.LoadPlayer(alice)!.Features["gacha.v1"].Deserialize<PersistentGachaState>()!.MonopolyRecords.Count == 10);
                    var clientMonoIdx = profile.Rpc(MintServerRpc.ClientMonopolyRpc);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientMonoIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && rr.Read(4) == (byte)MonopolyRpcMsgSToC.RollDiceResponse;
                    }));

                    // Unowned skin rejected cleanly without throwing
                    var badSkin = new BitWriter();
                    badSkin.Bit(true);
                    badSkin.Write(4, (ulong)MonopolyRpcMsgCToS.SetCurDiceSkinRequest);
                    SocialAndGachaWire.WriteWrapperArray(badSkin, [SocialAndGachaWire.WrapName("NonExistentSkin_XYZ")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), badSkin.Buffer.Reader());

                    // 4. Social RPCs (Friend remark, relationship, chat emoji, save emojis, recreate channel)
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var emojiReq = new BitWriter();
                    emojiReq.Bit(true);
                    SocialAndGachaWire.WriteText(emojiReq, "mint_smile");
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerSendChatEmojiMessage), emojiReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientSendChatEmojiMessage)));

                    var saveEmojiReq = new BitWriter();
                    SocialAndGachaWire.WriteSaveChatEmojis(saveEmojiReq, ["E_Wave", "E_Heart"]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerUpdateSaveChatEmojis), saveEmojiReq.Buffer.Reader());

                    var chReq = new BitWriter();
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerReCreateChatChannel), chReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientUpdateChatChannelId)));

                    var friendReplies = world.ActorObject(stateGuid).Rpcs;
                    void Friend(int type, params ParameterWrapperEntry[] args)
                    {
                        friendReplies.Clear();
                        var request = new BitWriter();
                        SocialAndGachaWire.WriteHottaRpcMessage(request, new(args, type));
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.Server_Friend_RPC), request.Buffer.Reader());
                    }
                    var bobId = SocialAndGachaWire.WrapInt64(bob);
                    Friend(int.MaxValue, bobId);
                    Require(friendReplies.Count == 0 && db.Social.Snapshot(bob).Requests.Count == 0);
                    Friend(ServerFriendRpcType.ReplyRequest, bobId, SocialAndGachaWire.WrapBool(false));
                    Require(friendReplies.Count == 0);
                    Friend(ServerFriendRpcType.SendRequest, bobId);
                    Require(db.Social.Snapshot(bob).Requests.Single().Id == alice && db.Social.OutgoingRequests(alice).Single().Id == bob);
                    db.Social.ChangeRelationship(alice, bob, "remove");
                    db.Social.ChangeRelationship(bob, alice, "request");
                    Friend(ServerFriendRpcType.ReplyRequest, bobId, SocialAndGachaWire.WrapBool(true));
                    Require(db.Social.IsFriend(alice, bob) && db.Social.IsFriend(bob, alice));
                    {
                        var reply = SocialAndGachaWire.ReadHottaRpcMessage(friendReplies.Single().Data.Reader());
                        Require(reply.MessageType == ClientFriendRpcType.RequestReply
                            && reply.Parameters[0].Type == ParameterWrapperType.UInt64
                            && SocialAndGachaWire.UnwrapInt64(reply.Parameters[0]) == bob
                            && SocialAndGachaWire.UnwrapBool(reply.Parameters[1])
                            && SocialAndGachaWire.UnwrapBool(reply.Parameters[2]));
                    }
                    Friend(ServerFriendRpcType.RefreshList, SocialAndGachaWire.WrapInt32(0));
                    Require(SocialAndGachaWire.ReadHottaRpcMessage(friendReplies.Single().Data.Reader()).MessageType == ClientFriendRpcType.RefreshDelegate);
                    Friend(ServerFriendRpcType.RecommendList);
                    Require(SocialAndGachaWire.ReadHottaRpcMessage(friendReplies.Single().Data.Reader()).MessageType == ClientFriendRpcType.RecommendRefresh);
                    {
                        var cacheDelivery = new GameSdkMapDelivery();
                        using var cacheSub = cacheDelivery.Bind(world.UniqueId!, IPAddress.Loopback);
                        world.AttachMapDelivery(cacheDelivery);
                        var cacheReq = new BitWriter();
                        SocialAndGachaWire.WriteHottaRpcMessage(cacheReq, new(
                            [SocialAndGachaWire.WrapInt64(0), SocialAndGachaWire.WrapEnum(ServerUserCacheRpcType.ReadTypeDetail)],
                            ServerUserCacheRpcType.ReadData));
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype,
                            profile.Rpc(MintServerRpc.Server_UserCache_RPC), cacheReq.Buffer.Reader());
                        Require(cacheSub.CustomDataReader.TryRead(out var cacheFrame)
                            && cacheFrame.DataType == (int)CustomDataType.UserCache);
                        world.AttachMapDelivery(null);
                    }
                    Friend(ServerFriendRpcType.RemoveFriend, bobId, SocialAndGachaWire.WrapBool(true));
                    Require(!db.Social.IsFriend(bob, alice) && db.Social.Snapshot(alice).Blocked.Single().Id == bob);
                    {
                        var rem = SocialAndGachaWire.ReadHottaRpcMessage(friendReplies.Single().Data.Reader());
                        Require(rem.MessageType == ClientFriendRpcType.RemoveResult
                            && rem.Parameters[0].Type == ParameterWrapperType.UInt64
                            && SocialAndGachaWire.UnwrapInt64(rem.Parameters[0]) == bob
                            && SocialAndGachaWire.UnwrapBool(rem.Parameters[1]));
                    }
                    db.Social.ChangeRelationship(alice, bob, "unblock");
                    db.Social.ChangeRelationship(bob, alice, "request");
                    Friend(ServerFriendRpcType.ReplyRequest, bobId, SocialAndGachaWire.WrapBool(true));
                    Friend(ServerFriendRpcType.RemoveFriend, bobId, SocialAndGachaWire.WrapBool(false));
                    Require(!db.Social.IsFriend(bob, alice) && db.Social.Snapshot(alice).Blocked.Count == 0);

                    // 5. Player profile edit RPC (signature, birthday, avatar)
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var signReq = new BitWriter();
                    signReq.U32((uint)EditPlayerInfoCToS.EditPlayerInfoSign);
                    SocialAndGachaWire.WriteWrapperArray(signReq, [SocialAndGachaWire.WrapString("Hello MintServer")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerEditPlayerInfoRPC), signReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientEditPlayerInfoRPC)));

                    Require(persistence.Snapshot.Signature == "Hello MintServer");
                    Require(world.ActorObject(stateGuid).Layout.Get<string>("sign_content") == "Hello MintServer");
                    var bdayReq = new BitWriter();
                    bdayReq.U32((uint)EditPlayerInfoCToS.EditPlayerInfoBirthday);
                    SocialAndGachaWire.WriteWrapperArray(bdayReq, [SocialAndGachaWire.WrapString("05-20")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerEditPlayerInfoRPC), bdayReq.Buffer.Reader());

                    if (assets.AvatarIds.Count > 0)
                    {
                        var avatarReq = new BitWriter();
                        avatarReq.U32((uint)EditPlayerInfoCToS.SetCurAvatarInfo);
                        SocialAndGachaWire.WriteWrapperArray(avatarReq, [SocialAndGachaWire.WrapName(assets.AvatarIds[0])]);
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerEditPlayerInfoRPC), avatarReq.Buffer.Reader());
                    }

                    // 6. Appearance RPC (EquipDyeReq + EquipFashionMask)
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var mintSelection = PlayerAppearanceState.Selection(assets.Appearance, "1019", null);
                    world.ActorObject(conn.Controller).Rpcs.Clear();
                    var dyeReq = new BitWriter();
                    dyeReq.Write(MintServerProtocolProfiles.AppearanceMsgCToSBits, (ulong)AppearanceMsgCToS.EquipDyeReq);
                    SocialAndGachaWire.WriteWrapperArray(dyeReq, [
                        SocialAndGachaWire.WrapName("1019"),
                        SocialAndGachaWire.WrapName(mintSelection.FashionId),
                        SocialAndGachaWire.WrapInt32(2)
                    ]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAppearanceRpc), dyeReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientAppearanceRpc)));

                    var pawn = world.ActorObject(world.Player.PawnGuid).Layout;
                    Require(pawn.Get<int>("dye_id") == 2);
                    var updatedOuter = world.ActorObject(conn.Controller).Rpcs.Single(r => r.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data.Reader();
                    Require(updatedOuter.Bit() && updatedOuter.Packed() == world.Player.InventoryGuid.Value && updatedOuter.Bit());
                    Require(updatedOuter.Read(MintServerProtocolProfiles.InventoryNotifyTypeBits) == 43 && updatedOuter.Bit());
                    var updatedPayload = updatedOuter.Bytes(checked((int)updatedOuter.Read(16)));
                    var updated = InventoryPayloadCodec.DecodeUncompressed(updatedPayload).Reader();
                    Require(updated.Read(16) == 1 && updated.Name().Text == "1019");
                    void Equip(string id, string fashion)
                    {
                        var request = new BitWriter();
                        request.Write(MintServerProtocolProfiles.AppearanceMsgCToSBits, (ulong)AppearanceMsgCToS.EquipReq);
                        SocialAndGachaWire.WriteWrapperArray(request, [SocialAndGachaWire.WrapName(id), SocialAndGachaWire.WrapName(fashion)]);
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAppearanceRpc), request.Buffer.Reader());
                    }
                    before = persistence.Snapshot;
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    Equip("missing", CharacterData.LegacyDefaultFashionId);
                    Equip("1019", "Fashion_1020_1");
                    Require(persistence.Snapshot.Revision == before.Revision && world.ActorObject(stateGuid).Rpcs.Count == 0);
                    Sql("CREATE TRIGGER reject_appearance BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture appearance'); END;");
                    Equip("1019", "Fashion_1019_1");
                    Require(world.ActorObject(stateGuid).Rpcs.Count == 0 && pawn.Get<int>("dye_id") == 2);
                    Require(before.Revision == persistence.Snapshot.Revision && before.Revision == db.LoadPlayer(alice)!.Revision);
                    Sql("DROP TRIGGER reject_appearance");
                    Equip("1019", "Fashion_1019_1");
                    Require(pawn.Get<UnrealName>("fashion_id").Text == "Fashion_1019_1" && pawn.Get<int>("dye_id") == -1);
                    Equip("1019", mintSelection.FashionId);
                    Require(pawn.Get<UnrealName>("fashion_id").Text == CharacterData.LegacyDefaultFashionId && pawn.Get<int>("dye_id") == 2);
                    var maskReq = new BitWriter();
                    maskReq.Write(MintServerProtocolProfiles.AppearanceMsgCToSBits, (ulong)AppearanceMsgCToS.EquipFashionMask);
                    SocialAndGachaWire.WriteWrapperArray(maskReq, [SocialAndGachaWire.WrapName("1019"), SocialAndGachaWire.WrapInt64(5)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAppearanceRpc), maskReq.Buffer.Reader());
                    Require(world.ActorObject(world.Player.PawnGuid).Layout.Get<ulong>("appearance_option_mask") == 5UL);

                    world.Player.SetAppearanceMask("1090", 7UL);
                    Require(pawn.Get<ulong>("appearance_option_mask") == 5UL);

                    // 7. Compose RPC (real transactional recipe execution via InventoryRecipeService)
                    {
                        const string composeTarget = "Equipment_OrangeTicket";
                        Require(assets.Inventory.ComposeIds.Contains(composeTarget) && !assets.Inventory.ComposeIds.Contains("Equipment_BlueTicket"));
                        foreach (var reqPiece in assets.Inventory.Recipe(false, composeTarget))
                            world.Player.InventoryRecipes!.Grant(reqPiece.TemplateId, reqPiece.Quantity, $"seed-cmp-{reqPiece.TemplateId}");
                        world.ActorObject(stateGuid).Rpcs.Clear();
                        before = persistence.Snapshot;
                        foreach (var (type, amount) in new[]
                        {
                            (-1, SocialAndGachaWire.WrapInt32(1)),
                            (ComposeRpcHandler.ComposeMsgType, SocialAndGachaWire.WrapBool(true)),
                            (ComposeRpcHandler.ComposeMsgType, SocialAndGachaWire.WrapInt64(long.MaxValue))
                        })
                        {
                            var invalidRecipe = new BitWriter();
                            SocialAndGachaWire.WriteHottaRpcMessage(invalidRecipe, new([SocialAndGachaWire.WrapName(composeTarget), amount], type));
                            RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerComposeRPC), invalidRecipe.Buffer.Reader());
                            Require(persistence.Snapshot.Revision == before.Revision && world.ActorObject(stateGuid).Rpcs.Count == 0);
                        }
                        var missingCount = new BitWriter();
                        SocialAndGachaWire.WriteHottaRpcMessage(missingCount,
                            new([SocialAndGachaWire.WrapName(composeTarget)], ComposeRpcHandler.ComposeMsgType));
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerComposeRPC), missingCount.Buffer.Reader());
                        Require(persistence.Snapshot.Revision == before.Revision && world.ActorObject(stateGuid).Rpcs.Count == 0);
                        var composeReq = new BitWriter();
                        SocialAndGachaWire.WriteHottaRpcMessage(composeReq, new([
                            SocialAndGachaWire.WrapName(composeTarget),
                            SocialAndGachaWire.WrapInt32(1)
                        ], ComposeRpcHandler.ComposeMsgType));
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerComposeRPC), composeReq.Buffer.Reader());
                        Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientComposeRPC)));
                        var crafted = persistence.Snapshot;
                        Require(crafted.Revision == before.Revision + 1);
                        Require(crafted.Features[InventoryRecipeService.FeatureKey].GetRawText() == before.Features[InventoryRecipeService.FeatureKey].GetRawText());
                        var decompose = new BitWriter();
                        SocialAndGachaWire.WriteHottaRpcMessage(decompose, new([SocialAndGachaWire.WrapName(composeTarget),
                            new(ParameterWrapperType.UInt32, null, [1, 0, 0, 0])], ComposeRpcHandler.DecomposeMsgType));
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerComposeRPC), decompose.Buffer.Reader());
                        Require(persistence.Snapshot.Revision == crafted.Revision + 1);
                        long Count(PlayerData data, string item) => data.Inventory.Where(i => i.TemplateId == item).Sum(i => i.Quantity);
                        Require(Count(persistence.Snapshot, composeTarget) == Count(before, composeTarget));
                        Require(Count(persistence.Snapshot, "Equipment_PurpleTicket") == Count(before, "Equipment_PurpleTicket"));
                    }

                    // 8. Custom map mark RPCs (Add, Modify, persist, and Delete)
                    var addMark1 = new BitWriter();
                    addMark1.Bit(true); addMark1.String("bigworld");
                    addMark1.Bit(true); addMark1.Name(UnrealName.Custom("AreaA"));
                    addMark1.Bit(false); // FloorArea
                    addMark1.Bit(true); addMark1.U32(1);
                    addMark1.Bit(true); addMark1.Vector(new UnrealVector(100, 200, 300));
                    addMark1.Bit(true); addMark1.U32(3);
                    addMark1.Bit(true); addMark1.String("Chest Spot");
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAddMiniMapCustomMarkIcon), addMark1.Buffer.Reader());

                    var addMark2 = new BitWriter();
                    addMark2.Bit(true); addMark2.String("bigworld");
                    addMark2.Bit(false); addMark2.Bit(false); addMark2.Bit(false);
                    addMark2.Bit(true); addMark2.Vector(new UnrealVector(400, 500, 600));
                    addMark2.Bit(true); addMark2.U32(2);
                    addMark2.Bit(true); addMark2.String("Temp Mark");
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAddMiniMapCustomMarkIcon), addMark2.Buffer.Reader());

                    var marksNow = world.Player.Persistence!.Snapshot.Features[MapRecordService.CustomMarksFeatureKey]
                        .Deserialize<List<CustomMarkRecord>>()!;
                    Require(marksNow.Count == 2);

                    var modMark = new BitWriter();
                    modMark.Bit(true); modMark.String(marksNow[0].UniqueId);
                    modMark.Bit(true); modMark.U32(5);
                    modMark.Bit(true); modMark.String("Boss Spot");
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerModifyMiniMapCustomMarkIcon), modMark.Buffer.Reader());

                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var delMark = new BitWriter();
                    delMark.Bit(true); delMark.String(marksNow[1].UniqueId);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerDeleteMiniMapCustomMarkIcon), delMark.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientDeleteMiniMapCustomMarkIcon)));

                    var other = new CustomMarkRecord { UniqueId = "outside", LevelName = "OtherMap" };
                    persistence.SetFeature(MapRecordService.CustomMarksFeatureKey,
                        JsonSerializer.SerializeToElement(world.Maps.CustomMarks.Append(other).ToList()));
                    var markRevision = persistence.Snapshot.Revision;
                    var foreign = new BitWriter();
                    foreign.Bit(true); foreign.String(other.UniqueId);
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerDeleteMiniMapCustomMarkIcon), foreign.Buffer.Reader());
                    Require(persistence.Snapshot.Revision == markRevision && world.ActorObject(stateGuid).Rpcs.Count == 0);
                    Require(world.Maps.CustomMarks.Single().Description == "Boss Spot");
                    var invalidAdd = new BitWriter();
                    invalidAdd.Bit(true); invalidAdd.String(other.LevelName);
                    for (var i = 0; i < 6; i++) invalidAdd.Bit(false);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerAddMiniMapCustomMarkIcon), invalidAdd.Buffer.Reader());
                    Require(persistence.Snapshot.Revision == markRevision);

                    // Use owned item identities and the real static item tables, including duplicate forks.
                    var fork = assets.Equipment.Find("fork_yuren")!;
                    var equipment = assets.Equipment.Find("cell2_style1_1_Blue")!;
                    Require(fork.IsFork && !equipment.IsFork && assets.Equipment.Find("Equipment_OrangeTicket") == null);
                    persistence.Update(data =>
                    {
                        EquipmentService.Grant(data, assets, fork, 2);
                        EquipmentService.Grant(data, assets, equipment, 1);
                    });
                    var grants = persistence.Snapshot.Inventory.TakeLast(3).ToArray();
                    Require(grants.All(i => i.Quantity == 1) && grants[0].InstanceId != grants[1].InstanceId);
                    var forkId = CharacterCultivationService.InventoryIdentity(grants[0].InstanceId);
                    var equipId = CharacterCultivationService.InventoryIdentity(grants[2].InstanceId);
                    var characters = persistence.Snapshot.Characters.Take(2).Select(c => new CharacterItemId(c.Slot, c.Serial)).ToArray();
                    void ApplyEquipment(MintServerRpc operation, CharacterItemId id, CharacterItemId? second = null, bool locked = true)
                    {
                        var request = new BitWriter();
                        request.Bit(true); request.U32(id.Slot); request.U32(id.Serial);
                        if (second is { } next) { request.Bit(true); request.U32(next.Slot); request.U32(next.Serial); }
                        else request.Bit(locked);
                        RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(operation), request.Buffer.Reader());
                    }
                    var equipRevision = persistence.Snapshot.Revision;
                    ApplyEquipment(MintServerRpc.ServerCharacterForkChange, new(1, 101), forkId);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkChange, characters[0], equipId);
                    ApplyEquipment(MintServerRpc.ServerForkItemLocked, equipId);
                    ApplyEquipment(MintServerRpc.ServerEquipmentItemLocked, forkId);
                    ApplyEquipment(MintServerRpc.ServerForkItemLocked, new(2, 201));
                    Require(persistence.Snapshot.Revision == equipRevision);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkChange, characters[0], forkId);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkChange, characters[1], forkId);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkUnequiped, characters[0], forkId);
                    Require(persistence.Snapshot.Revision == equipRevision + 2);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkUnequiped, characters[1], forkId);
                    Require(persistence.Snapshot.Features[EquipmentService.FeatureKey].Deserialize<EquipmentState>()!.EquippedForks.Count == 0);
                    ApplyEquipment(MintServerRpc.ServerCharacterForkChange, characters[1], forkId);
                    ApplyEquipment(MintServerRpc.ServerEquipmentItemLocked, equipId);
                    ApplyEquipment(MintServerRpc.ServerForkItemLocked, forkId);
                    ApplyEquipment(MintServerRpc.ServerForkItemLocked, forkId, locked: false);
                    Require(!persistence.Snapshot.Inventory[^3].Locked);
                    ApplyEquipment(MintServerRpc.ServerForkItemLocked, forkId);

                    // Reject a request sent by a different actor.
                    var spoofEmoji = new BitWriter();
                    SocialAndGachaWire.WriteSaveChatEmojis(spoofEmoji, ["Spoofed"]);
                    RpcDispatcher.Dispatch(session, world.Player.PawnGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerUpdateSaveChatEmojis), spoofEmoji.Buffer.Reader());
                }

                // A new character grant must register just the new identity, without restarting the pawn.
                var limitedConfig = new MintServerConfiguration { ProtocolProfile = profile.ClientVersion, UnlockAllCharacters = false };
                using (var limited = new MintServerWorld(assets, limitedConfig, db, packetProjection: new PlayerPacketProjection()))
                {
                    limited.Player.LoadAccount(db, bob);
                    var conn = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12346)), 100, 200, _ => { });
                    var session = new MintServerSession(conn, limited);
                    session.Login("bob");
                    session.Join();
                    limited.Player.AcknowledgePossession(conn.Controller, limited.Player.PawnGuid);
                    var pool = assets.Gacha.Modules["Lottery_AnHunQu"];
                    var cost = pool.MainCostItem!;
                    var saves = limited.Player.Persistence!;
                    GrantCurrency(saves, cost.ItemId, cost.Quantity);
                    var state = new PersistentGachaState();
                    state.MonopolyPools[pool.ModuleId] = new() { ModuleId = pool.ModuleId, CardPollCount = pool.PoolGuaranteeCount - 1 };
                    saves.SetFeature("gacha.v1", JsonSerializer.SerializeToElement(state));
                    var beforeDraw = saves.Snapshot;
                    Require(beforeDraw.Characters.All(c => assets.Characters[c.Key].CharacterId != "1004"));
                    var roll = new BitWriter();
                    roll.Bit(true);
                    roll.Write(4, (ulong)MonopolyRpcMsgCToS.RollDiceRequest);
                    SocialAndGachaWire.WriteWrapperArray(roll, [SocialAndGachaWire.WrapName(pool.ModuleId), SocialAndGachaWire.WrapBool(false)]);
                    var controllerRpcs = limited.ActorObject(conn.Controller).Rpcs;
                    controllerRpcs.Clear();
                    var actor = limited.Player.StateGuid;
                    RpcDispatcher.Dispatch(session, actor, limited.Actors[actor].Archetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), roll.Buffer.Reader());
                    var afterDraw = db.LoadPlayer(bob)!;
                    Require(afterDraw.Revision == beforeDraw.Revision + 1 && afterDraw.Characters.Count == beforeDraw.Characters.Count + 1);
                    var awarded = afterDraw.Characters.Single(c => assets.Characters[c.Key].CharacterId == "1004");
                    if (assets.WeaponFor(awarded.Key) is { } defaultWeapon)
                        Require(assets.Weapons[afterDraw.Weapons.Single(w => w.InstanceId == awarded.WeaponId).TemplateId] == defaultWeapon);
                    Require(afterDraw.Features["gacha.v1"].Deserialize<PersistentGachaState>()!.MonopolyPools[pool.ModuleId].CardPollCount == 0);
                    var packetOuter = controllerRpcs.Single(r => r.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data.Reader();
                    Require(packetOuter.Bit() && packetOuter.Packed() == limited.Player.InventoryGuid.Value && packetOuter.Bit());
                    Require(packetOuter.Read(MintServerProtocolProfiles.InventoryNotifyTypeBits) == 3 && packetOuter.Bit());
                    var packet = InventoryPayloadCodec.DecodeUncompressed(packetOuter.Bytes(checked((int)packetOuter.Read(16)))).Reader();
                    Require(packet.Read(16) == 1 && packet.Name().Text == "1004" && packet.U32() == awarded.Slot && packet.U32() == awarded.Serial);
                    Require(!controllerRpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientRetryClientRestart)));
                }

                // Reconnect & verify persistence of gacha state, blind-box skip, emojis, and chat history
                var reloaded = db.LoadPlayer(alice)!;
                var gachaJson = reloaded.Features["gacha.v1"].Deserialize<PersistentGachaState>()!;
                Require(gachaJson.SkipBlindBoxAnim);
                Require(gachaJson.MonopolyRecords.Count == 10);
                Require(gachaJson.BlindBoxRecords.Count == 15);
                Require(gachaJson.MonopolyPools.Values.Any(p => p.SelectedCharacter && p.ChooseItemId == "1019" && p.TotalPollCount == 10));

                var savedEmojis = reloaded.Features["social.emojis.v1"].Deserialize<string[]>()!;
                Require(savedEmojis.SequenceEqual(["E_Wave", "E_Heart"]));
                var chatHistory = new SocialService(db.Social).History(alice, SocialService.Gm.Id);
                Require(chatHistory.Any(m => m.Text == "[emoji] mint_smile"));
                Require(reloaded.Signature == "Hello MintServer");
                var savedProfile = reloaded.Features["player.profile.v1"];
                Require(savedProfile.GetProperty("Signature").GetString() == "Hello MintServer");
                Require(savedProfile.GetProperty("Birthday").GetString() == "05-20");
                if (assets.AvatarIds.Count > 0) Require(reloaded.AvatarId == assets.AvatarIds[0]);
                var reloadedMint = reloaded.Characters.First(c => c.Key == "Player_019_Mint");
                Require(reloadedMint.DyeId == 2);
                var savedMasks = reloaded.Features["appearance.masks.v1"].Deserialize<Dictionary<string, ulong>>()!;
                Require(savedMasks["1019"] == 5UL && savedMasks["1090"] == 7UL);
                // A pre-fix save has a stale root signature and the actual edit only in player.profile.v1.
                reloaded.Signature = "old root";
                var legacyRevision = db.SavePlayer(reloaded);
                using (var reconnect = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection()))
                {
                    reconnect.Player.LoadAccount(db, alice);
                    var conn = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                    var session = new MintServerSession(conn, reconnect);
                    session.Login("alice");
                    session.Join();
                    Require(reconnect.Maps.CustomMarks.Single().Description == "Boss Spot");
                    Require(reconnect.ActorObject(reconnect.Player.StateGuid).Layout.Get<string>("sign_content") == "Hello MintServer");
                    var pawn = reconnect.ActorObject(reconnect.Player.PawnGuid).Layout;
                    Require(pawn.Get<int>("dye_id") == 2 && pawn.Get<ulong>("appearance_option_mask") == 5UL);
                    PlayerInitializationSender.QueueActorItems(reconnect, conn);
                    Require(reconnect.ActorObject(reconnect.Player.StateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != profile.Rpc(MintServerRpc.ClientEditPlayerInfoRPC)) return false;
                        var reader = r.Data.Reader();
                        return reader.Bit() && reader.U32() == (uint)EditPlayerInfoSToC.UpdatePlayerInfoBirthday
                            && SocialAndGachaWire.UnwrapNameOrString(SocialAndGachaWire.ReadWrapperArray(reader).Single()) == "05-20";
                    }));
                    Require(db.LoadPlayer(alice)!.Revision == legacyRevision);
                    reconnect.Player.UpdateProfile(p => p.Signature = "");
                    Require(reconnect.ActorObject(reconnect.Player.StateGuid).Layout.Get<string>("sign_content") == "");
                    Require(PlayerProfileState.SignatureFor(db.LoadPlayer(alice)!) == "");
                }
                var reloadedMarks = reloaded.Features[MapRecordService.CustomMarksFeatureKey]
                    .Deserialize<List<CustomMarkRecord>>()!;
                Require(reloadedMarks.Count == 2 && reloadedMarks[0].IconIndex == 5 && reloadedMarks[0].Description == "Boss Spot");
                var reloadedEquip = reloaded.Features[EquipmentService.FeatureKey]
                    .Deserialize<EquipmentState>()!;
                static string Key(CharacterItemId id) => $"{id.Slot}:{id.Serial}";
                var savedFork = reloaded.Inventory.Single(item => item.Container == "FORK" && item.Locked);
                var savedEquipment = reloaded.Inventory.Single(item => item.Container == "EQUIP" && item.Locked);
                var associated = reloaded.Characters[1];
                var savedForkId = Key(CharacterCultivationService.InventoryIdentity(savedFork.InstanceId));
                Require(reloadedEquip.EquippedForks.Single().Key == Key(new(associated.Slot, associated.Serial))
                    && reloadedEquip.EquippedForks.Single().Value == savedForkId
                    && reloadedEquip.LockedEquipments.Contains(Key(CharacterCultivationService.InventoryIdentity(savedEquipment.InstanceId)))
                    && reloadedEquip.LockedForks.Contains(savedForkId));
                using var marksWorld = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection());
                marksWorld.Player.LoadAccount(db, alice);
                Require(marksWorld.Maps.ClearCustomMarks().Single() == reloadedMarks[0].UniqueId && marksWorld.Maps.CustomMarks.Count == 0);
                Require(db.LoadPlayer(alice)!.Features[MapRecordService.CustomMarksFeatureKey]
                    .Deserialize<List<CustomMarkRecord>>()!.Single().UniqueId == "outside");
            }
            finally { dir.Delete(recursive: true); }
        });

        Console.WriteLine($"[RESULT] Gacha and Supplement {count} passed.");
    }
}
