using MintServer.GameData.Models;
using System.Diagnostics;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.Util;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed partial class MintServerPlayerService(MintServerWorld world) : IPlayerModule
{
    private PlayerRosterState? _rosterState;
    private PlayerRosterState RosterState => _rosterState ??= new();
    private PlayerFormationService? _formationService;
    private PlayerFormationService Formations => _formationService ??= new(this);
    internal PlayerFormationService FormationsModule => Formations;
    private CampPlanNameService? _campPlanNameService;
    private CampPlanNameService CampPlanNames => _campPlanNameService ??= new(this);
    private PlayerMovementService? _movementService;
    private PlayerTeleportService? _teleportService;
    internal PlayerMovementService MovementService => _movementService ??= new(this);
    internal PlayerTeleportService TeleportService => _teleportService ??= new(this);

    private (List<PlayerFormationData> Formations, int CurrentIndex) CopyFormations() => Formations.CopyFormations();
    internal MintServerWorld World => world;
    internal CurrentPackedMovement? _lastMove { get => MovementService.LastMove; set => MovementService.LastMove = value; }
    internal long _lastPositionSaveAttempt { get => MovementService.LastPositionSaveAttempt; set => MovementService.LastPositionSaveAttempt = value; }
    internal long? _lastMoveReceivedAt { get => MovementService.LastMoveReceivedAt; set => MovementService.LastMoveReceivedAt = value; }
    internal long? _lastMoveAckSent { get => MovementService.LastMoveAckSent; set => MovementService.LastMoveAckSent = value; }
    internal bool _moveAckPending { get => MovementService.MoveAckPending; set => MovementService.MoveAckPending = value; }
    internal UnrealVector? _teleportDestination { get => TeleportService.Destination; set => TeleportService.Destination = value; }
    internal SceneDefinition? _teleportScene { get => TeleportService.Scene; set => TeleportService.Scene = value; }
    internal (uint Index, BitBuffer Data)? _preparedSceneTeleport { get => TeleportService.PreparedSceneTeleport; set => TeleportService.PreparedSceneTeleport = value; }
    internal NetworkGuid _sceneTeleportController { get => TeleportService.SceneTeleportController; set => TeleportService.SceneTeleportController = value; }
    internal double _teleportConfirmationRadius { get => TeleportService.ConfirmationRadius; set => TeleportService.ConfirmationRadius = value; }
    internal long _teleportStarted { get => TeleportService.TeleportStarted; set => TeleportService.TeleportStarted = value; }
    internal string? _nativeTeleportId { get => TeleportService.NativeTeleportId; set => TeleportService.NativeTeleportId = value; }
    internal UnrealRotation? _nativeTeleportRotation { get => TeleportService.NativeTeleportRotation; set => TeleportService.NativeTeleportRotation = value; }
    internal bool _nativeTransferExited { get => TeleportService.NativeTransferExited; set => TeleportService.NativeTransferExited = value; }
    internal bool _nativeLandingCorrected { get => TeleportService.NativeLandingCorrected; set => TeleportService.NativeLandingCorrected = value; }
    internal CurrentPackedMovement? _nativeArrival { get => TeleportService.NativeArrival; set => TeleportService.NativeArrival = value; }
    internal (uint Index, BitBuffer Data)? _preparedNativeTransfer { get => TeleportService.PreparedNativeTransfer; set => TeleportService.PreparedNativeTransfer = value; }
    internal (NetworkGuid Controller, (uint Index, BitBuffer Data) Packet)? _preparedNativeLocation { get => TeleportService.PreparedNativeLocation; set => TeleportService.PreparedNativeLocation = value; }

    private const float MoveTimestampPeriod = 240F;
    private const double MoveTimestampToleranceSeconds = 1;
    private const int PositionCheckpointSeconds = 5;
    private const ulong ReferenceRoleId = 1337UL;
    private const ulong CurrentClientDefaultRoleId = 1204UL;
    private const string ReferenceDefaultAvatarId = "1039";
    private const float ReferenceHealth = 1337F;
    private const float ReferenceAttributeHealth = 1000F;
    private const string NotifiedUiUnlocksKey = "uiUnlockNotifications";
    private static int _nextPlayerId = 255;
    private static readonly Logger Logger = new("MintServerPlayer");
    internal sealed record CharacterSpawnLayouts(ReplicatedLayout Pawn,
        (WeaponDefinition Definition, ReplicatedLayout Layout)? Weapon, CharacterAttributes Attributes);

    private PlayerPersistence? _persistence;
    private string? _selectedCharacter { get => RosterState.SelectedCharacter; set { if (value != null) RosterState.Select(value); } }
    private Dictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> _spawnedCharacters => RosterState.SpawnedActors;
    internal Dictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> SpawnedCharacters => RosterState.SpawnedActors;
    private Dictionary<string, (uint Level, uint Stage, string Growth, CharacterAttributes Attributes)> _characterAttributes => (Dictionary<string, (uint Level, uint Stage, string Growth, CharacterAttributes Attributes)>)RosterState.AttributeSnapshots;
    public PlayerData? SavedData => _persistence?.Snapshot;
    internal PlayerPersistence? Persistence => _persistence;
    public ActivityService? Activities { get; private set; }
    public InventoryRecipeService? InventoryRecipes { get; private set; }
    public CharacterCultivationService? Cultivation { get; private set; }
    public WorldLevelService? WorldLevels { get; private set; }
    internal PlayerData? Data => _persistence?.Current;
    private bool UnlockAllCharacters => world.Config.UnlockAllCharacters
        && !world.Profile.UsesReferenceLayouts
        && world.Assets.SourceFormat == "dumper-jsonl";
    internal IReadOnlyList<string> DefaultRoster() =>
        world.Assets.StartingRoster(world.Config.PlayerCharacter, UnlockAllCharacters);
    public string CharacterKey => RosterState.ActiveCharacter(Data, world.Config.PlayerCharacter);
    private CharacterData? Character => Data?.Characters.Single(row => row.Key == CharacterKey);
    private uint CharacterItemSlot => Character?.Slot ?? 1;
    private uint CharacterItemSerial => Character?.Serial ?? 1;
    private UnrealVector SpawnLocation
    {
        get
        {
            if (world.Config.SpawnPosition is { } position)
            {
                var spawn = new UnrealVector(position[0], position[1], position[2]);
                if (!WorldMovement.CanOccupy(world.MovementDefinition, spawn))
                    throw new InvalidDataException("Spawn override intersects configured server collision.");
                return spawn;
            }
            if (Data is { } saved && (saved.PositionMap == world.Map.Path
                || saved.PositionMap == null && world.Map.Id == "bigworld") && saved.PositionScene == world.Scene?.Id)
            {
                var spawn = new UnrealVector(saved.Position[0], saved.Position[1], saved.Position[2]);
                if (WorldMovement.CanOccupy(world.MovementDefinition, spawn)) return spawn;
            }
            return world.Scene?.Spawn ?? world.Map.Spawn;
        }
    }
    public WeaponDefinition? WeaponDefinition
    {
        get => WeaponFor(CharacterKey);
    }
    internal WeaponDefinition? WeaponFor(string key)
    {
        var data = Data;
        if (data == null) return world.Assets.WeaponFor(key);
        var id = data.Characters.Single(row => row.Key == key).WeaponId;
        // The captured default actor weapon also exists when no inventory weapon is equipped.
        // Keep this visual association separate from saved weapon item ownership.
        return id == null ? world.Assets.WeaponFor(key)
            : world.Assets.Weapons[data.Weapons.Single(row => row.InstanceId == id).TemplateId];
    }
    private long _lastPossessionAttempt = Stopwatch.GetTimestamp();
    private bool _possessionAcknowledged;
    private NetworkGuid _state;
    private NetworkGuid _pawn;
    private NetworkGuid _inventory;

    public CurrentPackedMovement? LastMove => _lastMove;
    public NetworkGuid StateGuid => _state;
    public NetworkGuid PawnGuid => _pawn;
    public NetworkGuid InventoryGuid => _inventory;
    public bool PossessionAcknowledged => _possessionAcknowledged;
    internal bool FormationReplicationPending { get; set; }
    public UnrealVector? PendingTeleport => _teleportDestination;
    internal bool AwaitingMapTransfer => _nativeTeleportId != null;

    public bool Teleport(NetworkGuid controller, UnrealVector destination, out string result) =>
        TeleportService.Teleport(controller, destination, out result);

    internal void SaveMapProgress(string key, MapProgress progress) => _persistence?.SetFeature(key,
        JsonSerializer.SerializeToElement(progress));

    private bool RequestTeleport(NetworkGuid controller, UnrealVector destination, SceneDefinition? scene, double radius, out string result, bool native = false, UnrealRotation? rotation = null) => TeleportService.RequestTeleport(controller, destination, scene, radius, out result, native, rotation);
    internal bool BeginMapTeleport(NetworkGuid controller, MapTeleportDefinition point) => TeleportService.BeginMapTeleport(controller, point);
    internal NetworkGuid QueuePreparedNativeTransfer() => TeleportService.QueuePreparedNativeTransfer();
    internal void ConfirmLevelTransferExit() => TeleportService.ConfirmLevelTransferExit();
    public bool TeleportTo(NetworkGuid controller, string id, out string result) => TeleportService.TeleportTo(controller, id, out result);
    public bool TravelToScene(NetworkGuid controller, string id, out string result) => TeleportService.TravelToScene(controller, id, out result);
    internal NetworkGuid QueuePreparedSceneTeleport() => TeleportService.QueuePreparedSceneTeleport();
    public bool ExpireTeleport() => TeleportService.ExpireTeleport();
    internal bool TryTakeMoveAcknowledgement(out float timestamp) => MovementService.TryTakeMoveAcknowledgement(out timestamp);
    public void CheckpointPosition(bool force = false) => MovementService.CheckpointPosition(force);

    public void LoadAccount(IPlayerStore database, long accountId)
    {
        var defaultAvatarId = world.Profile.UsesReferenceLayouts ? ReferenceDefaultAvatarId : PlayerData.DefaultAvatarId;
        _persistence = new(database, world.Assets, accountId, world.Config.PlayerCharacter, defaultAvatarId,
            unlockAllCharacters: UnlockAllCharacters);
        Cultivation = world.Profile.UsesReferenceLayouts ? null : new(_persistence, world.Assets);
        WorldLevels = world.Profile.UsesReferenceLayouts ? null : new(_persistence, world.Assets);
        InventoryRecipes = !world.Profile.UsesReferenceLayouts && world.Assets.Inventory.Available ? new(_persistence, world.Assets.Inventory) : null;
        Formations.ResetSession();
        if (world.Config.SpawnPosition == null && Data is { } saved && saved.PositionMap == world.Map.Path
            && saved.PositionScene is { } sceneId && world.Map.Scenes.TryGetValue(sceneId, out var scene))
            world.ActivateScene(scene);
        world.Profile.EnsureLayoutClass("HTPlayerCharacter", world.Assets.Characters[CharacterKey].ReflectedClass);
        if (WeaponDefinition is { } weapon) world.Profile.EnsureLayoutClass("WeaponBase", weapon.ReflectedClass);
        if (world.Assets.Activities.Enabled)
        {
            Activities = new(_persistence, world.Assets.Activities);
            Activities.Status();
        }
    }

    public PlayerSpawnState Spawn(string uniqueId)
    {
        var controllerGuid = world.Guids.Dynamic();
        var controller = world.Roles("PlayerControllerBase", 2, 3);
        controller.Set("spawn_location", SpawnLocation);
        controller.RequiredExports.Add(world.HudClass);
        var stateGuid = world.Guids.Dynamic();
        List<(NetworkGuid, ReplicatedLayout)> stateChildren = [];
        foreach (var name in new[] { "InventoryComponent", "TimerClock", "CDManager", "ShieldComponent", "VehicleComponent", "SystematicPlayerComponent" })
        {
            var guid = world.Guids.Dynamic(name);
            if (name == "InventoryComponent") _inventory = guid;
            stateChildren.Add((guid, world.CreateLayout(name == "InventoryComponent" ? name : "NullLayout")));
        }
        var state = world.Roles("PlayerState", 1, 3);
        state.Initialize("strength_current", 100F); state.Initialize("role_level", 1U);
        if (!world.Profile.UsesReferenceLayouts && world.Profile.ClientVersion == "1.6.5")
        {
            state.Initialize("strength_max", 100F);
            // Native 0x1483191a0 / 0x148327ed4 scales cost by 1 + clamp(coe, -0.9, 20.0).
            var consumeCoe = world.Config.InfiniteStamina ? -0.9F : 0F;
            state.Initialize("dodge_consume_coe", consumeCoe);
            state.Initialize("glide_consume_coe", consumeCoe);
            state.Initialize("swiming_consume_coe", consumeCoe);
            state.Initialize("vines_consume_coe", consumeCoe);
            state.Initialize("gait", CharacterActionService.GaitRunning);
            state.Initialize("desired_gait", CharacterActionService.GaitRunning);
        }
        state.Initialize("avatar_id", UnrealName.Custom("1"));
        if (!world.Profile.UsesReferenceLayouts && world.Profile.ClientVersion == "1.6.5")
            state.Initialize("camp_plan_names", CampPlanNames.Snapshot().ToArray());
        controller.Set("player_state", stateGuid); state.Set("owner", controllerGuid);
        world.Spawn(controllerGuid, world.ControllerClass, controller, SpawnLocation, []);
        world.Spawn(stateGuid, world.PlayerStateClass, state, default, stateChildren);
        if (!world.Profile.UsesReferenceLayouts)
        {
            world.Actors[stateGuid].PlayerStateChannelOpenFlag = true;
        }
        state.Set("player_id", unchecked((uint)Interlocked.Increment(ref _nextPlayerId)));
        state.Set("unique_id", uniqueId);
        world.Actors[controllerGuid].ControlsPlayer = true;

        var pawnGuid = SpawnCharacter(controllerGuid, stateGuid, CharacterKey, SpawnLocation, PrepareCharacterSpawn(CharacterKey));
        _state = stateGuid; _pawn = pawnGuid;
        if (!world.Profile.UsesReferenceLayouts)
        {
            var (formations, currentIndex) = CopyFormations();
            var keys = ReplicatedMembers(formations[currentIndex]);
            var prepared = keys.Where(key => !_spawnedCharacters.ContainsKey(key))
                .ToDictionary(key => key, PrepareCharacterSpawn, StringComparer.Ordinal);
            foreach (var (key, layouts) in prepared)
            {
                SpawnCharacter(controllerGuid, stateGuid, key, SpawnLocation, layouts);
            }
            RefreshFormationActors(controllerGuid, keys);
        }
        var components = _spawnedCharacters[CharacterKey];
        world.Actions.Initialize(components.AbilitySystem, components.StateManager, world.Assets.Characters[CharacterKey].Abilities);
        if (world.Profile.UsesReferenceLayouts) state.Set("equipped_players", new[] { pawnGuid });
        state.Set("curr_character_net_id_solt", CharacterItemSlot); state.Set("curr_character_net_id_serial", CharacterItemSerial);
        var saved = Data;
        var defaultRoleId = world.Profile.UsesReferenceLayouts ? ReferenceRoleId : CurrentClientDefaultRoleId;
        state.Set("role_id", saved == null ? defaultRoleId : checked((ulong)saved.AccountId)); state.Set("role_level", saved?.Level ?? 60U);
        var defaultName = world.Profile.UsesReferenceLayouts ? "EbonCore" : "Molly";
        state.Set("player_name_private", saved?.Name ?? defaultName); state.Set("str_role_name", saved?.Name ?? defaultName);
        state.Set("sign_content", saved != null ? PlayerProfileState.SignatureFor(saved)
            : world.Profile.UsesReferenceLayouts ? "discord.gg/reversedrooms" : "github.com/xibei1204/M1ntServer");
        var defaultAvatarId = world.Profile.UsesReferenceLayouts ? ReferenceDefaultAvatarId : PlayerData.DefaultAvatarId;
        state.Set("avatar_id", UnrealName.Custom(saved?.AvatarId ?? defaultAvatarId));
        controller.Set("pawn", pawnGuid);
        var weapon = world.ActorObject(pawnGuid).Layout.Get<NetworkGuid>("current_weapon");
        return new(controllerGuid, stateGuid, pawnGuid, _inventory, weapon);
    }

    // A saved team can contain a reserve from a newer profile. Keep ownership and
    // saved slots intact; only replicate actors this session can actually encode.
    internal bool HasFormationLayout(string key)
    {
        if (world.Profile.UsesReferenceLayouts) return true;
        bool HasLayout(string layout, string reflectedClass) =>
            world.Profile.TryLayoutBound(world.Profile.ResolveLayoutKey(layout, reflectedClass), out _);
        return HasLayout("HTPlayerCharacter", world.Assets.Characters[key].ReflectedClass)
            && (WeaponFor(key) is not { } weapon || HasLayout("WeaponBase", weapon.ReflectedClass));
    }

    internal string[] ReplicatedMembers(PlayerFormationData formation) =>
        formation.CharacterKeys.OfType<string>().Where(HasFormationLayout).ToArray();

    internal CharacterSpawnLayouts PrepareCharacterSpawn(string key)
    {
        var config = world.Assets.Characters[key];
        if (!config.AbilitiesCaptured)
            throw new InvalidDataException($"Character {key} has only a captured table entry; capture its actor/blueprint GrantedAbilities and PassiveAbilities before spawning it.");
        if (!config.WeaponAssociationCaptured)
            throw new InvalidDataException($"Character {key} has no complete captured weapon association.");
        var weapon = WeaponFor(key);
        // Each spawned actor owns its archetype entry in Objects. Check the names before allocating GUIDs or saving.
        if (config.Name == weapon?.Name || world.Objects.Keys.Any(guid => guid.Static &&
            (world.Guids.Get(guid).Path == config.Name || world.Guids.Get(guid).Path == weapon?.Name)))
        {
            throw new InvalidDataException($"Character {key} would reuse an archetype that already has an actor.");
        }
        var attributes = GetCharacterAttributes(key);
        return new(world.Roles("HTPlayerCharacter", 2, world.Profile.UsesReferenceLayouts ? 2U : 3U, key),
            weapon == null ? null : (weapon, world.Roles("WeaponBase", 1, 3, key)), attributes);
    }

    internal NetworkGuid SpawnCharacter(NetworkGuid controller, NetworkGuid state, string key, UnrealVector location, CharacterSpawnLayouts layouts)
    {
        var config = world.Assets.Characters[key];
        var savedCharacter = Data?.Characters.Single(row => row.Key == key);
        var slot = savedCharacter?.Slot ?? checked((uint)DefaultRoster().ToList().IndexOf(key) + 1);
        var serial = savedCharacter?.Serial ?? 1;
        var archetype = world.Static(config.ClassPath, config.Name);
        var guid = world.Guids.Dynamic();
        var attributeGuid = world.Guids.Dynamic("AttributeSet");
        var abilityGuid = world.Guids.Dynamic("AbilitySystemComponent");
        var stateManagerGuid = world.Guids.Dynamic("StateManagerComponent");
        var motionGuid = world.Guids.Dynamic("MotionWarping");
        var characterAttributesGuid = world.Guids.Dynamic("HTCharacterAttributeSet");
        var abilities = new AbilityArray();
        var abilitySystem = world.CreateLayout("AbilitySystemComponent");
        for (var i = 0; i < config.Abilities.Count; i++)
        {
            var entry = config.Abilities[i];
            var ability = world.Static(entry.OuterPath, entry.Name);
            var spec = world.CreateLayout("GameplayAbilitySpec");
            spec.Initialize("handle", (uint)(10000 + i)); spec.Initialize("ability", ability);
            var skillId = AbilityId(entry.Name);
            var level = savedCharacter != null && world.Assets.Cultivation.Characters.TryGetValue(config.CharacterId, out var cultivation)
                ? CharacterCultivationState.SkillLevel(cultivation, savedCharacter, skillId) : 1U;
            spec.Initialize("level", level); spec.Initialize("input_id", entry.InputId); spec.Initialize("source_object", guid);
            abilities.Add(spec); abilitySystem.RequiredExports.Add(ability);
        }
        abilitySystem.Initialize("owner_actor", guid); abilitySystem.Initialize("avatar_actor", guid);
        if (!world.Profile.UsesReferenceLayouts && abilitySystem.Fields.Any(field => field.Name == "spawned_attributes"))
            abilitySystem.Initialize("spawned_attributes", new[] { attributeGuid });
        var stats = layouts.Attributes;
        var initialHealth = world.Profile.UsesReferenceLayouts ? ReferenceHealth : stats.MaxHealth;
        abilitySystem.Initialize("hp_current", initialHealth); abilitySystem.Initialize("max_hp", initialHealth);
        abilitySystem.Initialize("max_hp_temp", initialHealth);
        abilitySystem.Initialize("satiety_change_time", world.Profile.UsesReferenceLayouts ? (object)4912.057F : 0D);
        abilitySystem.Initialize("atk", world.Profile.UsesReferenceLayouts ? 75F : stats.Attack);
        abilitySystem.Initialize("charge_current", world.Profile.UsesReferenceLayouts ? 100F : stats.ChargeMax);
        abilitySystem.Initialize("unbal_speed", world.Profile.UsesReferenceLayouts ? 200F : stats.UnbalanceReset);
        abilitySystem.Initialize("activatable_abilities", abilities);
        var attributes = world.CreateLayout("HTAttributeSet");
        foreach (var property in attributes.Fields)
        {
            var value = world.Profile.UsesReferenceLayouts ? property.Name switch
            {
                "hp_max_base" or "hp_max_cur" => ReferenceAttributeHealth,
                "atk_base" or "atk_cur" => 75F,
                "crit_base" or "crit_cur" => 0.05F,
                "crit_damage_base" or "crit_damage_cur" => 0.5F,
                "charge_max_base" or "charge_max_cur" => 30F,
                "def_base" or "def_cur" => 60F,
                "unbal_reduce_natur_base" or "unbal_reduce_natur_cur" or "satiety_max_base" or "satiety_max_cur" => 100F,
                "tenacity_recover_speed_base" or "tenacity_recover_speed_cur" => 10F,
                "tenacity_reset_time_base" or "tenacity_reset_time_cur" => 3F,
                _ => 1F
            } : stats.ReplicatedValue(property.Name);
            property.Set(value, changed: false);
        }
        var character = layouts.Pawn;
        character.Initialize("instigator", guid); character.Set("owner", controller);
        character.Set("controller", controller); character.Set("self_ht_player_controller", controller);
        character.Set("player_state", state); character.Set("saved_player_state", state);
        if (!world.Profile.UsesReferenceLayouts)
        {
            character.Initialize("item_net_id_solt", slot);
            character.Initialize("item_net_id_serial", serial);
            if (character.Fields.Any(field => field.Name == "weapon_hold_state"))
                character.Initialize("weapon_hold_state", 0U);
        }
        var appearance = world.Profile.UsesReferenceLayouts
            ? new CharacterFashionDye(savedCharacter?.FashionId ?? CharacterData.LegacyDefaultFashionId, savedCharacter?.DyeId ?? -1)
            : PlayerAppearanceState.ActorSelection(world.Assets.Appearance, config.CharacterId, savedCharacter);
        character.Initialize("fashion_id", UnrealName.Custom(appearance.FashionId));
        character.Initialize("dye_id", appearance.DyeId);
        if (!world.Profile.UsesReferenceLayouts && Data is { } data && character.Fields.Any(f => f.Name == "appearance_option_mask")
            && ReadMasks(data).TryGetValue(config.CharacterId, out var mask))
            character.Initialize("appearance_option_mask", mask);
        if (layouts.Weapon is { } equipped)
        {
            var mesh = world.Guids.Dynamic("CharacterMesh0"); world.Attach(mesh, guid);
            var weaponArchetype = world.Static(equipped.Definition.ClassPath, equipped.Definition.Name);
            var weaponGuid = world.Guids.Dynamic();
            var weapon = equipped.Layout;
            weapon.Initialize("relative_scale_3d", new UnrealVector(1, 1, 1));
            weapon.Set("attach_parent", guid); weapon.Set("attach_component", mesh);
            weapon.Set("owner", guid); weapon.Set("owner_character", guid); weapon.RequiredExports.Add(mesh);
            character.Set("current_weapon", weaponGuid);
            world.Spawn(weaponGuid, weaponArchetype, weapon, location, []);
        }
        world.Spawn(guid, archetype, character, location,
        [
            (attributeGuid, attributes), (abilityGuid, abilitySystem),
            (motionGuid, world.CreateLayout("NullLayout")), (characterAttributesGuid, world.CreateLayout("NullLayout")),
            (stateManagerGuid, world.CreateLayout("StateManagerComponent"))
        ]);
        if (!world.Profile.UsesReferenceLayouts
            && (world.Config.ZeroSkillCooldowns || world.Config.InfiniteUltimateCharge)
            && world.PacketProjection.IgnoreCooldownsAndCosts(world.Profile,
                world.Config.ZeroSkillCooldowns, world.Config.InfiniteUltimateCharge) is { } ignoreRpc)
        {
            world.Objects[abilityGuid].Rpcs.Add(ignoreRpc);
        }
        _spawnedCharacters.Add(key, (guid, abilityGuid, stateManagerGuid));
        return guid;
    }

    public void AcknowledgePossession(NetworkGuid controller, NetworkGuid pawn)
    {
        if (pawn != _pawn || !pawn.Valid || !world.Combat.IsAlive(pawn)
            || world.ActorObject(pawn).Layout.Get<NetworkGuid>("controller") != controller) return;
        world.ActorObject(pawn).Layout.Set("server_ready_flag", true);
        if (!_possessionAcknowledged && world.Profile == MintServerProtocolProfiles.Client165)
            Logger.Info($"{world.Profile.ClientVersion} 客户端已确认接管当前角色。");
        _possessionAcknowledged = true;
    }

    internal void MarkCombatDeath()
    {
        _possessionAcknowledged = false;
        _moveAckPending = false;
        _nativeTeleportId = null; _nativeArrival = null; _nativeTransferExited = false;
        _preparedNativeTransfer = null;
        world.ActorObject(_pawn).Layout.Set("server_ready_flag", false);
        if (_teleportDestination != null)
        {
            _teleportDestination = null;
            _teleportScene = null;
            _preparedSceneTeleport = null;
            world.ActivateScene(world.Scene);
        }
    }

    internal void RestartAfterCombat()
    {
        var controller = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
        var pawn = world.Actors[_pawn];
        pawn.Rotation = _lastMove?.ControlRotation ?? pawn.Rotation;
        _lastMove = null;
        _lastMoveReceivedAt = null;
        _lastMoveAckSent = null;
        _lastPossessionAttempt = Stopwatch.GetTimestamp();
        world.Movement.Reset();
        world.ActorObject(controller).Rpcs.Add(world.PacketProjection.PlayerObject(MintServerRpc.ClientRestart, _pawn, world.Profile));
    }

    public bool ChangeCharacter(MintServerConnection connection, uint slot, uint serial, string characterId, out string result)
    {
        result = "Character change rejected.";
        if (!_possessionAcknowledged || !_pawn.Valid || _teleportDestination != null
            || world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller") != connection.Controller)
            return false;
        var owned = GetActorItemsSnapshot().Items.SingleOrDefault(item => item.Slot == slot && item.Serial == serial);
        if (owned == null || owned.CharacterId != characterId) return false;
        var target = world.Assets.Characters.Values.SingleOrDefault(item => item.CharacterId == characterId);
        if (target == null || !target.AbilitiesCaptured)
        {
            result = $"Character {characterId} has no captured ability configuration.";
            return false;
        }
        if (!target.WeaponAssociationCaptured)
        {
            result = $"Character {characterId} has no complete captured weapon association.";
            return false;
        }
        if (target.Key == CharacterKey) return true;
        if (!world.Profile.UsesReferenceLayouts)
        {
            var (formations, currentIndex) = CopyFormations();
            if (!HasFormationLayout(target.Key) || !formations[currentIndex].CharacterKeys.Contains(target.Key, StringComparer.Ordinal)) return false;
        }
        if (world.Actions.IsInState(CharacterState.Dead) || world.Actions.IsInState(CharacterState.HitStun)
            || world.Actions.IsInState(CharacterState.Dialogue) || world.Actions.IsInState(CharacterState.Driving)) return false;
        var oldKey = CharacterKey;
        var oldPawn = _pawn;
        var position = world.Actors[oldPawn].Position;
        var controlRotation = _lastMove?.ControlRotation;
        CharacterSpawnLayouts? layouts = null;
        (uint Index, BitBuffer Data) changed;
        (uint Index, BitBuffer Data)? location = null;
        uint restartIndex;
        try
        {
            if (!_spawnedCharacters.ContainsKey(target.Key))
            {
                layouts = PrepareCharacterSpawn(target.Key);
            }
            changed = world.PacketProjection.CharacterChanged(world.Profile, characterId, world.Assets.Characters[oldKey].CharacterId);
            restartIndex = world.Profile.Rpc(MintServerRpc.ClientRestart);
            if (!world.Profile.UsesReferenceLayouts) location = world.PacketProjection.SetLocation(world.Profile, position, controlRotation);
        }
        catch (InvalidDataException exception)
        {
            result = exception.Message;
            return false;
        }
        // The move sample belongs to the current pawn and is cleared when possession transfers.
        // Commit it with the selection before adding actors or publishing either change.
        _persistence?.Update(data =>
        {
            data.ActiveCharacter = target.Key;
            if (_lastMove is { } move)
            {
                WriteSavedPosition(data, move.Location);
            }
        });
        if (layouts != null)
        {
            SpawnCharacter(connection.Controller, _state, target.Key, position, layouts);
        }
        SelectCharacterPawn(connection.Controller, target.Key, slot, serial);
        if (!connection.Channels.Values.Any(channel => channel.Actor == _pawn))
        {
            var nextChannel = connection.Channels.Keys.Max() + 1;
            connection.Open(nextChannel++, _pawn, world);
            var newWeapon = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("current_weapon");
            if (newWeapon.Valid) connection.Open(nextChannel, newWeapon, world);
        }
        var controllerRpcs = world.ActorObject(connection.Controller).Rpcs;
        controllerRpcs.Add(world.PacketProjection.PlayerObject(restartIndex, _pawn));
        if (location is { } correction) controllerRpcs.Add(correction);
        controllerRpcs.Add(changed);
        result = $"Character changed to {characterId}; awaiting possession acknowledgement.";
        return true;
    }

    internal void SelectCharacterPawn(NetworkGuid controller, string key, uint slot, uint serial)
    {
        var position = world.Actors[_pawn].Position;
        var rotation = world.Actors[_pawn].Rotation;
        var next = _spawnedCharacters[key];
        world.Actions.LeaveCharacter();
        world.ActorObject(_pawn).Layout.Set("server_ready_flag", false);
        world.ActorObject(_pawn).Layout.Set("controller", default(NetworkGuid));
        _selectedCharacter = key;
        _pawn = next.Pawn;
        world.Actors[_pawn].Position = position;
        world.Actors[_pawn].Rotation = rotation;
        var weapon = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("current_weapon");
        if (weapon.Valid) world.Actors[weapon].Position = position;
        world.ActorObject(_pawn).Layout.Set("server_ready_flag", false);
        world.ActorObject(controller).Layout.Set("pawn", _pawn);
        var state = world.ActorObject(_state).Layout;
        state.Set("curr_character_net_id_solt", slot);
        state.Set("curr_character_net_id_serial", serial);
        var (formations, currentIndex) = CopyFormations();
        RefreshFormationActors(controller, world.Profile.UsesReferenceLayouts
            ? _spawnedCharacters.Keys.ToArray()
            : ReplicatedMembers(formations[currentIndex]));
        _possessionAcknowledged = false;
        _lastPossessionAttempt = Stopwatch.GetTimestamp();
        _lastMove = null;
        _lastMoveReceivedAt = null;
        _lastMoveAckSent = null;
        _moveAckPending = false;
        world.Movement.Reset();
        world.Actions.Initialize(next.AbilitySystem, next.StateManager, world.Assets.Characters[key].Abilities);
        FormationReplicationPending = !world.Profile.UsesReferenceLayouts;
    }

    internal void RefreshFormationActors(NetworkGuid controller, IReadOnlyList<string> keys)
    {
        foreach (var character in _spawnedCharacters.Values)
        {
            var controlled = character.Pawn == _pawn;
            SetVisibility(character.Pawn, !controlled);
            var layout = world.ActorObject(character.Pawn).Layout;
            layout.Set("controller", controlled ? controller : default(NetworkGuid));
            if (!world.Profile.UsesReferenceLayouts)
            {
                layout.Set("is_controlled_character", controlled);
                // Active pawn uses server Authority (3) / AutonomousProxy (2), which UE swaps to
                // client LocalRole = AutonomousProxy. Reserve pawns must receive LocalRole =
                // SimulatedProxy (1) so OnRep_IsControlledCharacter (0x8074730) hides them and
                // disables their collision and movement ticks.
                layout.Set("role", 3U);
                layout.Set("remote_role", controlled ? 2U : 1U);
            }
        }
        world.ActorObject(_state).Layout.Set("equipped_players", keys.Select(key => _spawnedCharacters[key].Pawn).ToArray());
    }

    internal void OpenCharacterChannels(MintServerConnection connection)
    {
        foreach (var character in _spawnedCharacters.Values)
        {
            foreach (var actor in new[] { character.Pawn, world.ActorObject(character.Pawn).Layout.Get<NetworkGuid>("current_weapon") })
            {
                if (!actor.Valid || connection.Channels.Values.Any(channel => channel.Actor == actor)) continue;
                connection.Open(connection.Channels.Keys.Max() + 1, actor, world);
            }
        }
    }

    internal void CompleteFormationReplication() => FormationReplicationPending = false;

    private void SetVisibility(NetworkGuid pawn, bool hidden)
    {
        var layout = world.ActorObject(pawn).Layout;
        if (layout.Fields.Any(field => field.Name == "hidden")) layout.Set("hidden", hidden);
        var weapon = layout.Get<NetworkGuid>("current_weapon");
        if (weapon.Valid)
        {
            var weaponLayout = world.ActorObject(weapon).Layout;
            if (weaponLayout.Fields.Any(field => field.Name == "hidden")) weaponLayout.Set("hidden", hidden);
        }
    }

    public void AcceptMove(NetworkGuid controller, NetworkGuid actor, CurrentPackedMovement move) =>
        MovementService.AcceptMoveCore(controller, actor, move, checkExpiry: true);

    internal bool TrySavePosition(UnrealVector position, SceneDefinition? scene, string? completedTeleport = null)
    {
        if (_persistence == null)
        {
            return true;
        }
        _lastPositionSaveAttempt = Stopwatch.GetTimestamp();
        var accountId = _persistence.Current.AccountId;
        try
        {
            if (completedTeleport == null && _teleportDestination == null && scene == world.Scene)
            {
                _persistence.QueuePositionCheckpoint(position.X, position.Y, position.Z, world.Map.Path, scene?.Id);
                return true;
            }
            _persistence.Update(data =>
            {
                WriteSavedPosition(data, position, scene);
                if (completedTeleport is { } arrivedTeleport) world.Maps.WriteArrival(data, arrivedTeleport);
            });
            return true;
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or System.Data.DBConcurrencyException
            or InvalidOperationException)
        {
            Logger.Warn($"Position for account {accountId} could not be saved: {exception.Message}");
            return false;
        }
    }

    internal void WriteSavedPosition(PlayerData data, UnrealVector position) => WriteSavedPosition(data, position, world.Scene);

    internal void WriteSavedPosition(PlayerData data, UnrealVector position, SceneDefinition? scene)
    {
        data.Position = [position.X, position.Y, position.Z];
        data.PositionMap = world.Map.Path;
        data.PositionScene = scene?.Id;
    }

    internal bool TrySchedulePossessionRetry(out NetworkGuid pawn)
    {
        pawn = default;
        if (!_pawn.Valid || !world.Combat.IsAlive(_pawn) || _possessionAcknowledged
            || Stopwatch.GetElapsedTime(_lastPossessionAttempt).TotalSeconds < 1) return false;
        _lastPossessionAttempt = Stopwatch.GetTimestamp();
        pawn = _pawn;
        return true;
    }

    private HashSet<string> LoadNotifiedUiUnlocks()
    {
        var notified = new HashSet<string>(StringComparer.Ordinal);
        if (Data?.Features.TryGetValue(NotifiedUiUnlocksKey, out var value) != true || value.ValueKind != JsonValueKind.Array)
        {
            return notified;
        }
        foreach (var entry in value.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } id) notified.Add(id);
        }
        return notified;
    }

    public IReadOnlyList<string> UnseenUiUnlocks()
    {
        if (world.Profile.UsesReferenceLayouts || !world.Config.ShowAllGameUi) return [];
        var notified = LoadNotifiedUiUnlocks();
        return world.Assets.FunctionActivationIds.Where(id => !notified.Contains(id)).ToArray();
    }

    public bool HasPersistentAccount => _persistence != null;

    public void RecordUiUnlockNotifications(IReadOnlyList<string> delivered)
    {
        if (_persistence == null || delivered.Count == 0) return;
        var notified = LoadNotifiedUiUnlocks();
        notified.UnionWith(delivered);
        try
        {
            _persistence.SetFeature(NotifiedUiUnlocksKey, JsonSerializer.SerializeToElement(notified.Order(StringComparer.Ordinal)));
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or System.Data.DBConcurrencyException)
        {
            Logger.Warn($"Could not save UI unlock notifications for account {_persistence.Current.AccountId}: {exception.Message}");
        }
    }

    public PlayerActorItemsSnapshot GetActorItemsSnapshot()
    {
        if (!_state.Valid) return new(_state, _inventory, [], []);
        var saved = Data;
        var characters = saved?.Characters
            ?? DefaultRoster().Select((key, index) =>
                new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList();
        var items = characters.Select(row => new ActorInventoryItem(
            world.Assets.Characters[row.Key].CharacterId, row.Slot, row.Serial)).ToArray();
        var details = !world.Profile.UsesReferenceLayouts
            ? characters.Select(row =>
            {
                var characterId = world.Assets.Characters[row.Key].CharacterId;
                var appearance = PlayerAppearanceState.Selection(world.Assets.Appearance, characterId, row);
                var attributes = GetCharacterAttributes(row.Key);
                return new CharacterInventoryItem(characterId, row.Slot, row.Serial,
                    checked((int)row.Level), checked((int)row.Experience), appearance.FashionId, appearance.DyeId)
                {
                    BreakthroughLevel = row.BreakthroughLevel, AwakenLevel = row.AwakenLevel, Attributes = attributes,
                    EquippedFashionId = world.Assets.Appearance.EquippedId(characterId, appearance.FashionId),
                    FashionDyes = PlayerAppearanceState.Dyes(world.Assets.Appearance, characterId, row, appearance),
                    Skills = CharacterSkills(row, 2), CitySkills = CharacterSkills(row, 4),
                    PassiveSkills = CharacterSkills(row, 1).Where(skill => skill.Level > 0).Select(skill => skill.Id).ToArray(),
                    AwakenEffects = CharacterAwakenEffects(row), ClaimedBreakthroughRewards = row.ClaimedBreakthroughRewards.ToArray(),
                    Vitals = GetCharacterVitals(row.Key, attributes)
                };
            }).ToArray()
            : [];
        return new(_state, _inventory, items, details);
    }

    internal CharacterAttributes GetCharacterAttributes(string key)
    {
        var character = Data?.Characters.Single(row => row.Key == key);
        var level = character?.Level ?? 1;
        var stage = character?.BreakthroughLevel ?? 0;
        var growth = character == null ? "" : string.Join('\0', character.AwakenEffects.Order(StringComparer.Ordinal)) + "\n"
            + string.Join('\0', character.SkillLevels.OrderBy(skill => skill.Key, StringComparer.Ordinal).Select(skill => skill.Key + "=" + skill.Value));
        if (_characterAttributes.TryGetValue(key, out var cached) && cached.Level == level && cached.Stage == stage && cached.Growth == growth)
            return cached.Attributes;
        var definition = world.Assets.Characters[key];
        var modifiers = character != null && world.Assets.Cultivation.Characters.TryGetValue(definition.CharacterId, out var cultivation)
            ? CharacterCultivationState.AttributeModifiers(cultivation, character) : [];
        var attributes = world.Assets.CharacterAttributes.Calculate(definition, level, stage, modifiers);
        _characterAttributes[key] = (level, stage, growth, attributes);
        return attributes;
    }

    internal uint? AbilityLevel(NetworkGuid pawn, string abilityId)
    {
        foreach (var (key, actor) in _spawnedCharacters)
        {
            if (actor.Pawn != pawn) continue;
            var entries = world.Assets.Characters[key].Abilities;
            var specs = world.Objects[actor.AbilitySystem].Layout.Get<AbilityArray>("activatable_abilities").Items;
            for (var index = 0; index < entries.Count && index < specs.Count; index++)
                if (string.Equals(AbilityId(entries[index].Name), abilityId, StringComparison.OrdinalIgnoreCase))
                    return specs[index].Get<uint>("level");
        }
        return null;
    }

    internal static string AbilityId(string name)
    {
        var id = name.StartsWith("Default__", StringComparison.Ordinal) ? name[9..] : name;
        return id.EndsWith("_C", StringComparison.Ordinal) ? id[..^2] : id;
    }

    private CharacterSkillLevel[] CharacterSkills(CharacterData character, byte type)
    {
        var id = world.Assets.Characters[character.Key].CharacterId;
        if (!world.Assets.Cultivation.Characters.TryGetValue(id, out var definition)) return [];
        return definition.Skills.Values.Where(skill => skill.Type == type).OrderBy(skill => skill.Id, StringComparer.Ordinal)
            .Select(skill => new CharacterSkillLevel(skill.Id, skill.Tag, CharacterCultivationState.SkillLevel(definition, character, skill.Id))).ToArray();
    }

    private CharacterAwakenEffect[] CharacterAwakenEffects(CharacterData character)
    {
        var id = world.Assets.Characters[character.Key].CharacterId;
        if (!world.Assets.Cultivation.Characters.TryGetValue(id, out var definition)) return [];
        return definition.AwakenEffects.Keys.Order(StringComparer.Ordinal)
            .Select(effect => new CharacterAwakenEffect(effect, character.AwakenEffects.Contains(effect, StringComparer.OrdinalIgnoreCase))).ToArray();
    }

    internal void RefreshCharacterCultivation(CharacterCultivationResult result)
    {
        var key = result.After.Key;
        if (!_spawnedCharacters.TryGetValue(key, out var actor)) return;
        if (!_characterAttributes.TryGetValue(key, out var previous) || previous.Attributes != result.Attributes || previous.Level != result.After.Level)
            world.Combat.UpdateCharacterAttributes(actor.Pawn, result.Attributes, result.After.Level);
        var character = result.After;
        var definition = world.Assets.Cultivation.For(world.Assets.Characters[key].CharacterId);
        var abilities = world.Objects[actor.AbilitySystem].Layout.Get<AbilityArray>("activatable_abilities");
        var entries = world.Assets.Characters[key].Abilities;
        var changed = false;
        for (var index = 0; index < abilities.Items.Count; index++)
        {
            var level = CharacterCultivationState.SkillLevel(definition, character, AbilityId(entries[index].Name));
            if (abilities.Items[index].Get<uint>("level") == level) continue;
            abilities.Items[index].Set("level", level);
            changed = true;
        }
        if (changed) abilities.MarkChanged();
        world.Actions.RefreshAwakeningEffects(key);
    }

    private CharacterVitals GetCharacterVitals(string key, CharacterAttributes attributes)
    {
        if (!_spawnedCharacters.TryGetValue(key, out var actor) || !world.Combat.Contains(actor.Pawn))
            return attributes.InitialVitals;
        var maximum = (float)world.Combat.Attribute(actor.Pawn, "HealthMax");
        var health = (float)world.Combat.Attribute(actor.Pawn, "Health");
        var charge = (float)world.Combat.Attribute(actor.Pawn, "Charge");
        return new(maximum > 0 ? Math.Clamp(health / maximum, 0, 1) : 0, maximum, charge,
            attributes.SatietyMax, attributes.SatietyMax);
    }

    public PlayerFormationsSnapshot GetFormationsSnapshot() => Formations.GetFormationsSnapshot();
    public bool SetCampPlanName(string roomId, int planIndex, string name) =>
        CampPlanNames.Set(roomId, planIndex, name);
    public bool SetFormationPersistent(int formationIndex, bool persistent) =>
        Formations.SetPersistent(formationIndex, persistent);
    public bool ActivateFormation(int formationIndex) => Formations.ActivateFormation(formationIndex);
    public bool RenameFormation(int formationIndex, string name) => Formations.RenameFormation(formationIndex, name);
    public bool EquipCharacter(uint slot, uint serial, int formationIndex) => Formations.EquipCharacter(slot, serial, formationIndex);
    public bool ChangeCharacterFormation(uint slot, uint serial, int formationIndex, int memberIndex) =>
        Formations.ChangeCharacterFormation(slot, serial, formationIndex, memberIndex);
    public bool UnequipCharacter(int formationIndex, int memberIndex) => Formations.UnequipCharacter(formationIndex, memberIndex);
    public bool ExchangeFormationCharacters(int formationIndex, int firstMemberIndex, int secondMemberIndex) =>
        Formations.ExchangeFormationCharacters(formationIndex, firstMemberIndex, secondMemberIndex);
    public bool ReplaceFormation(int formationIndex, IReadOnlyList<(string CharacterId, uint Slot, uint Serial)> items) =>
        Formations.ReplaceFormation(formationIndex, items);
    public void SetLockDirection() { if (_state.Valid) world.ActorObject(_state).Layout.Set("server_ready_flag", true); }
    public void Rename(string name)
    {
        if (!_state.Valid || string.IsNullOrWhiteSpace(name) || name.Length > 128) return;
        _persistence?.Update(data => data.Name = name);
        var state = world.ActorObject(_state).Layout;
        state.Set("str_role_name", name);
        if (_persistence != null) state.Set("player_name_private", name);
    }
}
