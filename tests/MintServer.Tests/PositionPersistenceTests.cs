using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class PositionPersistenceTests
{
    public static void Run()
    {
        var assets = GameAssets.Load(TestAssets.Directory);
        var directory = Directory.CreateTempSubdirectory("mintserver-position-");
        var passed = 0;
        void Check(string name, Action action)
        {
            action();
            passed++;
            Console.WriteLine($"[PASS] Position persistence {name}");
        }
        static void Require(bool value)
        {
            if (!value) throw new InvalidOperationException("Position persistence assertion failed.");
        }
        try
        {
            Check("sandbox identity reuses the same player save across reconnects", () =>
            {
                var path = Path.Combine(directory.FullName, "sandbox.sqlite3");
                var admission = new GameAdmission();
                var target = new UnrealVector(321, -654, 987);
                long accountId;
                using (var database = new MintServerDatabase(path))
                {
                    accountId = database.EnsureSandboxAccount("0:Molly");
                    Require(accountId == database.EnsureSandboxAccount("0:Molly"));
                    using var session = Session(assets, database, accountId, admission);
                    Move(session, 1, target);
                }
                using var reopened = new MintServerDatabase(path);
                Require(accountId == reopened.EnsureSandboxAccount("0:Molly"));
                using var reconnect = Session(assets, reopened, accountId, admission);
                Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == target);
            });
            Check("ordinary movement survives disconnect, database reopen and a fresh admission", () =>
            {
                var path = Path.Combine(directory.FullName, "reconnect.sqlite3");
                var admission = new GameAdmission();
                var target = new UnrealVector(1200.25, -3400.5, 5600.75);
                long accountId;
                using (var database = new MintServerDatabase(path))
                {
                    accountId = Account(database, "13800000001");
                    using (var session = Session(assets, database, accountId, admission))
                    {
                        var before = database.LoadPlayer(accountId)!.Revision;
                        Move(session, 1, new(1000, -3000, 5500));
                        Move(session, 2, target);
                        Require(session.World.Actors[session.World.Player.PawnGuid].Position == target);
                        Require(database.LoadPlayer(accountId)!.Revision == before);
                    }
                    var saved = database.LoadPlayer(accountId)!;
                    Require(Position(saved) == target && saved.PositionMap == assets.Worlds.Resolve("bigworld").Path);
                }
                using var reopened = new MintServerDatabase(path);
                using var reconnect = Session(assets, reopened, accountId, admission);
                Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == target);
                Require(reconnect.World.Actors[reconnect.Connection.Controller].Position == target);
                Require(reconnect.World.ActorObject(reconnect.Connection.Controller).Layout.Get<UnrealVector>("spawn_location") == target);
            });
            Check("unpossessed, foreign, stale and invalid moves cannot replace the saved position", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "guards.sqlite3"));
                var id = Account(database, "13800000002");
                var session = Session(assets, database, id, acknowledge: false);
                var player = session.World.Player;
                var controller = session.Connection.Controller;
                var start = database.LoadPlayer(id)!;
                player.AcceptMove(controller, player.PawnGuid, new(1, new(1, 2, 3), 1));
                Require(player.LastMove == null);
                player.AcknowledgePossession(controller, player.PawnGuid);
                player.AcceptMove(new(999), player.PawnGuid, new(1, new(1, 2, 3), 1));
                player.AcceptMove(controller, controller, new(1, new(1, 2, 3), 1));
                player.AcceptMove(controller, player.PawnGuid, new(float.NaN, new(1, 2, 3), 1));
                player.AcceptMove(controller, player.PawnGuid, new(0, new(1, 2, 3), 1));
                player.AcceptMove(controller, player.PawnGuid, new(1, new(double.NaN, 0, 0), 1));
                player.AcceptMove(controller, player.PawnGuid, new(1, new(1e9, 0, 0), 1));
                Require(player.LastMove == null && database.LoadPlayer(id)!.Revision == start.Revision);
                var target = new UnrealVector(12, 34, 56);
                Move(session, 2, target);
                Move(session, 1, new(98, 76, 54));
                Move(session, 2, new(98, 76, 54));
                session.Dispose();
                Require(Position(database.LoadPlayer(id)!) == target);
            });
            Check("a pending teleport preserves the last accepted walking position on disconnect", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "pending.sqlite3"));
                var id = Account(database, "13800000003");
                var target = new UnrealVector(100, 200, 300);
                using (var session = Session(assets, database, id))
                {
                    Move(session, 1, target);
                    Require(session.World.Player.Teleport(session.Connection.Controller, new(10000, 20000, 30000), out _));
                    Move(session, 2, new(400, 500, 600));
                    Require(session.World.Player.LastMove!.Value.Location == target);
                }
                Require(Position(database.LoadPlayer(id)!) == target);
            });
            Check("failed checkpoints retain the latest move for retry and preserve other player changes", () =>
            {
                var path = Path.Combine(directory.FullName, "retry.sqlite3");
                using var database = new MintServerDatabase(path);
                var id = Account(database, "13800000004");
                using var session = Session(assets, database, id);
                session.World.Player.Rename("Keep this name");
                var before = database.LoadPlayer(id)!;
                using var injection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                injection.Open();
                using var command = injection.CreateCommand();
                command.CommandText = "CREATE TRIGGER reject_position BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'test storage failure'); END;";
                command.ExecuteNonQuery();
                Move(session, 1, new(100, 200, 300));
                session.World.Player.CheckpointPosition(force: true);
                Require(database.LoadPlayer(id)!.Revision == before.Revision);
                var target = new UnrealVector(400, 500, 600);
                Move(session, 2, target);
                command.CommandText = "DROP TRIGGER reject_position";
                command.ExecuteNonQuery();
                session.World.Player.CheckpointPosition(force: true);
                var saved = database.LoadPlayer(id)!;
                Require(Position(saved) == target && saved.Name == "Keep this name" && saved.Revision == before.Revision + 1);
                Move(session, 3, target);
                session.World.Player.CheckpointPosition(force: true);
                session.Dispose();
                Require(database.LoadPlayer(id)!.Revision == saved.Revision);
            });
            Check("a stale world cannot overwrite a newer save and still releases its admission", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "conflict.sqlite3"));
                var id = Account(database, "13800000005");
                var admission = new GameAdmission();
                var session = Session(assets, database, id, admission);
                Move(session, 1, new(10, 20, 30));
                var newer = database.LoadPlayer(id)!;
                newer.Name = "Newer player data";
                newer.Position = [700, 800, 900];
                newer.PositionMap = session.World.Map.Path;
                database.SavePlayer(newer);
                session.Dispose();
                Require(Position(database.LoadPlayer(id)!) == new UnrealVector(700, 800, 900));
                Require(session.World.Actors.Count == 0 && session.World.Objects.Count == 0);
                using var reconnect = Session(assets, database, id, admission);
                Require(reconnect.World.Actors[reconnect.World.Player.PawnGuid].Position == new UnrealVector(700, 800, 900));
                Require(reconnect.World.Player.SavedData!.Name == "Newer player data");
            });
            Check("accounts checkpoint their own positions", () =>
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "isolation.sqlite3"));
                var firstId = Account(database, "13800000006");
                var secondId = Account(database, "13800000007");
                using (var first = Session(assets, database, firstId))
                using (var second = Session(assets, database, secondId))
                {
                    Move(first, 1, new(10, 20, 30));
                    Move(second, 1, new(40, 50, 60));
                }
                Require(Position(database.LoadPlayer(firstId)!) == new UnrealVector(10, 20, 30));
                Require(Position(database.LoadPlayer(secondId)!) == new UnrealVector(40, 50, 60));
            });
            Console.WriteLine($"[RESULT] Position persistence {passed} passed; real client not exercised");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static long Account(MintServerDatabase database, string phone) =>
        (database.RegisterPhone(phone, Encoding.UTF8.GetBytes("test-password"), true, out _)
            ?? throw new InvalidOperationException("Test account creation failed.")).UserId;

    private static UnrealVector Position(PlayerData data) => new(data.Position[0], data.Position[1], data.Position[2]);

    private static MintServerSession Session(GameAssets assets, MintServerDatabase database, long accountId,
        GameAdmission? admission = null, bool acknowledge = true)
    {
        admission ??= new();
        var world = new MintServerWorld(assets, new(), database, admission, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login(admission.Issue(accountId, IPAddress.Loopback));
        session.Join();
        if (acknowledge) world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        return session;
    }

    private static void Move(MintServerSession session, float timestamp, UnrealVector location) =>
        session.World.Player.AcceptMove(session.Connection.Controller, session.World.Player.PawnGuid, new(timestamp, location, 1));
}
