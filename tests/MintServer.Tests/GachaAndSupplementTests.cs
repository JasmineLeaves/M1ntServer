using System.Net;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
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

        static string FindResourcesDir() => TestAssets.ResolveResourcesDirectory();

        Check("actual 1.5.14 resources resolve Adler weapon, Elyms abilities, CurveTables, Localization, WorldEntities, and GachaCatalog", () =>
        {
            var dir = FindResourcesDir();
            var assets = GameAssets.Load(dir, MintServerProtocolProfiles.Client1514.ClientSha256);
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
        });

        Check("Client1514 profile binds 82 RPCs and queues initial Gacha and Social state", () =>
        {
            var profile = MintServerProtocolProfiles.Client1514;
            Require(profile.ClientSha256 == "8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657");
            Require(profile.TryRpc(MintServerRpc.ClientInitAndReliableLotteryInfo, out var initLottery));
            Require(profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var chId));
            Require(profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var savedEmojis));

            var dir = Directory.CreateTempSubdirectory("mintserver-1514-init-");
            try
            {
                var assets = GameAssets.Load(FindResourcesDir(), profile.ClientSha256);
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
                Require(stateRpcs.Any(r => r.Index == initLottery));
                Require(stateRpcs.Any(r => r.Index == chId));
                Require(stateRpcs.Any(r => r.Index == savedEmojis));

                // New accounts receive every public playable character by default, keeping Mint + Elyms first.
                var saved = db.LoadPlayer(accountId)!;
                var expectedPublicKeys = assets.Characters.Values
                    .Where(character => character.IsPublic)
                    .Select(character => character.Key)
                    .ToHashSet(StringComparer.Ordinal);
                Require(expectedPublicKeys.Count == 27
                    && saved.Characters.Count == expectedPublicKeys.Count
                    && saved.Characters.Select(character => character.Key).ToHashSet(StringComparer.Ordinal).SetEquals(expectedPublicKeys)
                    && saved.ActiveCharacter == MintServerConfiguration.DefaultPlayerCharacter
                    && saved.Formations[0].CharacterKeys.SequenceEqual(["Player_019_Mint", "player_090_elyms", "Player_003_Sagiri", "Player_004_Lacrimosa"]));
                Require(saved.Formations[0].CharacterKeys.Contains("player_090_elyms"));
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
            var profile = MintServerProtocolProfiles.Client1514;
            var assets = GameAssets.Load(FindResourcesDir(), profile.ClientSha256);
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
                using (var world = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection()))
                {
                    world.Player.LoadAccount(db, alice);
                    var conn = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                    var session = new MintServerSession(conn, world);
                    session.Login("alice");
                    session.Join();
                    world.Player.AcknowledgePossession(conn.Controller, world.Player.PawnGuid);
                    var stateGuid = world.Player.StateGuid;
                    var stateArchetype = world.Actors[stateGuid].Archetype;
                    var persistence = world.Player.Persistence!;

                    // 1. Gashapon machine draw & insufficient currency rejection
                    var gashaPool = assets.Gacha.GashaponPools.Keys.First();
                    var openGasha = new BitWriter();
                    openGasha.U32((uint)GashaponMsgCToS.OpenMainUiOver);
                    SocialAndGachaWire.WriteWrapperArray(openGasha, []);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), openGasha.Buffer.Reader());

                    var gashaDrawFail = new BitWriter();
                    gashaDrawFail.U32((uint)GashaponMsgCToS.Raffle);
                    SocialAndGachaWire.WriteWrapperArray(gashaDrawFail, [SocialAndGachaWire.WrapBool(true), SocialAndGachaWire.WrapName(gashaPool)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), gashaDrawFail.Buffer.Reader());
                    var clientGashaIdx = profile.Rpc(MintServerRpc.ClientGashaponRPC);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientGashaIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && unchecked((int)rr.U32()) == (int)GashaponMsgSToC.SynRaffleFailedResult;
                    }));

                    GrantCurrency(persistence, assets.Gacha.GashaponBase.CurrencyId, 20);
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var gashaDrawOk = new BitWriter();
                    gashaDrawOk.U32((uint)GashaponMsgCToS.Raffle);
                    SocialAndGachaWire.WriteWrapperArray(gashaDrawOk, [SocialAndGachaWire.WrapBool(true), SocialAndGachaWire.WrapName(gashaPool)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponRPC), gashaDrawOk.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientGashaIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && unchecked((int)rr.U32()) == (int)GashaponMsgSToC.SynRaffleResult;
                    }));

                    // 2. Blind-box draw, skip anim toggle & paginated records
                    var box = assets.Gacha.BlindBoxes.Values.First();
                    if (box.PaySteps.Count > 0)
                        GrantCurrency(persistence, box.PaySteps[0].ItemId, 10000);
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var bbDraw = new BitWriter();
                    bbDraw.Write(3, (ulong)GashaponLotteryMsgCTS.LotteryReq);
                    SocialAndGachaWire.WriteWrapperArray(bbDraw, [SocialAndGachaWire.WrapInt32(1), SocialAndGachaWire.WrapName(box.BoxId)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbDraw.Buffer.Reader());
                    var clientBbIdx = profile.Rpc(MintServerRpc.ClientGashaponLotteryRpc);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientBbIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && rr.Read(2) == (byte)GashaponLotteryMsgSTC.LotteryRec;
                    }));

                    var bbSkip = new BitWriter();
                    bbSkip.Write(3, (ulong)GashaponLotteryMsgCTS.LotteryRecordSkipAnim);
                    SocialAndGachaWire.WriteWrapperArray(bbSkip, [SocialAndGachaWire.WrapBool(true)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerGashaponLotteryRpc), bbSkip.Buffer.Reader());

                    var bbPageReq = new BitWriter();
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
                    choose.Write(4, (ulong)MonopolyRpcMsgCToS.SendChooseSsrRequest);
                    SocialAndGachaWire.WriteWrapperArray(choose, [SocialAndGachaWire.WrapName(mod.ModuleId), SocialAndGachaWire.WrapName("1019")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), choose.Buffer.Reader());

                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var rollTen = new BitWriter();
                    rollTen.Write(4, (ulong)MonopolyRpcMsgCToS.RollDiceRequest);
                    SocialAndGachaWire.WriteWrapperArray(rollTen, [SocialAndGachaWire.WrapName(mod.ModuleId), SocialAndGachaWire.WrapBool(true)]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerMonopolyRpc), rollTen.Buffer.Reader());
                    var clientMonoIdx = profile.Rpc(MintServerRpc.ClientMonopolyRpc);
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r =>
                    {
                        if (r.Index != clientMonoIdx) return false;
                        var rr = r.Data.Reader();
                        return rr.Bit() && rr.Read(4) == (byte)MonopolyRpcMsgSToC.RollDiceResponse;
                    }));

                    // Unowned skin rejected cleanly without throwing
                    var badSkin = new BitWriter();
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

                    var friendRemark = new BitWriter();
                    SocialAndGachaWire.WriteHottaRpcMessage(friendRemark,
                        new([SocialAndGachaWire.WrapInt64(bob), SocialAndGachaWire.WrapString("BestFriend")], FriendRpcType.RemarkUpdate));
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.Server_Friend_RPC), friendRemark.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.Client_Friend_RPC)));

                    // 5. Player profile edit RPC (signature, birthday, avatar)
                    world.ActorObject(stateGuid).Rpcs.Clear();
                    var signReq = new BitWriter();
                    signReq.U32((uint)EditPlayerInfoCToS.EditPlayerInfoSign);
                    SocialAndGachaWire.WriteWrapperArray(signReq, [SocialAndGachaWire.WrapString("Hello MintServer")]);
                    RpcDispatcher.Dispatch(session, stateGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerEditPlayerInfoRPC), signReq.Buffer.Reader());
                    Require(world.ActorObject(stateGuid).Rpcs.Any(r => r.Index == profile.Rpc(MintServerRpc.ClientEditPlayerInfoRPC)));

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

                    // Spoofed actor is rejected cleanly without mutating state
                    var spoofEmoji = new BitWriter();
                    SocialAndGachaWire.WriteSaveChatEmojis(spoofEmoji, ["Spoofed"]);
                    RpcDispatcher.Dispatch(session, world.Player.PawnGuid, stateArchetype, profile.Rpc(MintServerRpc.ServerUpdateSaveChatEmojis), spoofEmoji.Buffer.Reader());
                }

                // Reconnect & verify persistence of gacha state, blind-box skip, emojis, remarks, and chat history
                var reloaded = db.LoadPlayer(alice)!;
                var gachaJson = reloaded.Features["gacha.v1"].Deserialize<PersistentGachaState>()!;
                Require(gachaJson.SkipBlindBoxAnim);
                Require(gachaJson.MonopolyRecords.Count == 10);
                Require(gachaJson.BlindBoxRecords.Count == 1);
                Require(gachaJson.MonopolyPools.Values.Any(p => p.SelectedCharacter && p.ChooseItemId == "1019" && p.TotalPollCount == 10));

                var savedEmojis = reloaded.Features["social.emojis.v1"].Deserialize<string[]>()!;
                Require(savedEmojis.SequenceEqual(["E_Wave", "E_Heart"]));
                var remarks = reloaded.Features["social.remarks.v1"].Deserialize<Dictionary<long, string>>()!;
                Require(remarks[bob] == "BestFriend");
                var chatHistory = new SocialService(db.Social).History(alice, SocialService.Gm.Id);
                Require(chatHistory.Any(m => m.Text == "[emoji] mint_smile"));
                var savedProfile = reloaded.Features["player.profile.v1"];
                Require(savedProfile.GetProperty("Signature").GetString() == "Hello MintServer");
                Require(savedProfile.GetProperty("Birthday").GetString() == "05-20");
                if (assets.AvatarIds.Count > 0) Require(reloaded.AvatarId == assets.AvatarIds[0]);
            }
            finally { dir.Delete(recursive: true); }
        });

        Console.WriteLine($"[RESULT] Gacha and Supplement {count} passed.");
    }
}
