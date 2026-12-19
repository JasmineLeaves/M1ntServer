using System.Globalization;
using System.Net;
using MintServer.Command.Command;
using MintServer.Util;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using Microsoft.Data.Sqlite;

namespace MintServer.Tests;

internal static class MapTeleportTests
{
    public static void Run()
    {
        var assets = GameAssets.Load(TestAssets.Directory);
        var directory = Directory.CreateTempSubdirectory("mintserver-map-teleport-");
        var passed = 0;
        var manager = new CommandManager();
        var sender = new ConsoleCommandSender(new Logger("CommandTests"));
        string Execute(string text, IReadOnlyCollection<MintServerSession> sessions) =>
            manager.Execute(manager.Parse(text, sender), new(new(), assets, null, sessions));
        void Check(string name, Action action) { action(); passed++; Console.WriteLine($"[PASS] Map/teleport {name}"); }
        static void Require(bool value) { if (!value) throw new InvalidOperationException("Map/teleport assertion failed."); }
        try
        {
            Check("catalog retains the observed world and rejects unknown maps", () =>
            {
                var map = assets.Worlds.Resolve("bigworld");
                Require(ReferenceEquals(map, assets.Worlds.Resolve(map.Path)) && map.ActiveDataLayers.Count == 8
                    && map.LoadedDataLayers.Count == 1 && map.Teleports.Count == 0);
                try { assets.Worlds.Resolve("missing-map"); throw new InvalidOperationException(); }
                catch (InvalidDataException) { }
                Require(!WorldCatalog.IsValidPosition(new(double.NaN, 0, 0))
                    && !WorldCatalog.IsValidPosition(new(0, double.PositiveInfinity, 0))
                    && !WorldCatalog.IsValidPosition(new(0, 0, 1e9)));
            });
            Check("ClientSetLocation matches independent IEEE754 wire bytes and observed RPC index", () =>
            {
                var profile = MintServerProtocolProfiles.CurrentClient;
                var packet = TeleportPackets.SetLocation(profile, new(1, -2, 3));
                Require(packet.Index == profile.Rpc(MintServerRpc.ClientSetLocation) && packet.Data.Length == 194
                    && Convert.ToHexString(packet.Data.Data) == "010000000000E07F0000000000000080010000000000108000");
                var travelRpc = profile.Rpc(MintServerRpc.ServerTravelToTeleport);
                Require(travelRpc == 182
                    && profile.TryServerRpc("PlayerControllerBase", travelRpc, out var rpc)
                    && rpc == MintServerRpc.ServerTravelToTeleport);
                Require(!profile.TryServerRpc("PlayerState", travelRpc, out _));
            });
            Check("native map unlock uses the observed PlayerState RPC and complete FName payload", () =>
            {
                var profile = MintServerProtocolProfiles.CurrentClient;
                var dataLayerRpc = profile.Rpc(MintServerRpc.ClientDataLayer);
                var submittedQuestRpc = profile.Rpc(MintServerRpc.ClientSubmittedQuest);
                var questInfoRpc = profile.Rpc(MintServerRpc.ClientQuestInfo);
                var unlockRpc = profile.Rpc(MintServerRpc.ClientFunctionUnlock);
                var initFinishedRpc = profile.Rpc(MintServerRpc.ClientInitialRpcsFinished);
                var initialization = PlayerRpcPackets.Initialization(profile, ["ditu"]).ToArray();
                Require(initialization.Select(rpc => rpc.Index).SequenceEqual(new[] { dataLayerRpc, submittedQuestRpc, questInfoRpc, unlockRpc, initFinishedRpc }));
                var map = initialization[3];
                Require(unlockRpc == 309
                    && !profile.TryServerRpc("PlayerState", unlockRpc, out _)
                    && map.Data.Length == 106
                    && Convert.ToHexString(map.Data.Data) == "1500000090A5D1D5010000000000");
                var reader = map.Data.Reader();
                Require(reader.Bit() && reader.Name().Text == "ditu" && reader.Remaining == 0);
                Require(PlayerRpcPackets.Initialization(profile).Select(rpc => rpc.Index)
                    .SequenceEqual(new[] { dataLayerRpc, submittedQuestRpc, questInfoRpc, initFinishedRpc }));
                var reference = ReferenceProtocol.Profile;
                var baseline = PlayerRpcPackets.Initialization(reference).ToArray();
                var unchanged = PlayerRpcPackets.Initialization(reference, ["ditu"]).ToArray();
                Require(baseline.Length == unchanged.Length && baseline.Zip(unchanged).All(pair =>
                    pair.First.Index == pair.Second.Index && pair.First.Data.Length == pair.Second.Data.Length
                    && pair.First.Data.Data.SequenceEqual(pair.Second.Data.Data)));
            });
            Check("map activation follows UI policy on the owning PlayerState before initialization finishes", () =>
            {
                foreach (var profile in new[] { "current", "native-current" })
                {
                    foreach (var enabled in new[] { true, false })
                    {
                        using var session = Session(assets, new()
                        {
                            ProtocolProfile = profile, PlayerCharacter = "player_033_adler", ShowAllGameUi = enabled
                        }, "map-unlock-test");
                        var world = session.World;
                        var unlockRpc = world.Profile.Rpc(MintServerRpc.ClientFunctionUnlock);
                        var snapshot = world.Player.GetActorItemsSnapshot();
                        var state = world.ActorObject(snapshot.State);
                        var before = state.Rpcs.Count;
                        PlayerInitializationSender.QueueActorItems(world, session.Connection);
                        var initialization = state.Rpcs.Skip(before).ToArray();
                        var expected = new[]
                            {
                                world.Profile.Rpc(MintServerRpc.ClientPlayerProperties),
                                world.Profile.Rpc(MintServerRpc.ClientDataLayer),
                                world.Profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                                world.Profile.Rpc(MintServerRpc.ClientQuestInfo)
                            }
                            .Concat(Enumerable.Repeat(unlockRpc, enabled ? assets.FunctionActivationIds.Count : 0))
                            .Append(world.Profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)).ToArray();
                        var postInitAllowed = new HashSet<uint>
                        {
                            world.Profile.Rpc(MintServerRpc.ClientInitAndReliableLotteryInfo),
                            world.Profile.Rpc(MintServerRpc.ClientUpdateSaveChatEmojis),
                            world.Profile.Rpc(MintServerRpc.ClientUpdateChatChannelId),
                            world.Profile.Rpc(MintServerRpc.Client_Friend_RPC),
                        };
                        Require(initialization.Take(expected.Length).Select(rpc => rpc.Index).SequenceEqual(expected)
                            && initialization.Skip(expected.Length).All(rpc => postInitAllowed.Contains(rpc.Index)));
                        var unlocks = initialization.Where(rpc => rpc.Index == unlockRpc).ToArray();
                        if (enabled)
                        {
                            Require(unlocks.Length == assets.FunctionActivationIds.Count);
                            for (var i = 0; i < unlocks.Length; i++)
                            {
                                var argument = unlocks[i].Data.Reader();
                                Require(argument.Bit() && !argument.Bit()
                                    && argument.String() == assets.FunctionActivationIds[i]
                                    && argument.U32() == 0 && argument.Remaining == 0);
                            }
                        }
                        Require(world.Objects.Values.Where(value => !ReferenceEquals(value, state))
                            .All(value => value.Rpcs.All(rpc => rpc.Index != unlockRpc)));
                    }
                }
            });
            Check("spawn overrides reach the controller and pawn on join", () =>
            {
                using var session = Session(assets, new() { Map = "bigworld", SpawnPosition = [10, 20, 30] }, "spawn-test");
                var world = session.World;
                Require(world.Actors[world.Player.PawnGuid].Position == new UnrealVector(10, 20, 30));
                Require(world.ActorObject(session.Connection.Controller).Layout.Get<UnrealVector>("spawn_location") == new UnrealVector(10, 20, 30));
                var reader = session.Connection.Channels[7].Actor;
                Require(reader == world.DataLayers);
            });
            Check("readiness, invalid input, unknown IDs and owner checks cannot move a player", () =>
            {
                using var session = Session(assets, new(), "guard-test");
                var player = session.World.Player;
                Require(!player.Teleport(session.Connection.Controller, new(1, 2, 3), out _));
                player.AcknowledgePossession(session.Connection.Controller, player.PawnGuid);
                Require(!player.Teleport(new(999), new(1, 2, 3), out _));
                Require(!player.Teleport(session.Connection.Controller, new(double.NaN, 0, 0), out _));
                Require(!player.TeleportTo(session.Connection.Controller, "unobserved-id", out _));
                var travelRpc = session.World.Profile.Rpc(MintServerRpc.ServerTravelToTeleport);
                RpcDispatcher.Dispatch(session, session.Connection.Controller, session.World.Actors[session.Connection.Controller].Archetype,
                    travelRpc, new BitBuffer([1], 1).Reader());
                var numberedName = new BitWriter();
                numberedName.Bit(true); numberedName.Bit(false); numberedName.String("spawn"); numberedName.U32(1);
                RpcDispatcher.Dispatch(session, session.Connection.Controller, session.World.Actors[session.Connection.Controller].Archetype,
                    travelRpc, numberedName.Buffer.Reader());
                Require(player.PendingTeleport == null);
            });
            Check("queued teleports wait for location confirmation and survive reconnect", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "players.sqlite3"));
                var account = database.RegisterPhone("13800000001", Encoding.UTF8.GetBytes("test-password"), true, out _)
                    ?? throw new InvalidOperationException("Test account creation failed.");
                var target = new UnrealVector(1000, -2000, 3000);
                using (var session = Session(assets, new(), "persist-test", database, account.UserId))
                {
                    var world = session.World;
                    var player = world.Player;
                    var controller = session.Connection.Controller;
                    var original = world.Actors[player.PawnGuid].Position;
                    player.AcknowledgePossession(controller, player.PawnGuid);
                    player.AcceptMove(controller, player.PawnGuid, new(1, original, 1));
                    var before = database.LoadPlayer(account.UserId)!;
                    Require(player.Teleport(controller, target, out _));
                    Require(player.PendingTeleport == target && database.LoadPlayer(account.UserId)!.Revision == before.Revision);
                    Require(!player.Teleport(controller, new(7, 8, 9), out _));
                    player.AcceptMove(controller, player.PawnGuid, new(2, original, 1));
                    Require(player.PendingTeleport == target && world.Actors[player.PawnGuid].Position == original
                        && player.LastMove!.Value.Timestamp == 1);
                    player.AcceptMove(controller, player.PawnGuid, new(3, target, 1));
                    Require(player.PendingTeleport == null && world.Actors[player.PawnGuid].Position == target);
                    var saved = database.LoadPlayer(account.UserId)!;
                    Require(saved.Position.SequenceEqual(new double[] { 1000, -2000, 3000 }) && saved.PositionMap == world.Map.Path);
                    player.AcceptMove(controller, player.PawnGuid, new(2, original, 1));
                    Require(world.Actors[player.PawnGuid].Position == target);
                }
                using var reconnect = Session(assets, new(), "reconnect-test", database, account.UserId);
                Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == target);
                var mismatched = database.LoadPlayer(account.UserId)!;
                mismatched.PositionMap = "/Game/Maps/AnotherMap";
                database.SavePlayer(mismatched);
                using var otherMap = Session(assets, new(), "other-map-test", database, account.UserId);
                Require(otherMap.World.Actors[otherMap.World.Player.PawnGuid].Position == assets.Worlds.Resolve("bigworld").Spawn);
            });
            Check("storage failures leave the last accepted position intact and can be retried", () =>
            {
                var path = Path.Combine(directory.FullName, "failing-save.sqlite3");
                using var database = new MintServerDatabase(path);
                var account = database.RegisterPhone("13800000002", Encoding.UTF8.GetBytes("test-password"), true, out _)!
                    ?? throw new InvalidOperationException("Test account creation failed.");
                using var session = Session(assets, new(), "storage-test", database, account.UserId);
                var world = session.World;
                var player = world.Player;
                var controller = session.Connection.Controller;
                player.AcknowledgePossession(controller, player.PawnGuid);
                var start = world.Actors[player.PawnGuid].Position;
                var target = new UnrealVector(2000, 3000, 4000);
                var revision = database.LoadPlayer(account.UserId)!.Revision;
                using var injection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                injection.Open();
                using var command = injection.CreateCommand();
                command.CommandText = "CREATE TRIGGER reject_teleport BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'test storage failure'); END;";
                command.ExecuteNonQuery();
                Require(player.Teleport(controller, target, out _));
                player.AcceptMove(controller, player.PawnGuid, new(1, target, 1));
                Require(player.PendingTeleport == target && world.Actors[player.PawnGuid].Position == start
                    && database.LoadPlayer(account.UserId)!.Revision == revision && player.LastMove == null);
                command.CommandText = "DROP TRIGGER reject_teleport";
                command.ExecuteNonQuery();
                player.AcceptMove(controller, player.PawnGuid, new(1, target, 1));
                Require(player.PendingTeleport == null && world.Actors[player.PawnGuid].Position == target);
            });
            Check("commands select the role UID and reject missing or ambiguous targets", () =>
            {
                using var first = Session(assets, new(), "FirstUID");
                using var second = Session(assets, new(), "SecondUID");
                first.World.ActorObject(first.World.Player.StateGuid).Layout.Set("role_id", 10001UL);
                second.World.ActorObject(second.World.Player.StateGuid).Layout.Set("role_id", 10002UL);
                first.World.Player.AcknowledgePossession(first.Connection.Controller, first.World.Player.PawnGuid);
                try { Execute("/tp 1 2 3", [first, second]); throw new InvalidOperationException("Missing UID accepted"); }
                catch (ArgumentException) { }
                Require(Execute("/tp 1 2 3 @10001", [first, second]).Contains("queued", StringComparison.Ordinal));
                Require(first.World.Player.PendingTeleport == new UnrealVector(1, 2, 3) && second.World.Player.PendingTeleport == null);
                Require(Execute("/where @10001", [first, second]).Contains("UID 10001", StringComparison.Ordinal));
                var playerCommand = manager.Parse("/where", new PlayerCommandSender(10001, _ => { }));
                Require(manager.Execute(playerCommand, new(new(), assets, null, [first, second])).Contains("UID 10001", StringComparison.Ordinal));
                second.World.ActorObject(second.World.Player.StateGuid).Layout.Set("role_id", 10001UL);
                try { Execute("/where @10001", [first, second]); throw new InvalidOperationException("Ambiguous UID accepted"); }
                catch (ArgumentException exception) { Require(exception.Message.Contains("multiple sessions", StringComparison.Ordinal)); }
                Require(Execute("maps", []).Contains("XL_map_bigworld_test", StringComparison.Ordinal));
            });
            Check("custom catalogs retain per-map layers and reject invalid paths", () =>
            {
                var custom = Path.Combine(directory.FullName, "catalog");
                Directory.CreateDirectory(custom);
                File.WriteAllText(Path.Combine(custom, "Worlds.json"), JsonSerializer.Serialize(new { Maps = new[] {
                    new { Id = "testworld", Path = "/Game/Maps/Fixture", Spawn = new[] { 5, 6, 7 }, ActiveDataLayers = new[] { "ActiveFixtureLayer" },
                        LoadedDataLayers = new[] { "LoadedFixtureLayer" }, Teleports = new Dictionary<string, int[]> { ["FixturePoint"] = [8, 9, 10] } }
                }}));
                var catalog = WorldCatalog.Load(Path.Combine(custom, "Worlds.json"));
                var map = catalog.Resolve("testworld");
                Require(map.Spawn == new UnrealVector(5, 6, 7) && map.ActiveDataLayers.Single() == "ActiveFixtureLayer"
                    && map.LoadedDataLayers.Single() == "LoadedFixtureLayer" && map.Teleports["FixturePoint"] == new UnrealVector(8, 9, 10));
                var malformed = Path.Combine(custom, "bad.json");
                File.WriteAllText(malformed, JsonSerializer.Serialize(new { Maps = new[] {
                    new { Id = "bad", Path = "/Game/../Other", Spawn = new[] { 0, 0, 0 }, ActiveDataLayers = Array.Empty<string>(), LoadedDataLayers = Array.Empty<string>(), Teleports = new { } }
                }}));
                try { WorldCatalog.Load(malformed); throw new InvalidOperationException(); } catch (InvalidDataException) { }
            });
            Check("maps lists configured points that can be used by tp", () =>
            {
                var fixture = Path.Combine(directory.FullName, "command-assets");
                foreach (var file in Directory.EnumerateFiles(TestAssets.Directory, "*", SearchOption.AllDirectories))
                {
                    var destination = Path.Combine(fixture, Path.GetRelativePath(TestAssets.Directory, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file, destination);
                }
                const string point = "@Market \\ \"North\"";
                File.WriteAllText(Path.Combine(fixture, "Maps", "Worlds.json"), JsonSerializer.Serialize(new
                {
                    Maps = new[]
                    {
                        new { Id = "fixture", Path = "/Game/Maps/Fixture", Spawn = new[] { 0, 0, 0 },
                            ActiveDataLayers = Array.Empty<string>(), LoadedDataLayers = Array.Empty<string>(),
                            Teleports = new Dictionary<string, double[]>
                            {
                                ["Zebra"] = [1, 2, 3], [point] = [-8.25, 9.5, 10], ["Line\nBreak"] = [4, 5, 6]
                            } },
                        new { Id = "empty", Path = "/Game/Maps/Empty", Spawn = new[] { 0, 0, 0 },
                            ActiveDataLayers = Array.Empty<string>(), LoadedDataLayers = Array.Empty<string>(),
                            Teleports = new Dictionary<string, double[]>() }
                    }
                }));
                var fixtureAssets = GameAssets.Load(fixture);
                using var player = Session(fixtureAssets, new() { Map = "fixture" }, "MapCommandFixture");
                using var otherPlayer = Session(fixtureAssets, new() { Map = "empty" }, "MapCommandEmpty");
                player.World.ActorObject(player.World.Player.StateGuid).Layout.Set("role_id", 10001UL);
                otherPlayer.World.ActorObject(otherPlayer.World.Player.StateGuid).Layout.Set("role_id", 10002UL);
                player.World.Player.AcknowledgePossession(player.Connection.Controller, player.World.Player.PawnGuid);
                otherPlayer.World.Player.AcknowledgePossession(otherPlayer.Connection.Controller, otherPlayer.World.Player.PawnGuid);
                var context = new CommandContext(new(), fixtureAssets, null, [player, otherPlayer]);
                var culture = CultureInfo.CurrentCulture;
                string[] lines;
                try
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                    lines = manager.Execute(manager.Parse("/maps", sender), context).Split(Environment.NewLine);
                }
                finally { CultureInfo.CurrentCulture = culture; }

                const string suffix = " -> -8.25 9.5 10";
                Require(lines.Length == 5 && lines[0].StartsWith("fixture: /Game/Maps/Fixture;", StringComparison.Ordinal)
                    && lines[1].EndsWith(suffix, StringComparison.Ordinal)
                    && lines[2] == "  \"Line\\nBreak\" (use coordinates) -> 4 5 6"
                    && lines[3] == "  \"Zebra\" -> 1 2 3"
                    && lines[4].StartsWith("empty: /Game/Maps/Empty;", StringComparison.Ordinal));
                var argument = lines[1].TrimStart()[..^suffix.Length];
                var parsed = manager.Parse($"/tp {argument} @10001", sender);
                Require(parsed.Arguments.Single() == point);
                manager.Execute(parsed, context);
                Require(player.World.Player.PendingTeleport == new UnrealVector(-8.25, 9.5, 10));
                manager.Execute(manager.Parse($"/tp {argument} @10002", sender), context);
                Require(otherPlayer.World.Player.PendingTeleport == null);
            });
            Check("idle UDP command dispatch is marshalled to its owner and stopped queues reject commands", () =>
            {
                using var reserve = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                reserve.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                var port = ((IPEndPoint)reserve.LocalEndPoint!).Port;
                reserve.Dispose();
                using var server = new MintServerUdpServer(new() { UdpAddress = $"127.0.0.1:{port}" }, assets);
                server.Start();
                var result = server.ExecuteCommandAsync(sessions => Execute("maps", sessions)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Require(result.Contains("bigworld", StringComparison.Ordinal));
                server.Dispose();
                try { server.ExecuteCommandAsync(sessions => Execute("players", sessions)).GetAwaiter().GetResult(); throw new InvalidDataException(); }
                catch (InvalidOperationException) { }
            });
            Console.WriteLine($"[RESULT] Map/teleport {passed} passed; real client not exercised");
        }
        finally { directory.Delete(true); }
    }

    private static MintServerSession Session(GameAssets assets, MintServerConfiguration config, string uid,
        MintServerDatabase? database = null, long? accountId = null)
    {
        var world = new MintServerWorld(assets, config, database, packetProjection: new PlayerPacketProjection());
        if (database != null && accountId is { } id) world.Player.LoadAccount(database, id);
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login(uid);
        session.Join();
        return session;
    }
}
