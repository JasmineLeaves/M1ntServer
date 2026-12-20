using MintServer.GameServer.Game.MintServer.Domain;
using System.Net;
using System.Net.Sockets;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.WebServer.MintServer;

namespace MintServer.Tests;

internal static class MintServerTests
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, Action verify)
        {
            verify(); count++; Console.WriteLine($"[PASS] MintServer {name}");
        }
        static void Require(bool condition) { if (!condition) throw new InvalidOperationException("MintServer assertion failed."); }
        static byte[] Terminated(BitBuffer buffer) { var writer = new BitWriter(); writer.Bits(buffer); return writer.Terminate(); }

        Check("attribute RPC routes cover every server-bound RPC enum", () =>
        {
            var incoming = Enum.GetValues<MintServerRpc>().Where(rpc =>
            {
                var name = rpc.ToString();
                return name.StartsWith("Server", StringComparison.Ordinal)
                    || name.StartsWith("HTServer", StringComparison.Ordinal)
                    || name.EndsWith("ToServer", StringComparison.Ordinal)
                    || name == "TryGrantExecutionExtraDrop";
            }).Distinct().ToArray();
            Require(incoming.Length == RpcDispatcher.RegisteredRpcCount);
            Require(incoming.All(RpcDispatcher.HasRoute));
        });        Check("packed integers, FString, FName and bit offsets round trip", () =>
        {
            var writer = new BitWriter(); writer.Write(3, 5);
            uint[] values = [0, 1, 127, 128, 16383, 16384, uint.MaxValue];
            foreach (var value in values) writer.Packed(value);
            writer.String("MintServer 测试"); writer.Name(new(255, null)); writer.Name(UnrealName.Custom("DefaultFashion"));
            var reader = writer.Buffer.Reader(); Require(reader.Read(3) == 5);
            foreach (var value in values) Require(reader.Packed() == value);
            Require(reader.String() == "MintServer 测试" && reader.Name() == new UnrealName(255, null));
            Require(reader.Name() == UnrealName.Custom("DefaultFashion") && reader.Remaining == 0);
            Require(Convert.ToHexString(Terminated(PlayerRpcPackets.Initialization(ReferenceProtocol.Profile).First().Data)) == "0100000000005600000002");
        });
        Check("quantized vectors preserve signed values and raw double fallback", () =>
        {
            foreach (var value in new[] { new UnrealVector(-79551.5, 158422.4, 4939.1), new UnrealVector(), new UnrealVector(1E20, -1E20, 0) })
            {
                var writer = new BitWriter(); writer.PackedVector(value, 10);
                var result = writer.Buffer.Reader().PackedVector(10);
                Require(result == value);
            }
        });
        Check("packet notification survives two complete 14-bit wraps", () =>
        {
            var client = new PacketNotify(3999, 16380);
            var server = new PacketNotify(16379, 4000);
            void Transfer(PacketNotify sender, PacketNotify receiver)
            {
                var writer = new BitWriter(); sender.WriteHeader(writer); sender.Commit();
                var header = receiver.ReadHeader(writer.Buffer.Reader());
                Require(receiver.SequenceDelta(header) == 1);
                receiver.Receive(header);
                Require(receiver.SequenceDelta(header) == 0);
            }
            for (var i = 0; i < 32780; i++)
            {
                Transfer(client, server); Transfer(server, client);
                Require(client.PendingRecords <= 1 && server.PendingRecords <= 1);
                Require(client.HistoryLength <= 2 && server.HistoryLength <= 2);
            }
        });
        Check("reliable partial bunches include final fragment across wrap", () =>
        {
            var channel = new ChannelState(1021, 0);
            var first = new Bunch { Reliable = true, Partial = true, PartialInitial = true, Sequence = 1022, Data = new([0x55], 8) };
            var middle = first with { PartialInitial = false, Sequence = 1023, Data = new([0xAA], 8) };
            var final = first with { PartialInitial = false, PartialFinal = true, Sequence = 0, Data = new([5], 3) };
            Require(channel.Receive(final) == null && channel.Receive(first) == null);
            var complete = channel.Receive(middle);
            Require(complete != null && complete.Data.Length == 19 && complete.Data.Data.SequenceEqual(new byte[] { 0x55, 0xAA, 5 }));
            Require(channel.Receive(final) == null);
        });
        Check("FlatBuffers and GameSDK frame projection preserves schema fields", () =>
        {
            var config = new MintServerConfiguration { PlayerCharacter = "Player_039_Fadia" };
            var bytes = GameSdkPackets.Travel(config);
            var (id, payload) = GameSdkPackets.Parse(bytes[4..]);
            var table = new FlatTable(payload);
            Require(id == 1117 && table.UInt64(0) == 131644 && table.UInt64(7) == 1337);
            Require(table.String(1) == "Molly" && table.String(4) == config.AdvertisedGameAddress);
            Require(table.String(8)?.EndsWith("Player_039_Fadia_C", StringComparison.Ordinal) == true);
            var version = new FlatTable(GameSdkPackets.Parse(GameSdkPackets.Version(new(IPAddress.Loopback, 12345))[4..]).Payload);
            Require(version.String(0) == "20200704" && version.UInt32(2) == 12345 && version.UInt32(5) == uint.MaxValue);
            Require(version.UInt64(8) - version.UInt64(7) == 3 * 3600 * 1000);
        });
        Check("malformed bounded wire data fails without allocations from untrusted lengths", () =>
        {
            Action[] invalid = [() => new BitReader([]).Read(1), () => BitBuffer.FromTerminated([0]),
                () => new BitReader([255, 255, 255, 255, 255]).Packed(), () => new FlatTable(new byte[8]),
                () => GameSdkPackets.Parse(new byte[8])];
            foreach (var action in invalid)
            {
                var rejected = false;
                try { action(); } catch (InvalidDataException) { rejected = true; }
                Require(rejected);
            }
        });
        var directory = TestAssets.Directory;
        var assets = GameAssets.Load(directory);
        var config = new MintServerConfiguration { AssetsPath = directory, PlayerCharacter = "Player_039_Fadia" };
        Check("reference assets load and all generated profile types have encoders", () =>
        {
            Require(assets.Characters.ContainsKey(config.PlayerCharacter) && assets.FunctionIds.Count > 0 && assets.AvatarIds.Count > 0);
            Require(assets.Characters[config.PlayerCharacter].Abilities.Count > 0);
            var names = new[] { "GenericActor", "GameplayDebugger", "InventoryComponent", "HTPlayerCharacter", "HTAttributeSet",
                "AbilitySystemComponent", "StateManagerComponent", "GameplayAbilitySpec", "PlayerControllerBase", "PlayerState",
                "UltraDynamicWeather", "WeaponBase", "WorldDataLayers", "GameExperienceComponent", "HTGameState" };
            foreach (var name in names)
            {
                var layout = MintServerLayouts.Create(name, ReferenceProtocol.Profile);
                var writer = new BitWriter(); ReplicationPackets.WriteLayout(writer, layout, full: true);
                foreach (var property in layout.Fields.Where(property => property.Index != 0)) ReplicationPackets.WriteProperty(writer, property);
                Require(writer.Position > 0);
            }
        });
        Check("world initialization, possession, inventory, heartbeat and rename follow reference", () =>
        {
            var world = new MintServerWorld(assets, config, ReferenceProtocol.Profile);
            var other = new MintServerWorld(assets, config, ReferenceProtocol.Profile);
            var output = new List<byte[]>();
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, output.Add);
            var session = new MintServerSession(connection, world);
            session.Login("test-user"); session.Join();
            var controller = world.ActorObject(connection.Controller);
            var pawn = controller.Layout.Get<NetworkGuid>("pawn");
            var stateId = controller.Layout.Get<NetworkGuid>("player_state");
            var state = world.ActorObject(stateId);
            Require(connection.Channels.Keys.SequenceEqual(new uint[] { 3, 4, 5, 6, 7, 11 }));
            Require(!world.ActorObject(pawn).Layout.Get<bool>("server_ready_flag"));
            world.Player.AcknowledgePossession(connection.Controller, new(999999));
            Require(!world.ActorObject(pawn).Layout.Get<bool>("server_ready_flag"));
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            Require(world.ActorObject(pawn).Layout.Get<bool>("server_ready_flag"));
            PlayerInitializationSender.QueueActorItems(world, connection);
            Require(state.Rpcs.Select(rpc => rpc.Index).SequenceEqual(new uint[] { 470, 262, 369, 368, 168 }));
            var name = new BitWriter(); name.Bit(true); name.String("CSharp");
            RpcDispatcher.Dispatch(session, stateId, world.Actors[stateId].Archetype, 676, name.Buffer.Reader());
            RpcDispatcher.Dispatch(session, stateId, world.Actors[stateId].Archetype, 479, new BitReader([]));
            Require(state.Layout.Get<string>("str_role_name") == "CSharp" && state.Rpcs[^1].Index == 167);
            Require(other.Actors.Count == 2 && other.Objects.Count < world.Objects.Count);
            session.Tick(); connection.Flush();
            Require(output.Count > 6 && output.All(packet => packet.Length <= 1200));
            Require(world.Objects.Values.All(value => value.Rpcs.Count == 0));
        });
        Check("shared GameWorld tracks PlayerInstance membership without sharing per-session actor state", () =>
        {
            var shared = new GameWorld(assets, config);
            using var firstWorld = new MintServerWorld(assets, config, ReferenceProtocol.Profile,
                packetProjection: new PlayerPacketProjection(), gameWorld: shared);
            using var secondWorld = new MintServerWorld(assets, config, ReferenceProtocol.Profile,
                packetProjection: new PlayerPacketProjection(), gameWorld: shared);
            var firstConnection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var secondConnection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12346)), 100, 200, _ => { });
            using var first = new MintServerSession(firstConnection, firstWorld);
            using var second = new MintServerSession(secondConnection, secondWorld);
            first.Login("world-one"); first.Join();
            second.Login("world-two"); second.Join();
            Require(shared.Players.Count == 2 && shared.Players.Contains(firstWorld.PlayerInstance)
                && shared.Players.Contains(secondWorld.PlayerInstance));
            Require(firstWorld.Actors.Count == secondWorld.Actors.Count
                && !ReferenceEquals(firstWorld.Actors, secondWorld.Actors));
            first.Dispose();
            firstWorld.Events.Publish(new CharactersAcquiredEvent([config.PlayerCharacter]));
            Require(shared.Players.Count == 1 && shared.Players.Contains(secondWorld.PlayerInstance));
            second.Dispose();
            Require(shared.Players.Count == 0);
        });
        Check("response projection does not acknowledge or mutate game state", () =>
        {
            var value = new ReplicatedObject(MintServerLayouts.Create("PlayerState", ReferenceProtocol.Profile));
            value.Layout.Set("str_role_name", "unchanged");
            var before = value.Layout.Fields.Select(property => property.HasChanges).ToArray();
            var first = new BitWriter(); var second = new BitWriter();
            ReplicationPackets.WriteObject(first, new(7), value, actor: true, full: true);
            ReplicationPackets.WriteObject(second, new(7), value, actor: true, full: true);
            Require(first.Buffer.Data.SequenceEqual(second.Buffer.Data));
            Require(before.SequenceEqual(value.Layout.Fields.Select(property => property.HasChanges)));
        });
        Console.WriteLine($"[RESULT] MintServer {count} passed, 0 failed");
    }
}
