using System.Net;
using System.Text.Json;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterSwitchTests
{
    private const string Mint = "Player_019_Mint";
    private const string Adler = "player_033_adler";
    private const string MintWeapon = "Weapon_Player_Mint_2";
    private const string AdlerWeapon = "Weapon_Player_Adler";

    public static void Run(string? assetsPath = null)
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-switch-wire-");
        try
        {
            WriteFixture(directory.FullName);
            var assets = GameAssets.Load(directory.FullName);
            Require(assets.Characters[Adler].WeaponKey == AdlerWeapon
                && assets.Characters[Adler].WeaponAssociationCaptured,
                "Empty Adler default list resolves the captured CurrentWeapon class through both owner links");
            Require(!assets.Characters["player_090_elyms"].ActorConfigurationCaptured,
                "A character table entry alone remains unavailable for spawning");
            CheckSwitch(assets, directory.FullName);
            if (assetsPath != null)
            {
                var actual = GameAssets.Load(assetsPath);
                Require(actual.Characters.Values.Count(character => character.ActorConfigurationCaptured) == 4
                    && actual.Characters[Adler].WeaponKey == AdlerWeapon && actual.Characters[Mint].WeaponKey == MintWeapon,
                    "Actual dump has four actor configurations and exact Mint/Adler weapon classes");
                CheckSwitch(actual, directory.FullName, "actual-players.sqlite3");
            }
            var weaponFile = Path.Combine(directory.FullName, "data", "adler-weapon.jsonl");
            File.Delete(weaponFile);
            Require(!GameAssets.Load(directory.FullName).Characters[Adler].WeaponAssociationCaptured,
                "A missing runtime weapon body cannot silently produce an unarmed Adler");
            WriteFixture(directory.FullName, wrongOwner: true);
            var incomplete = GameAssets.Load(directory.FullName);
            Require(!incomplete.Characters[Adler].WeaponAssociationCaptured
                && PlayerPersistence.DefaultFormations([
                    new() { Key = Mint, Slot = 1 }, new() { Key = Adler, Slot = 2 }
                ], incomplete)[0].CharacterKeys.SequenceEqual(new string?[] { Mint, null, null, null }),
                "Mismatched weapon ownership excludes the incomplete actor from the initial team");
            Console.WriteLine("[RESULT] Character switch dump association, reuse, visibility and possession checks passed.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckSwitch(GameAssets assets, string directory, string databaseName = "players.sqlite3")
    {
        using var database = new MintServerDatabase(Path.Combine(directory, databaseName));
        var account = database.CreatePasswordAccount("switch-wire", "test-password");
        var saved = new PlayerPersistence(database, assets, account, Mint);
        saved.AddCharacter(Adler);
        saved.Update(data => data.Formations[0].CharacterKeys[1] = Adler);
        var admission = new GameAdmission();
        using var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = Mint }, database, admission, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        using var session = new MintServerSession(connection, world);
        session.Login(admission.Issue(account, IPAddress.Loopback));
        session.Join();
        var player = world.Player;
        var controller = connection.Controller;
        var mintPawn = player.PawnGuid;
        var adlerPawn = world.ActorObject(player.StateGuid).Layout.Get<NetworkGuid[]>("equipped_players")
            .Single(pawn => pawn != mintPawn);
        var actorIds = world.Actors.Keys.ToHashSet();
        var channels = connection.Channels.ToArray();
        Require(database.LoadPlayer(account)!.Characters.Single(row => row.Key == Adler).WeaponId == null
            && world.ActorObject(adlerPawn).Layout.Get<NetworkGuid>("current_weapon").Valid,
            "Existing unequipped inventory retains its save while the captured actor weapon is spawned");
        CheckActor(mintPawn, controlled: true, ready: false);
        CheckActor(adlerPawn, controlled: false, ready: false);
        player.AcknowledgePossession(controller, mintPawn);
        var location = new UnrealVector(111, -222, 333);
        var controlRotation = new UnrealRotation(0, 90, 0);
        player.AcceptMove(controller, mintPawn, new(1, location, 1) { ControlRotation = controlRotation });
        Dispatch(mintPawn, "1033");
        Require(player.PawnGuid == adlerPawn && !player.PossessionAcknowledged
            && world.Actions.AbilitySystemGuid == world.Objects[adlerPawn].Children.Single(guid =>
                world.Objects[guid].Layout.Name == "AbilitySystemComponent"),
            "Switch selects Adler's own ability/state components and waits for acknowledgement");
        CheckActor(mintPawn, controlled: false, ready: false);
        CheckActor(adlerPawn, controlled: true, ready: false);
        CheckResponse("1033", "1019", location, controlRotation);
        player.AcknowledgePossession(controller, mintPawn);
        player.AcknowledgePossession(new NetworkGuid(999), adlerPawn);
        Require(!player.PossessionAcknowledged, "Late old-pawn and wrong-controller acknowledgements cannot complete a switch");
        player.AcceptMove(controller, adlerPawn, new(1, new(1, 2, 3), 1));
        Require(player.LastMove == null, "Movement cannot advance the selected pawn before possession acknowledgement");
        Dispatch(adlerPawn, "1019");
        Require(player.PawnGuid == adlerPawn, "Another switch cannot interrupt a pending possession");
        player.AcknowledgePossession(controller, adlerPawn);
        CheckActor(adlerPawn, controlled: true, ready: true);
        var returnLocation = new UnrealVector(444, 555, 666);
        player.AcceptMove(controller, adlerPawn, new(2, returnLocation, 1));
        Dispatch(mintPawn, "1019");
        Require(player.PawnGuid == adlerPawn, "Requests from the old hidden pawn cannot switch the active character");
        Dispatch(adlerPawn, "1019");
        Require(player.PawnGuid == mintPawn && actorIds.SetEquals(world.Actors.Keys)
            && channels.SequenceEqual(connection.Channels), "Returning reuses both pawns, weapons and existing channels");
        CheckActor(mintPawn, controlled: true, ready: false);
        CheckActor(adlerPawn, controlled: false, ready: false);
        CheckResponse("1019", "1033", returnLocation);
        Require(world.Actors[mintPawn].Position == returnLocation
            && world.Actors[world.ActorObject(mintPawn).Layout.Get<NetworkGuid>("current_weapon")].Position == returnLocation,
            "Reused pawn and its weapon retain the last accepted position");
        player.AcknowledgePossession(controller, adlerPawn);
        Require(!player.PossessionAcknowledged, "Adler's late acknowledgement cannot ready Mint");
        player.AcknowledgePossession(controller, mintPawn);
        var revision = database.LoadPlayer(account)!.Revision;
        Require(player.ActivateFormation(1) == false && database.LoadPlayer(account)!.Revision == revision,
            "Activating an empty formation preserves selection and save");
        var adlerItem = player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == "1033");
        Require(player.ChangeCharacterFormation(adlerItem.Slot, adlerItem.Serial, 1, 0) && player.ActivateFormation(1),
            "Activating an Adler-only formation follows the same switch path");
        CheckResponse("1033", "1019", returnLocation);

        void CheckActor(NetworkGuid pawn, bool controlled, bool ready)
        {
            var layout = world.ActorObject(pawn).Layout;
            var weapon = layout.Get<NetworkGuid>("current_weapon");
            var weaponLayout = world.ActorObject(weapon).Layout;
            Require(layout.Get<bool>("hidden") == !controlled && weaponLayout.Get<bool>("hidden") == !controlled
                && layout.Get<bool>("is_controlled_character") == controlled
                && layout.Get<bool>("server_ready_flag") == ready
                && layout.Get<uint>("role") == 3U
                && layout.Get<uint>("remote_role") == (controlled ? 2U : 1U)
                && layout.Get<NetworkGuid>("controller") == (controlled ? controller : default)
                && weaponLayout.Get<NetworkGuid>("owner") == pawn
                && weaponLayout.Get<NetworkGuid>("owner_character") == pawn
                && weaponLayout.Get<NetworkGuid>("attach_parent") == pawn
                && world.ExportChain(weaponLayout.Get<NetworkGuid>("attach_component"))[1].Guid == pawn,
                $"Pawn {pawn.Value} visibility, readiness, control and independent weapon ownership match the selection");
        }

        void Dispatch(NetworkGuid pawn, string id)
        {
            var item = player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == id);
            var writer = new BitWriter();
            writer.Bit(true); writer.U32(item.Slot); writer.U32(item.Serial);
            writer.Bit(true); writer.Name(UnrealName.Custom(id));
            RpcDispatcher.Dispatch(session, pawn, world.Actors[pawn].Archetype,
                world.Profile.Rpc(MintServerRpc.ServerChangeCharacter), writer.Buffer.Reader());
        }

        void CheckResponse(string next, string old, UnrealVector expectedLocation, UnrealRotation? expectedRotation = null)
        {
            var response = world.ActorObject(controller).Rpcs.TakeLast(3).ToArray();
            Require(response.Select(row => row.Index).SequenceEqual(new[]
                {
                    world.Profile.Rpc(MintServerRpc.ClientRestart),
                    world.Profile.Rpc(MintServerRpc.ClientSetLocation),
                    world.Profile.Rpc(MintServerRpc.ClientChangeCharacter)
                }),
                "Controller queues restart, position correction and character change in order");
            var restart = response[0].Data.Reader();
            Require(restart.Bit() && restart.Packed() == player.PawnGuid.Value && restart.Remaining == 0,
                "ClientRestart targets only the newly selected pawn");
            var correction = response[1].Data.Reader();
            Require(correction.Bit() && correction.Vector() == expectedLocation,
                "Position correction carries all three location doubles");
            if (expectedRotation is { ShouldSerialize: true } rot)
            {
                Require(correction.Bit() && correction.Rotation() == rot && correction.Remaining == 0,
                    "Position correction preserves the active control rotation");
            }
            else
            {
                Require(!correction.Bit() && correction.Remaining == 0,
                    "Position correction omits default zero rotation");
            }
            var change = response[2].Data.Reader();
            Require(change.Bit() && change.Name().Text == next && change.Bit() && change.Name().Text == old
                && change.Remaining == 0, "Character change response carries the new and old IDs completely");
        }
    }

    // Captured-shape fixtures: CurrentWeapon/Owner/OwnerCharacter are object references;
    // Mint's default list is populated and Adler's is empty in the 2026-11-21 dump.
    private static void WriteFixture(string directory, bool wrongOwner = false)
    {
        Directory.CreateDirectory(Path.Combine(directory, "data"));
        Directory.CreateDirectory(Path.Combine(directory, "Maps"));
        File.Copy(Path.Combine(TestAssets.Directory, "Maps", "Worlds.json"), Path.Combine(directory, "Maps", "Worlds.json"), overwrite: true);
        static object Ref(string path) => new { @object = path };
        void Write(string file, params object[] rows) => File.WriteAllLines(Path.Combine(directory, "data", file),
            rows.Select(row => JsonSerializer.Serialize(row)));
        var mintObject = "/Game/Test.Map.MintActor";
        var adlerObject = "/Game/Test.Map.AdlerActor";
        Write("mint.jsonl", new { kind = "RuntimeActor", @object = mintObject,
            @class = $"/Game/Blueprints/Character/Player/{Mint}.{Mint}_C", is_default = false,
            values = new { DefaultCharacterID = "1019", GrantedAbilities = Array.Empty<object>(),
                PassiveAbilities = Array.Empty<object>(), DefaultWeaponList = new[] {
                    new { asset_path = $"/Game/Blueprints/Weapon/Player/{MintWeapon}.{MintWeapon}_C" } } } });
        Write("adler.jsonl", new { kind = "RuntimeActor", @object = adlerObject,
            @class = $"/Game/Blueprints/Character/Player/{Adler}.{Adler}_C", is_default = false,
            values = new { _super = new { DefaultCharacterID = "1033", GrantedAbilities = Array.Empty<object>(),
                PassiveAbilities = Array.Empty<object>(), DefaultWeaponList = Array.Empty<object>(),
                CurrentWeapon = Ref("/Game/Test.Map.AdlerWeapon") } } });
        Write("adler-weapon.jsonl", new { kind = "RuntimeActor", @object = "/Game/Test.Map.AdlerWeapon",
            @class = $"/Game/Blueprints/Weapon/Player/{AdlerWeapon}.{AdlerWeapon}_C", is_default = false,
            values = new { Owner = Ref(wrongOwner ? mintObject : adlerObject), OwnerCharacter = Ref(adlerObject) } });
        Write("characters.jsonl", new { kind = "DataTable", @object = "/Game/DT_Character.DT_Character" },
            new { row = "1090", values = new { ElementData = new { _type = "/Script/HTGame.CharacterItemData",
                value = new { CharacterActorClass = new { asset_path = "/Game/Blueprints/Character/Player/player_090_elyms.player_090_elyms_C" } } } } });
        Write("unlocks.jsonl", new { kind = "DataTable", @object = "/Game/FunctionUnlockDataTable.FunctionUnlockDataTable" },
            new { row = "Menu", values = new { ID = "Menu" } });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("[PASS] " + message);
    }
}
