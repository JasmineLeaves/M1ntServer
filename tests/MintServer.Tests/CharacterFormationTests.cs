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
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterFormationTests
{
    public static void Run()
    {
        var assets = GameAssets.Load(TestAssets.Directory);
        const string activeCharacter = "Player_019_Mint";
        var directory = Directory.CreateTempSubdirectory("mintserver-formations-");
        try
        {
            using var database = new MintServerDatabase(Path.Combine(directory.FullName, "players.sqlite3"));
            var accountId = database.CreatePasswordAccount("formation-test", "test-password");
            var admission = new GameAdmission();
            using var world = new MintServerWorld(assets, new MintServerConfiguration
            {
                ProtocolProfile = "current",
                PlayerCharacter = activeCharacter
            }, database, admission, packetProjection: new PlayerPacketProjection());
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            using var session = new MintServerSession(connection, world);
            session.Login(admission.Issue(accountId, IPAddress.Loopback));
            session.Join();
            world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
            PlayerInitializationSender.QueueActorItems(world, connection);

            var items = world.Player.GetActorItemsSnapshot().Items;
            var formations = world.Player.GetFormationsSnapshot();
            Require(formations.Formations.Count == 6 && formations.CurrentIndex == 0,
                "New account should expose six formations and select the first.");
            Require(formations.Formations[0].Slots.Count == 4
                && formations.Formations[0].Slots.Count(item => item != null) == Math.Min(items.Count, 4),
                "The first formation should fill available owned characters and retain empty slots.");
            Require(formations.Formations.Skip(1).All(formation => formation.Slots.All(item => item == null)),
                "The other default formations should contain four empty slots.");

            var inventory = world.Objects[world.Player.GetActorItemsSnapshot().Inventory];
            var formationRpc = inventory.Rpcs.Last(rpc => rpc.Index == 5);
            DecodeFormations(formationRpc.Data, items, formations.Formations);
            Require(MintServerProtocolProfiles.CurrentClient.Rpc(MintServerRpc.ClientSetCharacterFormations) == 5
                && MintServerProtocolProfiles.CurrentClient.Rpc(MintServerRpc.ClientSetCurrCharacterFormationIndex) == 8,
                "Formation RPCs should use the client build's observed inventory indices.");

            var state = world.Player.StateGuid;
            Require(world.ActorObject(state).Layout.Name == "PlayerState",
                "Formation RPC target should resolve through its replicated actor archetype.");
            var firstCharacter = items[0];
            Dispatch(MintServerRpc.ServerSetFormationName, writer =>
            {
                writer.Bit(true); writer.U32(0);
                writer.Bit(true); writer.String("Team One");
            });
            var revisionBeforeEmpty = world.Player.SavedData!.Revision;
            Dispatch(MintServerRpc.ServerActiveCharacterFormation, writer => { writer.Bit(true); writer.U32(1); });
            Require(world.Player.GetFormationsSnapshot().CurrentIndex == 0
                && world.Player.SavedData!.Revision == revisionBeforeEmpty,
                "Activating an empty team must not publish or save an invalid selection.");
            Dispatch(MintServerRpc.ServerCharacterChangeFormation, writer =>
            {
                writer.Bit(true); writer.U32(firstCharacter.Slot); writer.U32(firstCharacter.Serial);
                writer.Bit(true); writer.U32(1);
                writer.Bit(true); writer.U32(0);
            });
            Dispatch(MintServerRpc.ServerActiveCharacterFormation, writer => { writer.Bit(true); writer.U32(1); });
            var after = world.Player.GetFormationsSnapshot();
            Require(after.CurrentIndex == 1 && after.Formations[0].Name == "Team One"
                && after.Formations[0].Slots[0]?.CharacterId == firstCharacter.CharacterId
                && after.Formations[1].Slots[0]?.CharacterId == firstCharacter.CharacterId,
                $"Formation edit mismatch: current={after.CurrentIndex}, name='{after.Formations[0].Name}', " +
                $"first={after.Formations[0].Slots[0]?.CharacterId}, second={after.Formations[1].Slots[0]?.CharacterId}.");
            Require(inventory.Rpcs.Count(rpc => rpc.Index == 5) >= 4
                && inventory.Rpcs.Any(rpc => rpc.Index == 8),
                "Accepted formation changes should queue the updated formation array and selection.");
            Dispatch(MintServerRpc.ServerSetCampPlanName, writer =>
            {
                writer.Bit(true); writer.U32(1);
                writer.Bit(true); writer.String("bigword_L_2");
                writer.Bit(true); writer.String("Plan B");
            });
            var campNames = world.ActorObject(state).Layout.Get<CampPlanNameValue[]>("camp_plan_names");
            Require(campNames.SequenceEqual([new CampPlanNameValue(UnrealName.Custom("bigword_L_2"), 1, "Plan B")]),
                "The accepted camp preset label should update the captured nested replicated array.");
            Require(database.LoadPlayer(accountId)!.Features[CampPlanNameService.FeatureKey]
                    .Deserialize<List<CampPlanNameRecord>>()?.Single()
                    == new CampPlanNameRecord("bigword_L_2", 1, "Plan B"),
                "Camp preset labels should commit to the player save before replication.");
            var campWriter = new BitWriter();
            ReplicationPackets.WriteProperty(campWriter, world.ActorObject(state).Layout["camp_plan_names"]);
            var campReader = campWriter.Buffer.Reader();
            Require(campReader.Read(16) == 1 && campReader.Packed() == 1
                && campReader.Packed() == 1 && campReader.Name().Text == "bigword_L_2"
                && campReader.Packed() == 2 && unchecked((int)campReader.U32()) == 1
                && campReader.Packed() == 3 && campReader.String() == "Plan B"
                && campReader.Packed() == 0 && campReader.Packed() == 0 && campReader.Remaining == 0,
                "CampPlanNames should serialize using the exact nested RoomId/PlanIndex/PlanName handles.");
            var campRevision = database.LoadPlayer(accountId)!.Revision;
            Dispatch(MintServerRpc.ServerSetCampPlanName, writer =>
            {
                writer.Bit(true); writer.U32(3);
                writer.Bit(true); writer.String("unknown_room");
                writer.Bit(true); writer.String("Invalid");
            });
            Require(database.LoadPlayer(accountId)!.Revision == campRevision
                && world.ActorObject(state).Layout.Get<CampPlanNameValue[]>("camp_plan_names").SequenceEqual(campNames),
                "An unknown room must not commit or publish a camp preset label.");
            Dispatch(MintServerRpc.ServerSetFormationPersistent, writer =>
            {
                writer.Bit(true); writer.U32(1);
                writer.Bit(true); writer.Bit(true);
            });
            var persistentFormations = world.Player.GetFormationsSnapshot().Formations;
            var persistentSaved = database.LoadPlayer(accountId) ?? throw new InvalidOperationException("Player save missing.");
            Require(persistentFormations[1].Persistent && persistentFormations[1].PersistentOrder == 1
                && persistentSaved.Formations[1].Persistent && persistentSaved.Formations[1].PersistentOrder == 1,
                "The 1.6.5 persistence RPC must commit its ordered preset flag in the same player-save transaction.");
            var persistedRpc = inventory.Rpcs.Last(rpc => rpc.Index == 5);
            DecodeFormations(persistedRpc.Data, items, persistentFormations);
            Dispatch(MintServerRpc.ServerSetFormationPersistent, writer =>
            {
                writer.Bit(true); writer.U32(1);
                writer.Bit(true); writer.Bit(false);
            });
            var clearedFormations = world.Player.GetFormationsSnapshot().Formations;
            Require(!clearedFormations[1].Persistent && clearedFormations[1].PersistentOrder == 0
                && !(database.LoadPlayer(accountId) ?? throw new InvalidOperationException("Player save missing."))
                    .Formations[1].Persistent,
                "Disabling a persistent preset must clear the rank and persist false atomically.");
            DecodeFormations(inventory.Rpcs.Last(rpc => rpc.Index == 5).Data, items, clearedFormations);

            Dispatch(MintServerRpc.ServerCharacterEquipFormation, writer =>
            {
                writer.Bit(true); writer.U32(firstCharacter.Slot); writer.U32(firstCharacter.Serial);
                writer.Bit(true); writer.U32(0);
            });
            var repeatedAcrossTeams = world.Player.GetFormationsSnapshot();
            Require(repeatedAcrossTeams.Formations[0].Slots[0]?.CharacterId == firstCharacter.CharacterId
                && repeatedAcrossTeams.Formations[1].Slots[0]?.CharacterId == firstCharacter.CharacterId,
                "An owned character may be used by more than one formation.");

            var persisted = database.LoadPlayer(accountId) ?? throw new InvalidOperationException("Player save missing.");
            Require(persisted.Formations[0].Name == "Team One" && persisted.CurrentFormationIndex == 1
                && persisted.Formations[1].CharacterKeys[0] == activeCharacter,
                "Formation edits must be committed to the player save.");

            var beforeInvalid = world.Player.GetFormationsSnapshot();
            var revision = persisted.Revision;
            Dispatch(MintServerRpc.ServerCharacterChangeFormation, writer =>
            {
                writer.Bit(true); writer.U32(uint.MaxValue); writer.U32(uint.MaxValue);
                writer.Bit(true); writer.U32(1);
                writer.Bit(true); writer.U32(0);
            });
            var afterInvalid = world.Player.GetFormationsSnapshot();
            Require(afterInvalid.CurrentIndex == beforeInvalid.CurrentIndex
                && afterInvalid.Formations.Select(formation => formation.Name)
                    .SequenceEqual(beforeInvalid.Formations.Select(formation => formation.Name))
                && afterInvalid.Formations.SelectMany(formation => formation.Slots)
                    .Select(item => item?.CharacterId)
                    .SequenceEqual(beforeInvalid.Formations.SelectMany(formation => formation.Slots)
                        .Select(item => item?.CharacterId))
                && database.LoadPlayer(accountId)?.Revision == revision,
                "An unowned character identity must not mutate or save the formation state.");

            persisted.Formations = [];
            var emptyRevision = database.SavePlayer(persisted);
            var migrated = new PlayerPersistence(database, assets, accountId, activeCharacter).Snapshot;
            Require(migrated.Formations.Count == 6 && migrated.Formations[0].CharacterKeys[0] == activeCharacter
                && migrated.Revision == emptyRevision + 1,
                "Existing saves without formation data should receive a one-time six-team migration.");

            CheckSparseFormation(assets, database, admission, Path.Combine(directory.FullName, "players.sqlite3"));
            CheckTpsVehicleLease(world, session);

            Console.WriteLine("[PASS] Formation persistence, camp preset replication, verified TPS lease rejection, and current-build RPC edits");

            void Dispatch(MintServerRpc rpc, Action<BitWriter> write)
            {
                var writer = new BitWriter();
                write(writer);
                RpcDispatcher.Dispatch(session, state, world.Actors[state].Archetype,
                    MintServerProtocolProfiles.CurrentClient.Rpc(rpc), writer.Buffer.Reader());
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckTpsVehicleLease(MintServerWorld world, MintServerSession session)
    {
        var pawn = world.Player.PawnGuid;
        var layout = world.ActorObject(pawn).Layout;
        Require(layout["current_interact_vehicle"].Handle == 107
            && layout["tps_vehicle_lean_requested"].Handle == 113
            && !layout.Get<bool>("tps_vehicle_lean_requested"),
            "The TPS lease must use same-build vehicle and lean-state bindings.");
        var drive = new CharacterStateRequest(CharacterState.Driving, CharacterState.Invalid, 0,
            StateExecutionPolicy.Server, default, new([], 0));
        Require(world.Actions.ChangeState(drive, enter: true, alreadyApplied: false),
            "The isolated test pawn should enter the locally-controlled driving state.");

        var request = new BitWriter();
        request.Bit(true); request.Bit(true); // bPressed is present and true.
        request.Bit(true); request.Write(16, 0x2345); // RequestID is present.
        var profile = MintServerProtocolProfiles.CurrentClient;
        var target = world.Actors[pawn].Archetype;
        RpcDispatcher.Dispatch(session, pawn, target, profile.Rpc(MintServerRpc.ServerRequestTPSVehicleLean),
            request.Buffer.Reader());
        var confirm = world.ActorObject(pawn).Rpcs.Last(rpc =>
            rpc.Index == profile.Rpc(MintServerRpc.ClientConfirmTPSVehicleLean)).Data.Reader();
        Require(confirm.Bit() && confirm.Bit() && confirm.Read(16) == 0x2345
            && confirm.Bit() && !confirm.Bit() && confirm.Remaining == 0
            && !layout.Get<bool>("tps_vehicle_lean_requested"),
            "A spoofed driving state without a server-owned live vehicle must receive a negative confirmation.");
        Require(world.Actions.ChangeState(drive, enter: false, alreadyApplied: false),
            "The isolated test should leave the locally-controlled driving state.");
        Console.WriteLine("[PASS] TPS vehicle lease fails closed without a server-owned vehicle reference");
    }

    private static void CheckSparseFormation(GameAssets assets, MintServerDatabase database, GameAdmission admission, string databasePath)
    {
        const string first = "Player_019_Mint";
        const string second = "player_033_adler";
        var id = database.CreatePasswordAccount("sparse-formation", "test-password");
        var persistence = new PlayerPersistence(database, assets, id, first);
        persistence.AddCharacter(second);
        persistence.Update(data =>
        {
            data.Formations[0].CharacterKeys = [first, null, second, null];
        });
        using var world = new MintServerWorld(assets, new MintServerConfiguration
        {
            ProtocolProfile = "current", PlayerCharacter = first
        }, database, admission, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(3, 4, new(IPAddress.Loopback, 12346)), 100, 200, _ => { });
        using var session = new MintServerSession(connection, world);
        session.Login(admission.Issue(id, IPAddress.Loopback));
        session.Join();
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        PlayerInitializationSender.QueueActorItems(world, connection);
        var inventory = world.Objects[world.Player.InventoryGuid];
        Require(inventory.Rpcs.Select(rpc => rpc.Index).SequenceEqual(
            new uint[] { 5, 6 }.Concat(world.Player.GetActorItemsSnapshot().Items.Select(_ => 4U)).Append(8U)),
            "Inventory sync must order formations, four current slots, equipped events and current-index notification.");
        var current = inventory.Rpcs.Single(rpc => rpc.Index == 6).Data.Reader();
        Require(current.Bit() && current.Read(16) == 4, "The active character list must contain exactly four slots.");
        var expectedIds = new[] { assets.Characters[first].CharacterId, "None", assets.Characters[second].CharacterId, "None" };
        foreach (var expectedId in expectedIds)
        {
            Require(current.Name().Text == expectedId, "Active character list must preserve empty slot positions.");
            var slot = current.U32();
            var serial = current.U32();
            Require(expectedId == "None" ? slot == 0 && serial == 0 : slot != 0 && serial != 0,
                "Formation item identities must be zero only for empty slots.");
        }
        Require(current.Remaining == 0, "Active character list has trailing bits.");
        var initialIndex = inventory.Rpcs.Single(rpc => rpc.Index == 8).Data;
        Require(initialIndex.Data.SequenceEqual(new byte[] { 1, 0, 0, 0, 2, 0, 0, 0, 0 }) && initialIndex.Length == 66,
            "Zero-to-zero selection notification must have precisely two parameter presence bits in the 66-bit fixture.");
        CheckActors();

        var owned = world.Player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == assets.Characters[second].CharacterId);
        var changeZeroSlot = new BitWriter();
        changeZeroSlot.Bit(true); changeZeroSlot.U32(owned.Slot); changeZeroSlot.U32(owned.Serial);
        changeZeroSlot.Bit(false); changeZeroSlot.Bit(false); // FormationIndex and MemberIndex default to zero.
        FormationRpc(MintServerRpc.ServerCharacterChangeFormation, changeZeroSlot.Buffer);
        Require(world.Player.GetFormationsSnapshot().Formations[0].Slots[0]?.CharacterId == owned.CharacterId,
            "Omitted zero indices must update the first team and first member, rather than reject the RPC.");
        CheckActors();
        var exchange = new BitWriter();
        exchange.Bit(false); exchange.Bit(false); exchange.Bit(true); exchange.U32(2);
        FormationRpc(MintServerRpc.ServerFormationExchangeCharacter, exchange.Buffer);
        Require(world.Player.GetFormationsSnapshot().Formations[0].Slots[2]?.CharacterId == owned.CharacterId,
            "Slot exchange must decode omitted zero team and drag indices.");
        var defaultActivationRevision = world.Player.SavedData!.Revision;
        FormationRpc(MintServerRpc.ServerActiveCharacterFormation, new BitBuffer(new byte[] { 0 }, 1));
        Require(world.Player.GetFormationsSnapshot().CurrentIndex == 0
            && world.Player.SavedData!.Revision == defaultActivationRevision + 1,
            "An independent one-bit default-index activation must select the first team.");
        var invalidRevision = world.Player.SavedData!.Revision;
        FormationRpc(MintServerRpc.ServerCharacterChangeFormation, new BitBuffer(new byte[] { 0 }, 3));
        Require(world.Player.SavedData!.Revision == invalidRevision,
            "A default zero item identity must be rejected without treating it as a character removal.");
        var replace = new BitWriter();
        replace.Bit(true); replace.U32(1);
        replace.Bit(true); replace.Write(16, 4);
        for (var index = 0; index < 4; index++)
        {
            replace.Name(index == 2 ? UnrealName.Custom(owned.CharacterId) : new UnrealName(0, null));
            replace.U32(index == 2 ? owned.Slot : 0); replace.U32(index == 2 ? owned.Serial : 0);
        }
        RpcDispatcher.Dispatch(session, world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype,
            world.Profile.Rpc(MintServerRpc.ServerChangeFormationAll), replace.Buffer.Reader());
        Require(world.Player.GetFormationsSnapshot().Formations[1].Slots[2]?.CharacterId == owned.CharacterId
            && world.Player.GetFormationsSnapshot().Formations[1].Slots[0] == null,
            "Whole-team replacement must preserve holes rather than compact members.");
        Require(world.Player.ActivateFormation(1) && world.Player.CharacterKey == second && !world.Player.PossessionAcknowledged,
            "Activating a team without the selected character must transfer possession to its first member.");
        CheckActors();
        var saved = database.LoadPlayer(id)!;
        Require(saved.CurrentFormationIndex == 1 && saved.ActiveCharacter == second,
            "Selected team and character must be saved together.");
        var revision = saved.Revision;
        Require(!world.Player.UnequipCharacter(1, 2) && world.Player.SavedData!.Revision == revision,
            "Removing the last active member must be rejected before saving.");
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        Require(world.Player.ActivateFormation(0), "Nonempty team activation should succeed.");
        CheckActivationRollback(assets, database, admission, databasePath);
        var nonmember = new PlayerPersistence(database, assets, id, first);
        // Simulate a save produced by the previous implementation selecting an empty team.
        nonmember.Update(data => data.CurrentFormationIndex = 5);
        var recovered = new PlayerPersistence(database, assets, id, first).Snapshot;
        Require(recovered.Formations[recovered.CurrentFormationIndex].CharacterKeys.Contains(recovered.ActiveCharacter),
            "Old empty-team selections must recover to a team containing the selected character.");
        Console.WriteLine("[PASS] Sparse formation slots, native inventory event order, reserve actors, team possession and empty-team recovery");

        void FormationRpc(MintServerRpc rpc, BitBuffer data) => RpcDispatcher.Dispatch(session,
            world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype, world.Profile.Rpc(rpc), data.Reader());

        void CheckActors()
        {
            var snapshot = world.Player.GetFormationsSnapshot();
            var members = snapshot.Formations[snapshot.CurrentIndex].Slots.OfType<FormationCharacterSnapshot>().ToArray();
            var pawns = world.ActorObject(world.Player.StateGuid).Layout.Get<NetworkGuid[]>("equipped_players");
            Require(pawns.Length == members.Length, "EquippedPlayers must contain precisely the active team.");
            for (var index = 0; index < pawns.Length; index++)
            {
                var pawn = world.ActorObject(pawns[index]).Layout;
                Require(pawn.Get<uint>("item_net_id_solt") == members[index].Slot
                    && pawn.Get<uint>("item_net_id_serial") == members[index].Serial,
                    "Actor order and item NetIDs must match the nonempty formation slots.");
                Require(pawn.Get<bool>("is_controlled_character") == (pawns[index] == world.Player.PawnGuid)
                    && pawn.Get<bool>("hidden") == (pawns[index] != world.Player.PawnGuid),
                    "Only the possessed pawn may be controlled and visible.");
                Require(connection.Channels.Values.Any(channel => channel.Actor == pawns[index]),
                    "Every initial formation member must have its own actor channel.");
            }
        }
    }

    private static void CheckActivationRollback(GameAssets assets, MintServerDatabase database, GameAdmission admission, string databasePath)
    {
        const string first = "Player_019_Mint";
        const string second = "player_033_adler";
        var id = database.CreatePasswordAccount("formation-rollback", "test-password");
        var persistence = new PlayerPersistence(database, assets, id, first);
        persistence.AddCharacter(second);
        persistence.Update(data =>
        {
            data.Formations[0].CharacterKeys = [first, null, null, null];
            data.Formations[2].CharacterKeys = [null, null, null, second];
        });
        using var world = new MintServerWorld(assets, new MintServerConfiguration
        {
            ProtocolProfile = "current", PlayerCharacter = first
        }, database, admission, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(5, 6, new(IPAddress.Loopback, 12347)), 100, 200, _ => { });
        using var session = new MintServerSession(connection, world);
        session.Login(admission.Issue(id, IPAddress.Loopback)); session.Join();
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        PlayerInitializationSender.QueueActorItems(world, connection);
        var owned = world.Player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == assets.Characters[second].CharacterId);
        Require(!world.Player.ChangeCharacter(connection, owned.Slot, owned.Serial, owned.CharacterId, out _),
            "Character switching must reject an owned character outside the current formation.");
        var otherTeamEvent = world.Objects[world.Player.InventoryGuid].Rpcs.Where(rpc => rpc.Index == 4).Last().Data.Reader();
        Require(otherTeamEvent.Bit() && otherTeamEvent.Name().Text == assets.Characters[second].CharacterId
            && otherTeamEvent.Bit() && otherTeamEvent.U32() == 2 && otherTeamEvent.Remaining == 0,
            "A character outside the active team must report its saved formation membership.");
        var actorIds = world.Actors.Keys.ToHashSet();
        var objectIds = world.Objects.Keys.ToHashSet();
        var channelIds = connection.Channels.Keys.ToArray();
        var beforeSave = System.Text.Json.JsonSerializer.Serialize(world.Player.SavedData);
        var beforeRpcs = world.Objects.Values.Sum(item => item.Rpcs.Count);
        using (var injection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
        {
            injection.Open();
            using var command = injection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_formation BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'test formation failure'); END;";
            command.ExecuteNonQuery();
            var activate = new BitWriter(); activate.Bit(true); activate.U32(2);
            RpcDispatcher.Dispatch(session, world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype,
                world.Profile.Rpc(MintServerRpc.ServerActiveCharacterFormation), activate.Buffer.Reader());
            Require(actorIds.SetEquals(world.Actors.Keys) && objectIds.SetEquals(world.Objects.Keys)
                && channelIds.SequenceEqual(connection.Channels.Keys)
                && beforeSave == System.Text.Json.JsonSerializer.Serialize(world.Player.SavedData)
                && beforeSave == System.Text.Json.JsonSerializer.Serialize(database.LoadPlayer(id))
                && beforeRpcs == world.Objects.Values.Sum(item => item.Rpcs.Count)
                && world.Player.PossessionAcknowledged,
                "A failed team activation must not create actors, publish RPCs, change possession or save a partial selection.");
            command.CommandText = "DROP TRIGGER reject_formation;"; command.ExecuteNonQuery();
        }
        Require(world.Player.ActivateFormation(2) && world.Player.CharacterKey == second,
            "After the database recovers, activation should create the previously unspawned member.");
        session.Tick();
        Require(world.ActorObject(world.Player.StateGuid).Layout.Get<NetworkGuid[]>("equipped_players").SequenceEqual(new[] { world.Player.PawnGuid }),
            "Activated team must expose only its own pawn after opening its channel.");
        Console.WriteLine("[PASS] Formation activation rolls back before creating a pawn and retries after the database recovers");
    }

    private static void DecodeFormations(BitBuffer payload, IReadOnlyList<ActorInventoryItem> items,
        IReadOnlyList<CharacterFormationSnapshot> expectedFormations)
    {
        var reader = payload.Reader();
        Require(reader.Bit() && reader.Read(16) == 6, "Formation RPC should carry all six saved entries.");
        for (var formationIndex = 0; formationIndex < 6; formationIndex++)
        {
            Require(reader.String() == expectedFormations[formationIndex].Name
                && reader.String() == expectedFormations[formationIndex].UgcId,
                "Formation text should match the saved snapshot.");
            var persistent = reader.Bit();
            var persistentOrder = unchecked((long)reader.Read(64));
            Require(persistent == expectedFormations[formationIndex].Persistent
                && persistentOrder == expectedFormations[formationIndex].PersistentOrder,
                "1.6.5 formation persistence fields should match committed state.");
            Require(reader.Read(16) == 4, "Every formation should carry its four fixed member slots.");
            for (var memberIndex = 0; memberIndex < 4; memberIndex++)
            {
                var characterId = reader.Name().Text;
                var slot = reader.U32();
                var serial = reader.U32();
                var expected = expectedFormations[formationIndex].Slots[memberIndex];
                if (expected != null)
                {
                    Require(characterId == expected.CharacterId && slot == expected.Slot && serial == expected.Serial,
                        "Formation member identity must match the owned inventory item.");
                }
                else
                {
                    Require(characterId == "None" && slot == 0 && serial == 0,
                        "Empty formation slots should use the client's native empty item identity.");
                }
            }
        }
        Require(reader.Remaining == 0, "Formation RPC should not have trailing data.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
