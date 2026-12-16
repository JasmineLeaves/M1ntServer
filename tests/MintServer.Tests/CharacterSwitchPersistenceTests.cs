using System.Net;
using Microsoft.Data.Sqlite;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterSwitchPersistenceTests
{
    private const string StartingCharacter = "Player_019_Mint";
    private const string OtherCharacter = "player_033_adler";

    public static void Run()
    {
        var assets = GameAssets.Load(TestAssets.Directory);
        var directory = Directory.CreateTempSubdirectory("mintserver-character-switch-");
        try
        {
            CheckRollback(assets, Path.Combine(directory.FullName, "first-switch.sqlite3"), targetAlreadySpawned: false);
            Console.WriteLine("[PASS] Character switch to a reserve pawn rolls back and saves pending movement on retry");
            CheckRollback(assets, Path.Combine(directory.FullName, "reused-target.sqlite3"), targetAlreadySpawned: true);
            Console.WriteLine("[PASS] Character switch rolls back when reusing an actor and saves pending movement on retry");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckRollback(GameAssets assets, string path, bool targetAlreadySpawned)
    {
        using var database = new MintServerDatabase(path);
        var id = database.CreatePasswordAccount("switch", "test-password", 19001);
        var persistence = new PlayerPersistence(database, assets, id, StartingCharacter);
        persistence.AddCharacter(OtherCharacter);
        persistence.Update(data => data.Formations[0].CharacterKeys[1] = OtherCharacter);
        if (assets.WeaponFor(OtherCharacter) is { } weapon)
        {
            var template = assets.Weapons.Single(pair => pair.Value == weapon).Key;
            persistence.EquipWeapon(OtherCharacter, persistence.AddWeapon(template));
        }

        var admission = new GameAdmission();
        using var session = OpenSession(assets, database, admission, id);
        var world = session.World;
        var player = world.Player;
        var controller = session.Connection.Controller;
        var startingPawn = player.PawnGuid;
        var targetKey = OtherCharacter;
        if (targetAlreadySpawned)
        {
            DispatchSwitch(session, assets.Characters[OtherCharacter].CharacterId);
            Require(player.CharacterKey == OtherCharacter && player.PawnGuid != startingPawn,
                "The warm-up switch must create the second pawn.");
            player.AcknowledgePossession(controller, player.PawnGuid);
            targetKey = StartingCharacter;
        }

        var currentPawn = player.PawnGuid;
        var controllerObject = world.ActorObject(controller);
        var playerState = world.ActorObject(player.StateGuid).Layout;
        var sessionPawnLayout = world.ActorObject(currentPawn).Layout;
        var priorActorIds = world.Actors.Keys.ToHashSet();
        var priorObjectIds = world.Objects.Keys.ToHashSet();
        var priorChannels = session.Connection.Channels.ToArray();
        var priorRpcs = controllerObject.Rpcs.ToArray();
        var priorRoster = playerState.Get<NetworkGuid[]>("equipped_players").ToArray();
        var priorSlot = playerState.Get<uint>("curr_character_net_id_solt");
        var priorSerial = playerState.Get<uint>("curr_character_net_id_serial");
        var before = database.LoadPlayer(id) ?? throw new InvalidOperationException("Player save was not created.");
        var location = new UnrealVector(111, -222, 333);
        var move = new CurrentPackedMovement(1, location, 1);
        player.AcceptMove(controller, currentPawn, move);
        Require(player.LastMove == move, "The test needs an accepted, uncommitted movement sample.");

        using (var injection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            injection.Open();
            using var command = injection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_switch BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'test character switch failure'); END;";
            command.ExecuteNonQuery();
            DispatchSwitch(session, assets.Characters[targetKey].CharacterId);

            var rejected = database.LoadPlayer(id) ?? throw new InvalidOperationException("Player save disappeared.");
            Require(rejected.Revision == before.Revision && rejected.ActiveCharacter == before.ActiveCharacter &&
                rejected.Position.SequenceEqual(before.Position) && rejected.PositionMap == before.PositionMap,
                "The failed switch must preserve the saved selection, position, and revision.");
            Require(player.SavedData?.Revision == before.Revision && player.CharacterKey == before.ActiveCharacter &&
                player.PawnGuid == currentPawn && player.PossessionAcknowledged &&
                sessionPawnLayout.Get<NetworkGuid>("controller") == controller && sessionPawnLayout.Get<bool>("server_ready_flag") &&
                controllerObject.Layout.Get<NetworkGuid>("pawn") == currentPawn,
                "The failed switch must preserve the in-memory save, controller and pawn ownership.");
            Require(player.LastMove == move && world.Actors[currentPawn].Position == location,
                "The failed switch must retain the current pawn position and pending movement sample.");
            Require(priorActorIds.SetEquals(world.Actors.Keys) && priorObjectIds.SetEquals(world.Objects.Keys) &&
                priorChannels.SequenceEqual(session.Connection.Channels) && priorRpcs.SequenceEqual(controllerObject.Rpcs) &&
                priorRoster.SequenceEqual(playerState.Get<NetworkGuid[]>("equipped_players")) &&
                priorSlot == playerState.Get<uint>("curr_character_net_id_solt") &&
                priorSerial == playerState.Get<uint>("curr_character_net_id_serial"),
                "The failed switch must leave actors, objects, channels, RPCs, and formation untouched.");

            command.CommandText = "DROP TRIGGER reject_switch";
            command.ExecuteNonQuery();
        }

        DispatchSwitch(session, assets.Characters[targetKey].CharacterId);
        var saved = database.LoadPlayer(id) ?? throw new InvalidOperationException("Player save disappeared on retry.");
        Require(saved.ActiveCharacter == targetKey && saved.Revision == before.Revision + 1 &&
            saved.Position.SequenceEqual(new[] { location.X, location.Y, location.Z }) && saved.PositionMap == world.Map.Path,
            "Retry must save the new selection and last accepted position in one revision.");
        Require(player.CharacterKey == targetKey && player.PawnGuid != currentPawn && !player.PossessionAcknowledged &&
            player.LastMove == null && world.Actors[player.PawnGuid].Position == location &&
            !sessionPawnLayout.Get<NetworkGuid>("controller").Valid &&
            controllerObject.Layout.Get<NetworkGuid>("pawn") == player.PawnGuid && controllerObject.Rpcs.Count == priorRpcs.Length + 3,
            "Retry must transfer possession, clear the old move, and queue the switch response, restart and position.");
        if (targetAlreadySpawned)
        {
            Require(player.PawnGuid == startingPawn && priorActorIds.SetEquals(world.Actors.Keys) &&
                priorChannels.SequenceEqual(session.Connection.Channels), "Retry must reuse the original pawn and its channel.");
        }

        session.Dispose();
        using var reconnected = OpenSession(assets, database, admission, id);
        Require(reconnected.World.Player.CharacterKey == targetKey &&
            reconnected.World.Actors[reconnected.World.Player.PawnGuid].Position == location,
            "A fresh world must restore the selected character at the accepted position.");
    }

    private static MintServerSession OpenSession(GameAssets assets, MintServerDatabase database, GameAdmission admission, long id)
    {
        var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = StartingCharacter }, database, admission, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login(admission.Issue(id, IPAddress.Loopback));
        session.Join();
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        // 1.5.14 join stages ready on PlayerState then Character; simulate the
        // completed staging so the pawn is in the same state as a live session.
        world.Player.BroadcastReadyFlag(9);
        world.Player.BroadcastReadyFlag(10);
        return session;
    }

    private static void DispatchSwitch(MintServerSession session, string id)
    {
        var world = session.World;
        var pawn = world.Player.PawnGuid;
        var item = world.Player.GetActorItemsSnapshot().Items.Single(candidate => candidate.CharacterId == id);
        var writer = new BitWriter();
        writer.Bit(true);
        writer.U32(item.Slot);
        writer.U32(item.Serial);
        writer.Bit(true);
        writer.Name(UnrealName.Custom(item.CharacterId));
        RpcDispatcher.Dispatch(session, pawn, world.Actors[pawn].Archetype,
            world.Profile.Rpc(MintServerRpc.ServerChangeCharacter), writer.Buffer.Reader());
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
