using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using MintServer.Command.Command;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.Tests;

internal static class MapMovementTests
{
    private const string MapPath = "/Game/Maps/MovementFixture";
    private const string BasePath = MapPath + ".MovementFixture.PersistentLevel.Platform.Root";
    private static readonly UnrealVector Outside = new(0, 0, 100);
    private static readonly UnrealVector Inside = new(1000, 0, 100);

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-map-movement-");
        var passed = 0;
        void Check(string name, Action action)
        {
            action(); passed++; Console.WriteLine($"[PASS] Map/movement {name}");
        }
        try
        {
            var assetPath = Path.Combine(directory.FullName, "assets");
            foreach (var file in Directory.EnumerateFiles(TestAssets.Directory, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(assetPath, Path.GetRelativePath(TestAssets.Directory, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
            }
            var catalogPath = Path.Combine(assetPath, "Maps/Worlds.json");
            File.WriteAllText(catalogPath, Catalog);
            var assets = GameAssets.Load(assetPath);

            Check("timestamp reset near first sample and long idle retain move ordering", () =>
            {
                using var session = Session(assets);
                var player = session.World.Player;
                var controller = session.Connection.Controller;
                player.AcceptMove(controller, player.PawnGuid, new(239.9F, Outside, 1));
                player.AcceptMove(controller, player.PawnGuid, new(0.1F, Outside, 1));
                Require(player.LastMove?.Timestamp == 0.1F);
                player.AcceptMove(controller, player.PawnGuid, new(239.95F, Outside, 1));
                Require(player.LastMove?.Timestamp == 0.1F);
                typeof(MintServerPlayerService).GetField("_lastMoveReceivedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(player, Stopwatch.GetTimestamp() - 150 * Stopwatch.Frequency);
                player.AcceptMove(controller, player.PawnGuid, new(150.1F, Outside, 1));
                Require(player.LastMove?.Timestamp == 150.1F);
                player.AcceptMove(controller, player.PawnGuid, new(150F, Outside, 1));
                Require(player.LastMove?.Timestamp == 150.1F);
                player.AcceptMove(controller, player.PawnGuid, new(0.2F, Outside, 1));
                Require(player.LastMove?.Timestamp == 150.1F);
                typeof(MintServerPlayerService).GetField("_lastMoveReceivedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(player, Stopwatch.GetTimestamp() - 91 * Stopwatch.Frequency);
                player.AcceptMove(controller, player.PawnGuid, new(0.2F, Outside, 1));
                Require(player.LastMove?.Timestamp == 0.2F);
            });
            Check("late coordinate and scene confirmations roll back before accepting movement", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "late-confirmation.sqlite3"));
                var account = Account(database, "13800000206");
                using var session = Session(assets, database, account);
                var player = session.World.Player;
                var controller = session.Connection.Controller;
                player.AcceptMove(controller, player.PawnGuid, new(1, Outside, 1));
                player.CheckpointPosition(force: true);
                var revision = database.LoadPlayer(account)!.Revision;
                var timestamp = 2F;
                foreach (var scene in new[] { false, true })
                {
                    Require(scene ? player.TravelToScene(controller, "room", out _) : player.Teleport(controller, Inside, out _));
                    session.Tick();
                    typeof(MintServerPlayerService).GetField("_teleportStarted", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(player, Stopwatch.GetTimestamp() - 11 * Stopwatch.Frequency);
                    player.AcceptMove(controller, player.PawnGuid, new(timestamp++, Inside, 1));
                    Require(player.PendingTeleport == Outside && player.LastMove?.Location == Outside
                        && session.World.Scene == null && Layers(session.World).SequenceEqual(new[] { "World" })
                        && database.LoadPlayer(account)!.Revision == revision,
                        $"Expired scene={scene}: pending={player.PendingTeleport}, last={player.LastMove?.Location}, "
                        + $"scene={session.World.Scene?.Id}, layers={string.Join(',', Layers(session.World))}, "
                        + $"revision={database.LoadPlayer(account)!.Revision}/{revision}.");
                    player.AcceptMove(controller, player.PawnGuid, new(timestamp++, Inside, 1));
                    Require(player.PendingTeleport == Outside && database.LoadPlayer(account)!.Revision == revision);
                    typeof(MintServerPlayerService).GetField("_teleportStarted", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(player, Stopwatch.GetTimestamp() - 11 * Stopwatch.Frequency);
                    player.AcceptMove(controller, player.PawnGuid, new(timestamp++, Inside, 1));
                    Require(player.PendingTeleport == Outside && database.LoadPlayer(account)!.Revision == revision);
                    player.AcceptMove(controller, player.PawnGuid, new(timestamp++, Outside, 1));
                    Require(player.PendingTeleport == null && player.LastMove?.Location == Outside);
                    revision = database.LoadPlayer(account)!.Revision;
                }
            });
            Check("packed bases, flags and bone names consume the complete payload", () =>
            {
                var bits = PackedMove(1, new(1, 2, 3), new(8), UnrealName.Custom("Deck"));
                var reader = bits.Reader();
                var move = CurrentPackedMovement.Read(reader);
                Require(move.MovementBase == new NetworkGuid(8) && move.BaseBone == UnrealName.Custom("Deck")
                    && move.CompressedFlags == 2 && move.Acceleration == new UnrealVector(1, 0, 0) && reader.Remaining == 0);
                Reject(() => CurrentPackedMovement.Read((bits with { Length = bits.Length - 1 }).Reader()));
                Reject(() => CurrentPackedMovement.Read(PackedMove(1, default, default, UnrealName.Custom("Deck")).Reader()));
            });
            Check("server base transforms, updates, static locations and registered bones", () =>
            {
                var movement = new WorldMovement();
                var guid = new NetworkGuid(80);
                var local = new CurrentPackedMovement(1, new(10, 0, 0), 1) { MovementBase = guid };
                Require(!movement.TryResolve(local, out _));
                movement.SetBase(guid, new(new(100, 200, 300), new(0, 90, 0)), true);
                Require(movement.TryResolve(local, out var absolute)); Near(absolute.Location, new(100, 210, 300));
                movement.SetBase(guid, new(new(200, 300, 400), new(90, 0, 0)), true,
                    new Dictionary<UnrealName, MovementTransform> { [UnrealName.Custom("Deck")] = new(new(5, 6, 7), default) });
                Require(movement.TryResolve(local, out absolute)); Near(absolute.Location, new(200, 300, 410));
                Require(movement.TryResolve(local with { BaseBone = UnrealName.Custom("Deck") }, out absolute));
                Near(absolute.Location, new(15, 6, 7));
                Require(!movement.TryResolve(local with { BaseBone = UnrealName.Custom("Missing") }, out _));
                movement.SetBase(guid, new(new(999, 999, 999), default), false);
                Require(movement.TryResolve(local, out absolute) && absolute.Location == local.Location);
                Require(movement.RemoveBase(guid) && !movement.TryResolve(local, out _));
                Require(movement.TryResolve(local, out absolute, allowUnregisteredStaticBases: true) && absolute.Location == local.Location && !absolute.MovementBase.Valid);
                Require(!movement.TryResolve(local with { BaseBone = UnrealName.Custom("Deck") }, out _, allowUnregisteredStaticBases: true));
                try { movement.SetBase(guid, new(new(double.NaN, 0, 0), default), true); throw new InvalidOperationException(); }
                catch (ArgumentException) { }
            });
            Check("configured bases are exported and routed moves save absolute coordinates", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "based.sqlite3"));
                var account = Account(database, "13800000201");
                using var session = Session(assets, database, account);
                var world = session.World;
                var basis = world.Guids.Static(BasePath);
                Require(world.ActorObject(world.GameState).Layout.RequiredExports.Contains(basis));
                Receive(session, PackedMove(1, new(20, 0, 0), new(900)));
                Require(world.Player.LastMove == null && world.Player.PendingTeleport == null);
                Receive(session, PackedMove(1, new(20, 0, 0), basis));
                Near(world.Actors[world.Player.PawnGuid].Position, new(0, 20, 100));
                world.Player.CheckpointPosition(force: true);
                var saved = database.LoadPlayer(account)!;
                Near(new(saved.Position[0], saved.Position[1], saved.Position[2]), new(0, 20, 100));
                Require(saved.PositionMap == MapPath && saved.PositionScene == null);
                world.Movement.SetBase(basis, new(new(0, 100, 100), new(0, 90, 0)), true);
                Receive(session, PackedMove(2, new(20, 0, 0), basis));
                Near(world.Actors[world.Player.PawnGuid].Position, new(0, 120, 100));
            });
            Check("swept hull blocks tunnelling and corrections cannot use the teleport radius", () =>
            {
                using var session = Session(assets);
                var world = session.World; var player = world.Player; var controller = session.Connection.Controller;
                player.AcceptMove(controller, player.PawnGuid, new(1, new(100, 0, 100), 1));
                Require(player.LastMove == null && player.PendingTeleport == Outside);
                player.AcceptMove(controller, player.PawnGuid, new(2, new(5, 0, 100), 1));
                Require(player.LastMove == null);
                player.AcceptMove(controller, player.PawnGuid, new(3, Outside, 1));
                Require(player.PendingTeleport == null && player.LastMove?.Timestamp == 3);
                player.AcceptMove(controller, player.PawnGuid, new(4, new(0, 200, 100), 1));
                player.AcceptMove(controller, player.PawnGuid, new(5, new(100, 200, 100), 1));
                Require(player.LastMove?.Location == new UnrealVector(100, 200, 100));
                Require(!player.Teleport(controller, new(50, 0, 100), out _));
                var policy = world.Map.Movement;
                Require(WorldMovement.CanTraverse(policy, new(0, 110, 100), new(100, 110, 100)));
                Require(!WorldMovement.CanTraverse(policy, new(0, 109, 100), new(100, 109, 100)));
            });
            Check("scene prepare, position confirmation and durable reconnect", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "scenes.sqlite3"));
                var account = Account(database, "13800000202");
                using (var session = Session(assets, database, account))
                {
                    var world = session.World; var player = world.Player; var controller = session.Connection.Controller;
                    var revision = database.LoadPlayer(account)!.Revision;
                    Require(player.TravelToScene(controller, "room", out _) && world.Scene == null);
                    Require(Layers(world).SequenceEqual(new[] { "World", "Room" }));
                    player.AcceptMove(controller, player.PawnGuid, new(1, Inside, 1));
                    Require(world.Scene == null);
                    session.Tick();
                    player.AcceptMove(controller, player.PawnGuid, new(1, Outside, 1));
                    Require(player.PendingTeleport == Inside && database.LoadPlayer(account)!.Revision == revision);
                    player.AcceptMove(controller, player.PawnGuid, new(2, Inside, 1));
                    Require(world.Scene?.Id == "room" && Layers(world).SequenceEqual(new[] { "Room" }));
                    Require(database.LoadPlayer(account)!.PositionScene == "room" && database.LoadPlayer(account)!.PositionMap == MapPath);
                }
                using (var reconnect = Session(assets, database, account))
                {
                    Require(reconnect.World.Scene?.Id == "room" && Layers(reconnect.World).SequenceEqual(new[] { "Room" }));
                    Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == Inside);
                    Require(reconnect.World.Player.TravelToScene(reconnect.Connection.Controller, "world", out _));
                    reconnect.Tick();
                    reconnect.World.Player.AcceptMove(reconnect.Connection.Controller, reconnect.World.Player.PawnGuid, new(1, Outside, 1));
                    Require(reconnect.World.Scene == null && database.LoadPlayer(account)!.PositionScene == null);
                }
            });
            Check("scene timeout rolls back layers and retains source save", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "timeout.sqlite3"));
                var account = Account(database, "13800000203");
                using var session = Session(assets, database, account);
                var player = session.World.Player; var revision = database.LoadPlayer(account)!.Revision;
                Require(player.TravelToScene(session.Connection.Controller, "room", out _));
                session.Tick();
                typeof(MintServerPlayerService).GetField("_teleportStarted", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(player, Stopwatch.GetTimestamp() - 11 * Stopwatch.Frequency);
                player.ExpireTeleport();
                Require(player.PendingTeleport == Outside && session.World.Scene == null && Layers(session.World).SequenceEqual(new[] { "World" })
                    && database.LoadPlayer(account)!.Revision == revision);
                player.AcceptMove(session.Connection.Controller, player.PawnGuid, new(1, Inside, 1));
                Require(player.LastMove == null && database.LoadPlayer(account)!.Revision == revision);
            });
            Check("failed scene transaction can retry without publishing target state", () =>
            {
                var path = Path.Combine(directory.FullName, "scene-failure.sqlite3");
                using var database = new MintServerDatabase(path); var account = Account(database, "13800000204");
                using var session = Session(assets, database, account); var player = session.World.Player;
                using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                sql.Open(); using var command = sql.CreateCommand();
                command.CommandText = "CREATE TRIGGER reject_scene BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'scene test failure'); END";
                command.ExecuteNonQuery();
                Require(player.TravelToScene(session.Connection.Controller, "room", out _));
                session.Tick();
                player.AcceptMove(session.Connection.Controller, player.PawnGuid, new(1, Inside, 1));
                Require(session.World.Scene == null && player.PendingTeleport == Inside && player.LastMove == null
                    && database.LoadPlayer(account)!.PositionScene == null);
                command.CommandText = "DROP TRIGGER reject_scene"; command.ExecuteNonQuery();
                player.AcceptMove(session.Connection.Controller, player.PawnGuid, new(1, Inside, 1));
                Require(session.World.Scene?.Id == "room" && database.LoadPlayer(account)!.PositionScene == "room");
            });
            Check("named scene points use the existing RPC and world states stay isolated", () =>
            {
                using var first = Session(assets); using var second = Session(assets);
                var controller = first.Connection.Controller;
                var name = new BitWriter(); name.Bit(true); name.Name(UnrealName.Custom("RoomEntrance"));
                RpcDispatcher.Dispatch(first, controller, first.World.Actors[controller].Archetype, 177, name.Buffer.Reader());
                Require(first.World.Player.PendingTeleport == Inside && second.World.Player.PendingTeleport == null
                    && Layers(second.World).SequenceEqual(new[] { "World" }));
                Require(!second.World.Player.TravelToScene(second.Connection.Controller, "unverified-map", out _));
            });
            Check("gravity prediction uses accepted samples and rejects hover or long steps", () =>
            {
                using var session = Session(assets); var player = session.World.Player; var controller = session.Connection.Controller;
                Require(player.TravelToScene(controller, "fall", out _));
                session.Tick();
                player.AcceptMove(controller, player.PawnGuid, new(1, new(0, 1000, 100), 1));
                player.AcceptMove(controller, player.PawnGuid, new(1.1F, new(0, 1000, 95), 3));
                player.AcceptMove(controller, player.PawnGuid, new(1.2F, new(0, 1000, 80), 3));
                Require(player.LastMove?.Timestamp == 1.2F && player.PendingTeleport == null);
                player.AcceptMove(controller, player.PawnGuid, new(1.3F, new(0, 1000, 80), 3));
                Require(player.LastMove?.Timestamp == 1.2F && player.PendingTeleport == new UnrealVector(0, 1000, 80));
                var physics = new WorldMovement(); var policy = session.World.MovementDefinition;
                Require(!physics.TryValidate(policy, Outside, new(1, Outside, 3), new(3, Outside, 3), out _));
                Require(!physics.TryValidate(policy, Outside, null, new(1, new(0, 0, 500), 3), out _));
                policy = policy with { JumpVelocity = 500, JumpFlagMask = 1 };
                Require(physics.TryValidate(policy, Outside, new(1, Outside, 1),
                    new(1.1F, new(0, 0, 145), 3) { CompressedFlags = 1 }, out _));
                Require(physics.TryValidate(policy, new(0, 0, 145), new(1.1F, new(0, 0, 145), 3),
                    new(1.2F, new(0, 0, 180), 3) { CompressedFlags = 1 }, out _));
            });
            Check("scene command retains explicit console UID and lists scene points", () =>
            {
                using var session = Session(assets);
                session.World.ActorObject(session.World.Player.StateGuid).Layout.Set("role_id", 10001UL);
                var manager = new CommandManager(); var sender = new ConsoleCommandSender(new Logger("MapMovementTests"));
                var context = new CommandContext(new(), assets, null, [session]);
                try { manager.Parse("/scene room", sender); throw new InvalidOperationException(); } catch (ArgumentException) { }
                Require(manager.Execute(manager.Parse("/maps", sender), context).Contains("RoomEntrance", StringComparison.Ordinal));
                Require(manager.Execute(manager.Parse("/scene room @10001", sender), context).Contains("queued", StringComparison.Ordinal));
            });
            Check("catalog rejects ambiguous points, invalid geometry and bases from another map", () =>
            {
                var node = JsonNode.Parse(Catalog)!; var map = node["Maps"]![0]!;
                map["Scenes"]![0]!["Teleports"]!["Outside"] = new JsonArray(1, 2, 3);
                var invalid = Path.Combine(directory.FullName, "invalid.json");
                void Invalid() { File.WriteAllText(invalid, node.ToJsonString()); Reject(() => WorldCatalog.Load(invalid)); }
                Invalid();
                map["Scenes"]![0]!["Teleports"]!.AsObject().Remove("Outside");
                map["MovementBases"]![0]!["Path"] = "/Game/Maps/Other.Other.Root"; Invalid();
                map["MovementBases"]![0]!["Path"] = BasePath;
                map["Movement"]!["CollisionBoxes"]![0]!["Maximum"] = new JsonArray(0, 0, 0); Invalid();
            });
            Check("explicit spawn and removed scene definitions do not reuse stale scene coordinates", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "spawn.sqlite3"));
                var account = Account(database, "13800000205");
                using (var session = Session(assets, database, account))
                {
                    session.World.Player.TravelToScene(session.Connection.Controller, "room", out _);
                    session.Tick();
                    session.World.Player.AcceptMove(session.Connection.Controller, session.World.Player.PawnGuid, new(1, Inside, 1));
                }
                using (var explicitSpawn = Session(assets, database, account, new() { Map = "fixture", SpawnPosition = [0, 200, 100] }))
                    Require(explicitSpawn.World.Scene == null && explicitSpawn.World.Actors[explicitSpawn.World.Player.PawnGuid].Position == new UnrealVector(0, 200, 100));
                var saved = database.LoadPlayer(account)!; saved.PositionScene = "removed-room"; database.SavePlayer(saved);
                using var missingScene = Session(assets, database, account);
                Require(missingScene.World.Scene == null && missingScene.World.Actors[missingScene.World.Player.PawnGuid].Position == Outside);
            });
            Console.WriteLine($"[RESULT] Map/movement {passed} passed; configured fixtures and synthetic client only");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Require(bool value, string message = "Map/movement assertion failed.")
    {
        if (!value) throw new InvalidOperationException(message);
    }
    private static void Near(UnrealVector a, UnrealVector b) => Require(Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(a.Z - b.Z) < 1e-6);
    private static void Reject(Action action)
    {
        try { action(); throw new InvalidOperationException("Invalid map/movement data was accepted."); } catch (InvalidDataException) { }
    }
    private static long Account(MintServerDatabase database, string phone) =>
        database.RegisterPhone(phone, Encoding.UTF8.GetBytes("map-movement-test-password"), true, out _)!.UserId;
    private static string[] Layers(MintServerWorld world) =>
        world.ActorObject(world.DataLayers).Layout.Get<UnrealName[]>("rep_active_data_layer_names").Select(name => name.Text!).ToArray();
    private static MintServerSession Session(GameAssets assets, MintServerDatabase? database = null, long? account = null, MintServerConfiguration? config = null)
    {
        var world = new MintServerWorld(assets, config ?? new() { Map = "fixture" }, database, packetProjection: new PlayerPacketProjection());
        if (database != null && account is { } id) world.Player.LoadAccount(database, id);
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world); session.Login("map-movement-fixture"); session.Join();
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        return session;
    }
    private static void Receive(MintServerSession session, BitBuffer bits) => RpcDispatcher.Dispatch(session, session.World.Player.PawnGuid,
        session.World.Actors[session.World.Player.PawnGuid].Archetype, 42, bits.Reader());
    private static BitBuffer PackedMove(float time, UnrealVector position, NetworkGuid basis, UnrealName? bone = null)
    {
        var body = new BitWriter(); body.Rotation(default); body.PackedVector(default, 10);
        body.F32(time); body.PackedVector(new(1, 0, 0), 10); body.PackedVector(position, 100); body.Rotation(default);
        body.Bit(true); body.Write(8, 2); body.Bit(basis.Valid); if (basis.Valid) body.Packed(basis.Value);
        body.Bit(bone != null); if (bone is { } name) body.Name(name); body.Bit(false);
        body.Bit(false); body.Bit(false); body.Bit(false);
        var rpc = new BitWriter(); rpc.Bit(true); rpc.Packed((uint)body.Position); rpc.Bits(body.Buffer); return rpc.Buffer;
    }

    private const string Catalog = """
        {
          "Maps": [{
            "Id": "fixture", "Path": "/Game/Maps/MovementFixture", "Spawn": [0, 0, 100],
            "ActiveDataLayers": ["World"], "LoadedDataLayers": ["WorldLoaded"], "Teleports": {"Outside": [0, 0, 100]},
            "MovementBases": [{"Path": "/Game/Maps/MovementFixture.MovementFixture.PersistentLevel.Platform.Root",
              "Position": [0, 0, 100], "Rotation": [0, 90, 0], "Relative": true}],
            "Movement": {"HalfExtents": [10, 10, 20], "CollisionBoxes": [{"Minimum": [40, -100, -100], "Maximum": [60, 100, 300]}]},
            "Scenes": [
              {"Id": "room", "Spawn": [1000, 0, 100], "ActiveDataLayers": ["Room"],
                "LoadedDataLayers": ["RoomLoaded"], "Teleports": {"RoomEntrance": [1000, 0, 100]}},
              {"Id": "fall", "Spawn": [0, 1000, 100], "ActiveDataLayers": ["Fall"], "LoadedDataLayers": [], "Teleports": {},
                "Movement": {"GravityZ": -1000, "GravityTolerance": 0.2, "MaximumMoveSeconds": 0.5}}
            ]
          }]
        }
        """;
}
