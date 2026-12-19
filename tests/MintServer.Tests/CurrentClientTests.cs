using System.Net;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.WebServer.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.Configuration;
using MintServer.GameServer.Game.MintServer;
using MintServer.Database;
using System.Text;

namespace MintServer.Tests;

internal static class CurrentClientTests
{
    public static void Run()
    {
        var profile = MintServerProtocolProfiles.CurrentClient;
        var count = 0;
        void Check(string name, Action verify) { verify(); count++; Console.WriteLine($"[PASS] Current client {name}"); }
        static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Current-client assertion failed."); }
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unconfirmed protocol data was accepted.");
        }

        Check("RPC identities distinguish client builds, direction and owning layout", () =>
        {
            Require(profile.TryServerRpc("PlayerControllerBase", 213, out var items) && items == MintServerRpc.ServerRequestActorItems);
            Require(!profile.TryServerRpc("PlayerControllerBase", 197, out _));
            Require(profile.TryServerRpc("PlayerState", 512, out var heartbeat) && heartbeat == MintServerRpc.ServerHeartbeat);
            Require(!profile.TryServerRpc("PlayerControllerBase", 512, out _));
            Require(!profile.TryServerRpc("PlayerState", 169, out _));
            Require(profile.Rpc(MintServerRpc.ClientHeartbeatResponse) == 169);
            Require(ReferenceProtocol.Profile.Rpc(MintServerRpc.ServerHeartbeat) == 479);
        });
        Check("current stateless challenge carries the native SDK network override", () =>
        {
            var input = new BitWriter();
            input.Bit(false); input.Write(8, 3); input.Write(8, 3); input.Write(8, 0); input.Write(8, 7);
            input.U32(0); input.Write(16, 0);
            var handshake = new StatelessHandshake(profile);
            var reply = handshake.Receive(new(1, 2, new(IPAddress.Loopback, 12345)), input.Buffer.Reader())
                ?? throw new InvalidOperationException("Current-client challenge was not generated.");
            var reader = BitBuffer.FromTerminated(reply.Data).Reader();
            Require(reader.Read(2) == 1 && reader.Read(3) == 2 && reader.Bit() && !reader.Bit());
            Require(reader.Read(8) == 3 && reader.Read(8) == 3 && reader.Read(8) == 1 && reader.Read(8) == 7);
            Require(reader.U32() == 0);
        });
        Check("attribute projection uses observed handles in increasing order", () =>
        {
            var layout = MintServerLayouts.Create("HTAttributeSet", profile);
            Require(layout["atk_base"].Handle == 21 && layout["crit_base"].Handle == 25);
            Require(layout["satiety_max_base"].Handle == 301 && layout["satiety_max_cur"].Handle == 302);
            Require(layout.Fields.Select(field => field.Handle).SequenceEqual(layout.Fields.Select(field => field.Handle).Order()));
            layout.Set("atk_base", 75F);
            var output = new BitWriter(); ReplicationPackets.WriteLayout(output, layout, full: false);
            // Packed handle 21 (0x2a), IEEE-754 75 (0x42960000), terminator 0.
            Require(Convert.ToHexString(output.Buffer.Data) == "2A0000964200" && output.Position == 48);
        });
        Check("actual controller cache bound retains the native plus-one encoding", () =>
        {
            var layout = MintServerLayouts.Create("PlayerControllerBase", profile);
            Require(layout.MaximumIndex == 229);
            var writer = new BitWriter(); writer.Compressed(96, layout.MaximumIndex + 1);
            Require(writer.Position == 8 && writer.Buffer.Data[0] == 96);
            Require(MintServerLayouts.Create("InventoryComponent", profile).MaximumIndex == 12);
        });
        Check("expanded world layouts use current kinds and exact owner classes", () =>
        {
            var player = MintServerLayouts.Create("PlayerState", profile);
            Require(player.MaximumIndex == 907 && player["avatar_id"].Handle == 131);
            Require(player["play_time_seconds"].Kind == "PropertyF64");
            Require(player["player_world_time_seconds_delta"].Kind == "PropertyF64");
            var abilities = MintServerLayouts.Create("AbilitySystemComponent", profile);
            Require(abilities.MaximumIndex == 86 && abilities["satiety_change_time"].Kind == "PropertyF64");
            Require(abilities["activatable_abilities"].Handle == 0 && abilities["activatable_abilities"].Index == 7);
            var state = MintServerLayouts.Create("HTGameState", profile);
            Require(state.MaximumIndex == 41 && state["hotta_server_date_time_now"].Kind == "PropertyI64");
            Require(MintServerLayouts.Create("WorldDataLayers", profile).MaximumIndex == 16);
            const string character = "/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C";
            var pawn = MintServerLayouts.Create("HTPlayerCharacter", profile, character);
            Require(pawn.MaximumIndex == 222 && pawn["fashion_id"].Handle == 95 && pawn["server_ready_flag"].Handle == 94);
        });
        Check("unobserved characters fall back cleanly to 1.6.5 Mint template while null and historical 1.5.6 reject uncaptured actors", () =>
        {
            Reject(() => MintServerLayouts.Create("HTPlayerCharacter", profile));
            Reject(() => MintServerLayouts.Create("HTPlayerCharacter", HistoricalClientProfiles.CurrentClient,
                "/Game/Blueprints/Character/Player/Player_039_Fadia.Player_039_Fadia_C"));
            var fallback = MintServerLayouts.Create("HTPlayerCharacter", profile,
                "/Game/Blueprints/Character/Player/Player_039_Fadia.Player_039_Fadia_C");
            Require(fallback.MaximumIndex == 222 && profile.CanStart);
            profile.EnsureReady();
        });
        Check("current ability FastArray selects delta-struct mode and scoped spec handles", () =>
        {
            var layout = MintServerLayouts.Create("AbilitySystemComponent", profile);
            var items = new AbilityArray();
            var spec = MintServerLayouts.Create("GameplayAbilitySpec", profile);
            spec.Set("handle", 10000);
            spec.Set("source_object", new NetworkGuid(26));
            items.Add(spec);
            layout.Set("activatable_abilities", items);
            var writer = new BitWriter();
            ReplicationPackets.WriteProperty(writer, layout["activatable_abilities"]);
            var reader = writer.Buffer.Reader();
            Require(reader.Bit());
            Require(reader.U32() == 1 && reader.U32() == 0 && reader.U32() == 0 && reader.U32() == 1);
            Require(reader.U32() == 1 && reader.Bit());
            Require(reader.Packed() == 1 && reader.U32() == 10000);
            Require(reader.Packed() == 2 && reader.Packed() == 0);
            Require(reader.Packed() == 3 && reader.U32() == 0);
            Require(reader.Packed() == 4 && reader.U32() == 0);
            Require(reader.Packed() == 5 && reader.Packed() == 26);
            Require(reader.Packed() == 6 && reader.Bit());
            Require(reader.Packed() == 7 && reader.Read(16) == 0 && reader.Packed() == 0);
            Require(reader.Packed() == 0 && reader.Remaining == 0);
            layout.Acknowledge();
            writer = new BitWriter();
            ReplicationPackets.WriteProperty(writer, layout["activatable_abilities"]);
            reader = writer.Buffer.Reader();
            Require(reader.Bit() && reader.U32() == 1); // A full snapshot must retain delta-struct mode and header even without a dirty flag.
        });
        Check("current world spawns and emits initialization with an observed character", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            var config = new MintServerConfiguration { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" };
            var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection());
            var output = new List<byte[]>();
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, output.Add);
            var session = new MintServerSession(connection, world);
            session.Login("9_1337"); session.Join();
            var controller = world.ActorObject(connection.Controller);
            var pawn = controller.Layout.Get<NetworkGuid>("pawn");
            Require(world.ActorObject(pawn).Layout.Get<uint>("item_net_id_solt") == 1
                && world.ActorObject(pawn).Layout.Get<uint>("item_net_id_serial") == 1);
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            PlayerInitializationSender.QueueActorItems(world, connection);
            Require(controller.Rpcs.Any(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)));
            var state = world.ActorObject(controller.Layout.Get<NetworkGuid>("player_state"));
            Require(state.Layout.Get<ulong>("role_id") == 1204UL && state.Layout.Get<string>("str_role_name") == "Molly");
            var components = world.Objects[pawn].Children.Select(child => world.Objects[child].Layout);
            var abilitySystem = components.Single(layout => layout.Name == "AbilitySystemComponent");
            var attributeSet = components.Single(layout => layout.Name == "HTAttributeSet");
            Require(abilitySystem.Get<float>("hp_current") == 1000F && abilitySystem.Get<float>("max_hp") == 1000F
                && abilitySystem.Get<float>("max_hp_temp") == 1000F);
            Require(attributeSet.Get<float>("hp_max_base") == 1000F && attributeSet.Get<float>("hp_max_cur") == 1000F);
            var expectedInit = new uint[]
                {
                    profile.Rpc(MintServerRpc.ClientPlayerProperties),
                    profile.Rpc(MintServerRpc.ClientDataLayer),
                    profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                    profile.Rpc(MintServerRpc.ClientQuestInfo)
                }
                .Concat(Enumerable.Repeat(profile.Rpc(MintServerRpc.ClientFunctionUnlock), assets.FunctionActivationIds.Count))
                .Append(profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)).ToArray();
            var postInitAllowed = new HashSet<uint>
            {
                world.Profile.Rpc(MintServerRpc.ClientInitAndReliableLotteryInfo),
                world.Profile.Rpc(MintServerRpc.ClientUpdateSaveChatEmojis),
                world.Profile.Rpc(MintServerRpc.ClientUpdateChatChannelId),
                world.Profile.Rpc(MintServerRpc.Client_Friend_RPC),
            };
            Require(state.Rpcs.Take(expectedInit.Length).Select(rpc => rpc.Index).SequenceEqual(expectedInit)
                && state.Rpcs.Skip(expectedInit.Length).All(rpc => postInitAllowed.Contains(rpc.Index)));
            session.Tick(); connection.Flush();
            Require(output.Count > 6 && output.All(packet => packet.Length <= 1200));
        });
        Check("packed moves update only the possessed pawn and ignore malformed or stale samples", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            using var world = new MintServerWorld(assets, new() { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("9_1337"); session.Join();
            var pawn = world.ActorObject(connection.Controller).Layout.Get<NetworkGuid>("pawn");
            var actor = world.Actors[pawn];
            var start = actor.Position;
            var landing = new UnrealVector(start.X + 5, start.Y - 3, start.Z - 20);
            var packet = PackedMove(1, landing);
            var decoded = CurrentPackedMovement.Read(packet.Reader());
            Require(decoded.Timestamp == 1 && decoded.Location == landing && decoded.MovementMode == 3
                && decoded.Rotation == new UnrealRotation(0, 90, 0) && decoded.Velocity == new UnrealVector(10, -20, 0));
            Require(CurrentPackedMovement.Read(PackedMove(1, landing, based: true).Reader()).MovementBase == new NetworkGuid(8));
            Require(!CurrentPackedMovement.Read(PackedMove(1, landing, based: true, basisGuid: 0).Reader()).MovementBase.Valid);
            Reject(() => CurrentPackedMovement.Read(PackedMove(float.NaN, landing).Reader()));

            void Receive(NetworkGuid owner, BitBuffer bits) => RpcDispatcher.Dispatch(session, owner,
                actor.Archetype, profile.Rpc(MintServerRpc.ServerMovePacked), bits.Reader());
            Receive(pawn, packet);
            Require(actor.Position == start && world.Player.LastMove == null);
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            Receive(connection.Controller, packet);
            Receive(pawn, packet with { Length = packet.Length - 1 });
            Require(actor.Position == start && world.Player.LastMove == null);
            Receive(pawn, packet);
            Require(actor.Position == landing && world.Player.LastMove == decoded);
            Receive(pawn, PackedMove(1, start));
            Receive(pawn, PackedMove(0.5F, start));
            Require(actor.Position == landing && world.Player.LastMove == decoded);
        });
        Check("inventory RPC uses the generic struct sequence and observed field index", () =>
        {
            var rpc = InventoryRpcPackets.Inventory("1033", 1, 1, profile);
            var reader = rpc.Data.Reader();
            Require(rpc.Index == 6 && reader.Bit() && reader.Read(16) == 1);
            Require(reader.Name() == UnrealName.Custom("1033") && reader.U32() == 1 && reader.U32() == 1);
            Require(reader.Remaining == 0);
        });
        Check("inventory initialization loads complete details for distinct character items", () =>
        {
            var items = new CharacterInventoryItem[]
            {
                new("1033", 1, 1, 11, 1234, "DefaultFashion", -1),
                new("1019", 7, 8, 23, 5678, "SavedFashion", 2)
            };
            var rpc = InventoryRpcPackets.InitialInventoryItems(new(28), items, profile);
            var outer = rpc.Data.Reader();
            Require(rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage) && outer.Bit() && outer.Packed() == 28);
            Require(outer.Bit() && outer.Read(7) == 3 && outer.Bit());
            var payloadLen = checked((int)outer.Read(16));
            var payload = outer.Bytes(payloadLen);
            Require(!outer.Bit() && outer.Remaining == 0);
            var reader = InventoryPayloadCodec.DecodeUncompressed(payload).Reader();
            Require(reader.Read(16) == 2);
            foreach (var item in items)
            {
                Require(reader.Name() == UnrealName.Custom(item.ItemId) && reader.U32() == item.Slot && reader.U32() == item.Serial);
                Require(reader.Read(64) == 1 && reader.U32() == 0 && reader.Read(64) == 0 && reader.Read(64) == 0);
                Require(reader.Read(16) == 1);
                Require(reader.U32() == item.Level && reader.U32() == 0);
                Require(reader.U32() == 0 && reader.U32() == 0 && reader.U32() == 0);
                Require(reader.F32() == 1 && reader.F32() == 1000 && reader.F32() == 100);
                Require(reader.F32() == 0 && reader.F32() == 100);
                Require(reader.F64() == 0 && reader.F32() == 100 && !reader.Bit());
                Require(reader.U32() == item.Experience);
                for (var i = 0; i < 6; i++) Require(reader.Read(16) == 0);
                // 1.6.5 StolenAbilityNetInfo: 2x empty SoftObjectPath (FString SaveNum=0 at EngineNetVer=28) + float TargetAtk.
                for (var s = 0; s < 2; s++) Require(reader.U32() == 0);
                Require(reader.F32() == 0);
                Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 1);
                Require(reader.Name() == UnrealName.Custom(item.FashionId) && unchecked((int)reader.U32()) == item.DyeId);
                Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 0);
                for (var i = 0; i < 4; i++) Require(reader.U32() == 0);
                for (var i = 0; i < 5; i++) Require(reader.Read(16) == 0);
                Require(reader.F64() == 0 && reader.Read(64) == 0 && !reader.Bit() && reader.U32() == 0);
                Require(reader.String() == "");
            }
            Require(reader.Remaining == 0);
        });
        Check("character initialization projects every saved character without changing the save", () =>
        {
            var directory = Directory.CreateTempSubdirectory("mintserver-character-page-");
            try
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "players.sqlite3"));
                var account = database.RegisterPhone("13800000001", Encoding.UTF8.GetBytes("test-password"), true, out _)
                    ?? throw new InvalidDataException("Missing test account");
                var assets = GameAssets.Load(TestAssets.Directory);
                var persistence = new PlayerPersistence(database, assets, account.UserId, "player_033_adler");
                persistence.Update(data =>
                {
                    data.Characters[0].Level = 11;
                    data.Characters[0].Experience = 1234;
                    data.Characters[0].FashionId = "SavedFashion";
                    data.Characters[0].DyeId = 2;
                    data.Characters.Add(new() { Key = "Player_019_Mint", Slot = 7, Serial = 8, Level = 23, Experience = 5678 });
                });
                var before = persistence.Snapshot;
                using var world = new MintServerWorld(assets, new() { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                world.Player.LoadAccount(database, account.UserId);
                var session = new MintServerSession(connection, world);
                session.Login("9_test"); session.Join();
                PlayerInitializationSender.QueueActorItems(world, connection);
                var actual = world.ActorObject(connection.Controller).Rpcs.Single(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data;
                var inventory = world.Objects.Single(pair => pair.Value.Layout.Name == "InventoryComponent").Key;
                var expected = InventoryRpcPackets.InitialInventoryItems(inventory,
                    [new("1033", 1, 1, 11, 1234, "SavedFashion", 2), new("1019", 7, 8, 23, 5678, "DefaultFashion", -1)], profile).Data;
                Require(actual.Length == expected.Length && actual.Data.SequenceEqual(expected.Data));
                var after = database.LoadPlayer(account.UserId) ?? throw new InvalidDataException("Missing saved player");
                Require(after.Revision == before.Revision && after.Characters[0].Experience == 1234 && after.Characters[1].Serial == 8);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
        Check("current quest initialization appends one native bool bit", () =>
        {
            var sequence = PlayerRpcPackets.Initialization(profile).ToArray();
            Require(sequence.Select(rpc => rpc.Index).SequenceEqual(new uint[]
            {
                profile.Rpc(MintServerRpc.ClientDataLayer),
                profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                profile.Rpc(MintServerRpc.ClientQuestInfo),
                profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)
            }));
            var quest = sequence[2].Data.Reader();
            Require(quest.Bit() && quest.Read(16) == 0);
            for (var i = 0; i < 5; i++) Require(!quest.Bit());
            Require(quest.Remaining == 0 && sequence[2].Data.Length == 22);
            var layer = sequence[0].Data.Reader();
            Require(layer.Bit() && layer.Read(16) == 0 && layer.U32() == 0 && layer.U32() == 43 && layer.Remaining == 0);
        });
        Check("new double and signed-time encoders preserve 64-bit values", () =>
        {
            var state = MintServerLayouts.Create("PlayerState", profile);
            state.Set("play_time_seconds", 1234.5D);
            var bytes = new BitWriter(); ReplicationPackets.WriteProperty(bytes, state["play_time_seconds"]);
            Require(bytes.Position == 64 && bytes.Buffer.Reader().F64() == 1234.5D);
            var gameState = MintServerLayouts.Create("HTGameState", profile);
            gameState.Set("hotta_server_date_time_now", -1L);
            bytes = new BitWriter(); ReplicationPackets.WriteProperty(bytes, gameState["hotta_server_date_time_now"]);
            Require(bytes.Position == 64 && bytes.Buffer.Reader().Read(64) == ulong.MaxValue);
        });
        Check("profile selection is explicit and rejects unknown builds", () =>
        {
            Require(ReferenceEquals(profile, MintServerProtocolProfiles.Select("current")));
            Require(ReferenceEquals(profile, MintServerProtocolProfiles.Select(profile.Id)));
            Require(ReferenceEquals(MintServerProtocolProfiles.Client165, MintServerProtocolProfiles.Select(profile.ClientSha256!)));
            Reject(() => MintServerProtocolProfiles.Select("unknown-client"));
            var before = MintServerLayouts.Create("HTAttributeSet", ReferenceProtocol.Profile)["atk_base"].Handle;
            _ = MintServerLayouts.Create("HTAttributeSet", profile);
            Require(before == 17 && MintServerLayouts.Create("HTAttributeSet", ReferenceProtocol.Profile)["atk_base"].Handle == 17);
        });
        Check("current GameSDK login accepts confirmed appended optional fields", () =>
        {
            object?[] fields = ["current", "test", "", 0, "", "", "", "", "", "", "", "", "", "Windows",
                1U, 2U, 3U, "extension"];
            var payload = FlatTable.Build(fields);
            GameSdkPackets.ValidateLogin(payload, profile);
            GameSdkPackets.ValidateLogin(FlatTable.Build(fields[..14]), profile);
            Require(new FlatTable(payload).String(17) == "extension");
            var frame = GameSdkPackets.Frame(1106, payload);
            var parsed = GameSdkPackets.Parse(frame[4..]);
            Require(parsed.MessageId == 1106 && parsed.Payload.SequenceEqual(payload));
        });
        Check("current Hotta container encodes both routing flags before owner", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            var rpc = PlayerRpcPackets.PlayerProperties(new(26), assets, profile);
            Require(rpc.Index == profile.Rpc(MintServerRpc.ClientPlayerProperties));
            var reader = rpc.Data.Reader();
            Require(reader.Bit() && reader.Read(16) == 1 && reader.Read(2) == 0);
            Require(reader.U32() == 0 && reader.Packed() == 26);
            Require(reader.U32() == MintServerLayouts.HottaProperties.Length);
        });
        Check("current UI unlock payload contains complete FNames and disabling only clears that property", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            Require(assets.FunctionIds.Contains("Friend", StringComparer.Ordinal)
                && assets.FunctionActivationIds.Contains("Friend", StringComparer.Ordinal));
            Dictionary<string, byte[]> ReadProperties(BitBuffer packet, uint owner)
            {
                var reader = packet.Reader();
                Require(reader.Bit() && reader.Read(16) == 1 && reader.Read(2) == 0);
                Require(reader.U32() == 0 && reader.Packed() == owner);
                var count = reader.U32();
                var properties = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    var name = reader.Name().Text ?? throw new InvalidDataException("Expected custom property name");
                    properties.Add(name, reader.Bytes(checked((int)reader.U32())));
                    Require(reader.U32() == 0);
                }
                Require(reader.Remaining == 0);
                return properties;
            }
            foreach (var showAll in new[] { true, false })
            {
                var config = new MintServerConfiguration { PlayerCharacter = "player_033_adler", ShowAllGameUi = showAll };
                using var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection());
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                var session = new MintServerSession(connection, world);
                session.Login("ui-fixture"); session.Join();
                PlayerInitializationSender.QueueActorItems(world, connection);
                var owner = world.Player.GetActorItemsSnapshot().State;
                var packet = world.ActorObject(owner).Rpcs.Single(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientPlayerProperties));
                var properties = ReadProperties(packet.Data, owner.Value);
                var names = new BitReader(properties["FunctionUnlockArray"]);
                Require(names.Read(16) == (showAll ? (ulong)assets.FunctionIds.Count : 0));
                if (showAll)
                {
                    foreach (var id in assets.FunctionIds)
                    {
                        Require(!names.Bit() && names.String() == id && names.U32() == 0);
                    }
                }
                Require(names.Remaining < 8 && names.Read(names.Remaining) == 0);
                var defaults = ReadProperties(PlayerRpcPackets.PlayerProperties(owner, assets, world.Profile).Data, owner.Value);
                foreach (var (name, value) in properties.Where(pair => pair.Key != "FunctionUnlockArray"))
                {
                    Require(defaults[name].SequenceEqual(value));
                }
                if (showAll)
                {
                    Require(properties["FunctionUnlockArray"].SequenceEqual(defaults["FunctionUnlockArray"]));
                }
            }
        });
        Console.WriteLine($"[RESULT] Current client {count} passed, 0 failed; real client not exercised");
    }

    private static BitBuffer PackedMove(float time, UnrealVector location, bool based = false, uint basisGuid = 8)
    {
        var body = new BitWriter();
        void Sample(float timestamp)
        {
            body.Rotation(new(0, 90, 0));
            body.PackedVector(new(10, -20, 0), 10);
            body.F32(timestamp);
            body.PackedVector(new(1, 0, 0), 10);
            body.PackedVector(location, 100);
            body.Rotation(new(0, 180, 0));
            body.Bit(false);
            body.Bit(based);
            if (based) body.Packed(basisGuid);
            body.Bit(false);
            body.Bit(true); body.Write(8, 3);
        }
        Sample(time);
        body.Bit(true); body.Bit(false); Sample(0.75F); // Pending move.
        body.Bit(true); Sample(0.25F); // Old move must not overwrite the latest sample.
        body.Bit(false);
        var packet = new BitWriter();
        packet.Bit(true);
        packet.Packed((uint)body.Position);
        packet.Bits(body.Buffer);
        return packet.Buffer;
    }
}
