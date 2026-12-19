using System.Net;
using System.Reflection;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;
using Microsoft.Data.Sqlite;

namespace MintServer.Tests;

internal static class MapInteractionTests
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("mintserver-map-interaction-").FullName;
        var count = 0;
        void Check(string name, Action test) { test(); count++; Console.WriteLine("[PASS] Map interaction " + name); }
        try
        {
            WriteFixture(root);
            var assets = GameAssets.Load(root);
            Check("pending based arrival keeps its observed world position after the base disappears", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(root, "based-arrival.sqlite3"));
                var id = database.CreatePasswordAccount("based-arrival", "password", 12346);
                var destination = new UnrealVector(1000, 2000, 300);
                using (var session = Session(assets, database: database, account: id))
                {
                    var world = session.World;
                    var player = world.Player;
                    var controller = session.Connection.Controller;
                    var basis = new NetworkGuid(800);
                    world.Movement.SetBase(basis, new(new(990, 1980, 270), default), true);
                    Require(world.Maps.Travel(controller, "point"));
                    player.QueuePreparedNativeTransfer();
                    player.AcceptMove(controller, player.PawnGuid,
                        new(1, new(10, 20, 30), 1) { MovementBase = basis });
                    Require(player.PendingTeleport == destination && world.Actors[player.PawnGuid].Position != destination);
                    world.Movement.RemoveBase(basis);
                    Exit(session);
                    Require(player.PendingTeleport == null && player.LastMove?.Location == destination
                        && world.Actors[player.PawnGuid].Position == destination
                        && database.LoadPlayer(id)!.Position.SequenceEqual(new double[] { 1000, 2000, 300 }));
                }
                using var reconnect = Session(assets, database: database, account: id);
                Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == destination);
            });
            Check("pending arrival keeps the latest sample across the client timestamp reset", () =>
            {
                using var session = Session(assets);
                var world = session.World;
                var player = world.Player;
                var controller = session.Connection.Controller;
                player.AcceptMove(controller, player.PawnGuid, new(239.8F, world.Actors[player.PawnGuid].Position, 1));
                Require(world.Maps.Travel(controller, "point"));
                player.QueuePreparedNativeTransfer();
                player.AcceptMove(controller, player.PawnGuid, new(239.9F, new(1000, 2000, 300), 1));
                player.AcceptMove(controller, player.PawnGuid, new(0.1F, new(1010, 2000, 300), 1));
                player.AcceptMove(controller, player.PawnGuid, new(239.95F, new(1020, 2000, 300), 1));
                Exit(session);
                Require(player.PendingTeleport == null && player.LastMove?.Timestamp == 0.1F
                    && player.LastMove?.Location == new UnrealVector(1010, 2000, 300));
            });
            Check("native map table uses destination override and never substitutes icon coordinates", () =>
            {
                var point = assets.MapRecords.Teleports["point"];
                Require(point.Position == new UnrealVector(1000, 2000, 300) && point.FromNativeTable);
                Require(assets.MapRecords.IconTeleports["icon"] == "point" && assets.MapRecords.Fog.Count == 3);
            });
            Check("current map RPC bindings retain their owners and modes", () =>
            {
                var profile = MintServerProtocolProfiles.CurrentClient;
                var iconTransferRpc = profile.Rpc(MintServerRpc.ServerMapIconTransfer);
                var activateTeleportRpc = profile.Rpc(MintServerRpc.ServerActivateTeleport);
                Require(iconTransferRpc == 697 && profile.TryServerRpc("PlayerState", iconTransferRpc, out var rpc)
                    && rpc == MintServerRpc.ServerMapIconTransfer);
                Require(activateTeleportRpc == 161 && profile.TryServerRpc("PlayerControllerBase", activateTeleportRpc, out rpc)
                    && rpc == MintServerRpc.ServerActivateTeleport);
                Require(!profile.TryServerRpc("PlayerState", activateTeleportRpc, out _));
            });
            Check("archive has native UTF16 IDs, states, FlatBuffer slots and literal LZ4 length", () =>
            {
                var bytes = MapRecordArchive.Build(12345, ["point", "中文"], ["fog"]);
                var decodedSize = BitConverter.ToInt32(bytes, bytes.Length-4);
                var cursor = 1; var literal = bytes[0] >> 4;
                if (literal == 15) { byte next; do { next = bytes[cursor++]; literal += next; } while (next == 255); }
                Require(literal == decodedSize && bytes.Length == cursor + decodedSize + 4);
                var flat = bytes.AsSpan(cursor, decodedSize).ToArray();
                Require(new FlatTable(flat).UInt64(0) == 12345);
                var table = BitConverter.ToInt32(flat);
                var vt = table - BitConverter.ToInt32(flat, table);
                var field = table + BitConverter.ToUInt16(flat, vt + 6);
                var vector = field + BitConverter.ToInt32(flat, field);
                using var stream = new MemoryStream(flat, vector+4, BitConverter.ToInt32(flat, vector));
                using var reader = new BinaryReader(stream, Encoding.UTF8);
                Require(reader.ReadInt32() == 0 && reader.ReadInt32() == 2);
                static string Text(BinaryReader r, Encoding encoding) => encoding.GetString(r.ReadBytes(r.ReadInt32())).TrimEnd('\0');
                Require(Text(reader, Encoding.UTF8) == "TeleportRecord");
                Require(reader.ReadInt32() == 1000 && reader.ReadInt32() == 2 && reader.ReadInt32() == 2 && reader.ReadByte() == 0
                    && reader.ReadByte() == 8 && reader.ReadByte() == 2);
                Require(Text(reader, Encoding.Unicode) == "point" && reader.ReadInt32() == 1);
                Require(Text(reader, Encoding.Unicode) == "中文" && reader.ReadInt32() == 1);
                Require(Text(reader, Encoding.UTF8) == "MiniMapFogRecord" && reader.ReadInt32() == 1000
                    && reader.ReadInt32() == 1 && reader.ReadInt32() == 1 && reader.ReadByte() == 0 && reader.ReadByte() == 8);
                Require(Text(reader, Encoding.Unicode) == "fog" && stream.Position == stream.Length);
                Reject(() => MapRecordArchive.Build(0, [], []));
                Reject(() => MapRecordArchive.Build(1, ["repeat", "repeat"], []));
            });
            Check("mailbox copies values, coalesces snapshots, isolates identities and releases its lease", () =>
            {
                var delivery = new GameSdkMapDelivery();
                using var first = delivery.Bind("first", IPAddress.Loopback);
                using var second = delivery.Bind("second", IPAddress.Loopback);
                var fog = new List<string> { "fog" };
                Require(!delivery.Publish("first", IPAddress.Parse("192.0.2.1"), new(1, [], fog)));
                Require(delivery.Publish("first", IPAddress.Loopback, new(1, [], fog))); fog.Clear();
                Require(first.Reader.TryRead(out var copy) && copy.Fog.Single() == "fog" && !second.Reader.TryRead(out _));
                for (var index = 0; index < 20; index++) delivery.Publish("first", IPAddress.Loopback, new((ulong)index+1, [], []));
                Require(first.Reader.TryRead(out var latest) && latest.RoleId == 20 && !first.Reader.TryRead(out _));
                first.Dispose(); Require(!delivery.Publish("first", IPAddress.Loopback, new(1, [], [])));
                using var replacement = delivery.Bind("first", IPAddress.Loopback);
            });
            Check("default fog is level scoped and activation commits before a fresh sync", () =>
            {
                using var session = Session(assets, all: false);
                var world = session.World;
                var delivery = new GameSdkMapDelivery(); world.AttachMapDelivery(delivery);
                using var subscription = delivery.Bind("fixture", IPAddress.Loopback);
                world.Maps.Initialize(); world.Maps.Tick();
                Require(subscription.Reader.TryRead(out var snapshot) && snapshot.Fog.SequenceEqual(["default"]) && snapshot.Teleports.Count == 0);
                Require(!world.Maps.Activate("point")); // Point is distant from spawn.
                world.Actors[world.Player.PawnGuid].Position = assets.MapRecords.Teleports["point"].ActivationPosition!.Value;
                Require(world.Maps.Activate("point")); world.Maps.Tick();
                Require(subscription.Reader.TryRead(out snapshot) && snapshot.Teleports.SequenceEqual(["point"])
                    && snapshot.Fog.Order().SequenceEqual(new[] { "default", "fog" }.Order()));
            });
            Check("LevelTransfer bytes decode current wrappers and require state exit plus position in either order", () =>
            {
                foreach (var movementFirst in new[] { false, true })
                {
                    using var session = Session(assets); var world = session.World;
                    var before = world.Actors[world.Player.PawnGuid].Position;
                    Require(world.Maps.Travel(session.Connection.Controller, "point"));
                    Require(world.Actions.IsInState(CharacterState.LevelTransfer) && !world.Maps.Travel(session.Connection.Controller, "point"));
                    var pawn = world.Player.QueuePreparedNativeTransfer();
                    var payload = world.Objects[world.Actions.StateManagerGuid].Rpcs.Last().Data;
                    var reader = payload.Reader();
                    var request = CharacterActionWire.StateRequest(reader, enter: true);
                    Require(request.State == CharacterState.LevelTransfer && request.Policy == StateExecutionPolicy.Client && !reader.Bit() && reader.Remaining == 0);
                    var setLocation = world.ActorObject(session.Connection.Controller).Rpcs.Last();
                    Require(setLocation.Index == world.Profile.Rpc(MintServerRpc.ClientSetLocation));
                    var locReader = setLocation.Data.Reader();
                    Require(locReader.Bit() && locReader.Vector() == new UnrealVector(1000, 2000, 300));
                    var move = new CurrentPackedMovement(1, new(1000,2000,300), 1);
                    if (movementFirst) world.Player.AcceptMove(session.Connection.Controller, pawn, move);
                    Require(world.Actors[pawn].Position == before);
                    Exit(session);
                    if (!movementFirst)
                    {
                        Require(world.Player.PendingTeleport != null && world.Actions.IsInState(CharacterState.LevelTransfer));
                        world.Player.AcceptMove(session.Connection.Controller, pawn, move);
                    }
                    Require(world.Player.PendingTeleport == null && world.Actors[pawn].Position == move.Location);
                }
            });
            Check("RPC validation rejects foreign owners, unknown destinations, modes and trailing bytes", () =>
            {
                using var session = Session(assets); var world = session.World;
                var stateTarget = world.Actors[world.Player.StateGuid].Archetype;
                var iconTransferRpc = world.Profile.Rpc(MintServerRpc.ServerMapIconTransfer);
                var call = new BitWriter(); call.Bit(true); call.String("icon"); call.Bit(true); call.Write(8, 1);
                RpcDispatcher.Dispatch(session, world.Player.StateGuid, stateTarget, iconTransferRpc, call.Buffer.Reader());
                Require(world.Player.PendingTeleport == null);
                call = new(); call.Bit(true); call.String("icon"); call.Bit(false);
                RpcDispatcher.Dispatch(session, session.Connection.Controller, stateTarget, iconTransferRpc, call.Buffer.Reader());
                Require(world.Player.PendingTeleport == null);
                var wrong = new BitWriter(); wrong.Bits(call.Buffer); wrong.Bit(true);
                RpcDispatcher.Dispatch(session, world.Player.StateGuid, stateTarget, iconTransferRpc, wrong.Buffer.Reader());
                Require(world.Player.PendingTeleport == null && !world.Maps.Travel(session.Connection.Controller, "missing"));
                RpcDispatcher.Dispatch(session, world.Player.StateGuid, stateTarget, iconTransferRpc, call.Buffer.Reader());
                Require(world.Player.PendingTeleport != null);
            });
            Check("arrival saves position and last teleport atomically, failed commits retry and timeout rolls back", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(root, "players.sqlite3"));
                var id = database.CreatePasswordAccount("map-fixture", "password", 12345);
                using (var session = Session(assets, database: database, account: id))
                {
                    var world = session.World; var player = world.Player; world.Maps.Initialize();
                    var start = world.Actors[player.PawnGuid].Position;
                    player.AcceptMove(session.Connection.Controller,player.PawnGuid,new(0.5F,start with { X=start.X+2 },1));
                    Require(world.Maps.Travel(session.Connection.Controller, "point")); player.QueuePreparedNativeTransfer(); Exit(session);
                    player.CheckpointPosition(force:true);
                    var before = database.LoadPlayer(id)!;
                    Require(before.Features["mapRecords:bigworld"].GetProperty("LastTeleport").ValueKind == JsonValueKind.Null);
                    using var injection = new SqliteConnection($"Data Source={Path.Combine(root, "players.sqlite3")};Pooling=False");
                    injection.Open(); using var command = injection.CreateCommand();
                    command.CommandText = "CREATE TRIGGER reject_native_map BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture'); END";
                    command.ExecuteNonQuery();
                    player.AcceptMove(session.Connection.Controller, player.PawnGuid, new(1,new(1000,2000,300),1));
                    Require(player.PendingTeleport != null && database.LoadPlayer(id)!.Revision == before.Revision
                        && world.Actors[player.PawnGuid].Position != new UnrealVector(1000,2000,300));
                    command.CommandText = "DROP TRIGGER reject_native_map"; command.ExecuteNonQuery();
                    player.AcceptMove(session.Connection.Controller, player.PawnGuid, new(1,new(1000,2000,300),1));
                    var saved = database.LoadPlayer(id)!;
                    Require(player.PendingTeleport == null && saved.Position.SequenceEqual(new double[] {1000,2000,300})
                        && saved.Features["mapRecords:bigworld"].GetProperty("LastTeleport").GetString() == "point");
                    Require(world.Maps.Travel(session.Connection.Controller, "point"));
                    player.TeleportService.TeleportStarted = Stopwatch.GetTimestamp()-31*Stopwatch.Frequency;
                    Require(player.ExpireTeleport() && !world.Actions.IsInState(CharacterState.LevelTransfer));
                    Require(database.LoadPlayer(id)!.Revision == saved.Revision);
                }
                using var reopened = Session(assets,database:database,account:id);
                reopened.World.Maps.Initialize();
                Require(reopened.World.Actors[reopened.World.Player.PawnGuid].Position == new UnrealVector(1000,2000,300));
            });
            Check("actual Resources load 127 native teleport points and activate bigworld fog unlock", () =>
            {
                var actualRoot = new DirectoryInfo(AppContext.BaseDirectory);
                while (actualRoot != null && !File.Exists(Path.Combine(actualRoot.FullName, "Resources/resource_manifest.jsonl"))) actualRoot = actualRoot.Parent;
                var actualResDir = Path.Combine(actualRoot!.FullName, "Resources");
                var actualAssets = GameAssets.Load(actualResDir);
                var invPath = Path.Combine(actualResDir, "InventoryCatalog.json");
                string? invSha = null;
                if (File.Exists(invPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(invPath));
                    if (doc.RootElement.TryGetProperty("ModuleSha256", out var prop)) invSha = prop.GetString();
                }
                var actualProfile = string.Equals(invSha, MintServerProtocolProfiles.Client165.ClientSha256, StringComparison.OrdinalIgnoreCase)
                    ? MintServerProtocolProfiles.Client165.ClientVersion
                    : MintServerConfiguration.DefaultProtocolProfile;
                Require(actualAssets.MapRecords.Teleports.Count == 127);
                Require(actualAssets.MapRecords.Teleports.Values.Count(point => point.Level == "XL_map_bigworld_test") == 61);
                Require(actualAssets.MapRecords.IconTeleports.Count >= 95);
                Require(actualAssets.MapRecords.IconTeleports.Values.All(id => actualAssets.MapRecords.Teleports.ContainsKey(id)));
                var tower = actualAssets.MapRecords.Teleports["WertheimerTower_001"];
                Require(tower.FromNativeTable && tower.CanTeleport && tower.Fog == "WertheimerTower_001");
                Require(tower.ActivationPosition is { } && tower.ActivationPosition != tower.Position);
                var activation = tower.ActivationPosition!.Value;

                using var session = Session(actualAssets, all: false, protocolProfile: actualProfile);
                var world = session.World;
                var delivery = new GameSdkMapDelivery(); world.AttachMapDelivery(delivery);
                using var subscription = delivery.Bind("fixture", IPAddress.Loopback);
                world.Maps.Initialize(); world.Maps.Tick();
                Require(subscription.Reader.TryRead(out var initial) && initial.Teleports.Count == 0);
                world.Actors[world.Player.PawnGuid].Position = activation;
                Require(world.Maps.Activate("WertheimerTower_001")); world.Maps.Tick();
                Require(subscription.Reader.TryRead(out var unlocked) && unlocked.Teleports.SequenceEqual(["WertheimerTower_001"])
                    && unlocked.Fog.Contains("WertheimerTower_001"));

                // Verify numeric-suffix FName teleport ID (Place_13 -> Text="Place", Number=14)
                // and real HTGame ServerMovePacked arrival confirmation.
                using var travelSession = Session(actualAssets, all: true, protocolProfile: actualProfile);
                var travelWorld = travelSession.World;
                var controller = travelSession.Connection.Controller;
                var place13 = actualAssets.MapRecords.Teleports["Place_13"];
                var travelRpc = new BitWriter();
                travelRpc.Bit(true); travelRpc.Bit(false); travelRpc.String("Place"); travelRpc.U32(14);
                RpcDispatcher.Dispatch(travelSession, controller, travelWorld.Actors[controller].Archetype,
                    travelWorld.Profile.Rpc(MintServerRpc.ServerTravelToTeleport), travelRpc.Buffer.Reader());
                Require(travelWorld.Player.PendingTeleport == place13.Position);
                travelWorld.Player.QueuePreparedNativeTransfer();
                Exit(travelSession);
                var moveBody = new BitWriter();
                moveBody.Rotation(default); moveBody.PackedVector(default, 10);
                moveBody.F32(1.0F); moveBody.PackedVector(default, 10); moveBody.PackedVector(place13.Position, 100);
                moveBody.Rotation(default); moveBody.Bit(false); moveBody.Bit(false); moveBody.Bit(false); moveBody.Bit(false);
                moveBody.Bit(false); moveBody.Bit(false); moveBody.Bit(false);
                var moveRpc = new BitWriter(); moveRpc.Bit(true); moveRpc.Packed((uint)moveBody.Position); moveRpc.Bits(moveBody.Buffer);
                RpcDispatcher.Dispatch(travelSession, travelWorld.Player.PawnGuid,
                    travelWorld.Actors[travelWorld.Player.PawnGuid].Archetype,
                    travelWorld.Profile.Rpc(MintServerRpc.ServerMovePacked), moveRpc.Buffer.Reader());
                Require(travelWorld.Player.PendingTeleport == null && travelWorld.Player.LastMove != null);
            });
            Console.WriteLine($"[RESULT] Map interaction {count} passed; synthetic packets only");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Exit(MintServerSession session)
    {
        var writer = new BitWriter(); writer.Bit(true); writer.Write(7, (byte)CharacterState.LevelTransfer); writer.U32(0);
        writer.Write(7, 0); writer.F32(1); writer.Write(2, (byte)StateExecutionPolicy.Client); default(CurrentPredictionKey).Write(writer); writer.Bit(true);
        RpcDispatcher.Dispatch(session, session.World.Player.PawnGuid, session.World.Actions.StateManagerGuid,
            session.World.Profile.Rpc(MintServerRpc.SendBreakStateRequestToServer), writer.Buffer.Reader());
    }
    private static MintServerSession Session(GameAssets assets, bool all = true, MintServerDatabase? database = null, long account = 0, string protocolProfile = MintServerConfiguration.DefaultProtocolProfile)
    {
        var world = new MintServerWorld(assets, new MintServerConfiguration { ProtocolProfile = protocolProfile, UnlockAllMapRecords = all }, packetProjection: new PlayerPacketProjection());
        if (database != null) world.Player.LoadAccount(database, account);
        var connection = new MintServerConnection(new(1,2,new(IPAddress.Loopback,12345)),100,200,_ => { });
        var session = new MintServerSession(connection,world);session.Login("fixture");session.Join();
        world.Player.AcknowledgePossession(connection.Controller,world.Player.PawnGuid);return session;
    }
    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Map interaction assertion failed."); }
    private static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid map input accepted.");
    }
    private static void WriteFixture(string root)
    {
        Directory.CreateDirectory(Path.Combine(root,"data"));Directory.CreateDirectory(Path.Combine(root,"Maps"));
        File.Copy(Path.Combine(TestAssets.Directory,"Maps/Worlds.json"),Path.Combine(root,"Maps/Worlds.json"));
        void Dump(string file, params object[] rows) => File.WriteAllLines(Path.Combine(root,"data",file),rows.Select(row => JsonSerializer.Serialize(row)));
        Dump("player.jsonl",new { kind="ClassDefaults", @object="/Game/Blueprints/Character/Player/Player_019_Mint.Default__Player_019_Mint_C",
            @class="/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C",is_default=true,values=new
            {DefaultCharacterID="1019",GrantedAbilities=Array.Empty<object>(),PassiveAbilities=Array.Empty<object>(),DefaultWeaponList=Array.Empty<object>()}});
        Dump("ui.jsonl",new {kind="DataTable",@object="/Game/FunctionUnlockDataTable.FunctionUnlockDataTable"},new {row="ditu",values=new {ID="ditu"}});
        Dump("fog.jsonl",new {kind="DataTable",@object="/Game/DT_MiniMapFogBlock.DT_MiniMapFogBlock"},
            new {row="default",values=new {BelongsLevel="XL_map_bigworld_test",DefaultUnlock=true}},
            new {row="fog",values=new {BelongsLevel="XL_map_bigworld_test",DefaultUnlock=false}},
            new {row="other",values=new {BelongsLevel="otherworld",DefaultUnlock=true}});
        var transform = new {Translation=new {X=1000,Y=2000,Z=300},Rotation=new {X=0,Y=0,Z=0,W=1},Scale3D=new {X=1,Y=1,Z=1}};
        Dump("points.jsonl",new {kind="DataTable",@object="/Game/DT_TeleportPoint.DT_TeleportPoint"},
            new {row="point",values=new {BelongsLevel="XL_map_bigworld_test",UnlockFogID="fog",bCanTeleport=true,
                bOverrideTeleportTransform=true,TeleportTransformOverride=transform,Transform=new {Translation=new {X=99,Y=99,Z=99}},CameraRotation=new {Pitch=0,Yaw=90,Roll=0}}});
        Dump("icons.jsonl",new {kind="DataTable",@object="/Game/DT_MiniMapFixedIcons.DT_MiniMapFixedIcons"},new {row="icon",values=new
        { IconTransform=new {Translation=new {X=123,Y=456,Z=789}},ExtendDatas=new[] {new {_type="/Script/HTGame.MiniMapIconExtendData_Transfer",value=new {TeleportID="point"}}}}});
    }
}
