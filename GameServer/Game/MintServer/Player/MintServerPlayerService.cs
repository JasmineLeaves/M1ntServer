using System.Diagnostics;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.Util;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed partial class MintServerPlayerService(MintServerWorld world)
{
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
    private sealed record CharacterSpawnLayouts(ReplicatedLayout Pawn,
        (WeaponDefinition Definition, ReplicatedLayout Layout)? Weapon, CharacterAttributes Attributes);

    private PlayerPersistence? _persistence;
    private List<PlayerFormationData>? _sessionFormations;
    private int _sessionCurrentFormationIndex;
    private string? _selectedCharacter;
    private readonly Dictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> _spawnedCharacters = [];
    private readonly Dictionary<string, (uint Level, uint Stage, string Growth, CharacterAttributes Attributes)> _characterAttributes = [];
    public PlayerData? SavedData => _persistence?.Snapshot;
    internal PlayerPersistence? Persistence => _persistence;
    public ActivityService? Activities { get; private set; }
    public InventoryRecipeService? InventoryRecipes { get; private set; }
    public CharacterCultivationService? Cultivation { get; private set; }
    private PlayerData? Data => _persistence?.Current;
    private bool UnlockAllCharacters => world.Config.UnlockAllCharacters
        && !world.Profile.UsesReferenceLayouts
        && world.Assets.SourceFormat == "dumper-jsonl";
    private IReadOnlyList<string> DefaultRoster() =>
        world.Assets.StartingRoster(world.Config.PlayerCharacter, UnlockAllCharacters);
    public string CharacterKey => Data?.ActiveCharacter ?? _selectedCharacter ?? world.Config.PlayerCharacter;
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
    private bool _lockDirectionRequested;
    private NetworkGuid _state;
    private NetworkGuid _pawn;
    private NetworkGuid _inventory;
    private CurrentPackedMovement? _lastMove;
    private long _lastPositionSaveAttempt = Stopwatch.GetTimestamp();
    private long? _lastMoveReceivedAt;
    private long? _lastMoveAckSent;
    private bool _moveAckPending;
    private UnrealVector? _teleportDestination;
    private SceneDefinition? _teleportScene;
    private (uint Index, BitBuffer Data)? _preparedSceneTeleport;
    private NetworkGuid _sceneTeleportController;
    private double _teleportConfirmationRadius = 500;
    private long _teleportStarted;
    private string? _nativeTeleportId;
    private UnrealRotation? _nativeTeleportRotation;
    private bool _nativeTransferExited;
    private bool _nativeLandingCorrected;
    private CurrentPackedMovement? _nativeArrival;
    private (uint Index, BitBuffer Data)? _preparedNativeTransfer;
    private (NetworkGuid Controller, (uint Index, BitBuffer Data) Packet)? _preparedNativeLocation;

    public CurrentPackedMovement? LastMove => _lastMove;
    public NetworkGuid StateGuid => _state;
    public NetworkGuid PawnGuid => _pawn;
    public NetworkGuid InventoryGuid => _inventory;
    public bool PossessionAcknowledged => _possessionAcknowledged;
    public bool LockDirectionRequested => _lockDirectionRequested;
    // Set by MintServerSession for the 1.5.14 join flow: the initial pawn ready
    // flag is staged in BroadcastReadyFlag(10); later character switches ack as before.
    public bool DeferReadyFlag { get; set; }
    internal bool FormationReplicationPending { get; private set; }
    public UnrealVector? PendingTeleport => _teleportDestination;
    internal bool AwaitingMapTransfer => _nativeTeleportId != null;

    public bool Teleport(NetworkGuid controller, UnrealVector destination, out string result) =>
        RequestTeleport(controller, destination, world.Scene, 500, out result);

    private bool RequestTeleport(NetworkGuid controller, UnrealVector destination, SceneDefinition? scene,
        double confirmationRadius, out string result, bool native = false, UnrealRotation? rotation = null)
    {
        if (!_possessionAcknowledged || !_pawn.Valid ||
            world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller") != controller)
        {
            result = "The player has not acknowledged possession yet.";
            return false;
        }
        if (!WorldCatalog.IsValidPosition(destination))
        {
            result = "Coordinates must be finite and within the world bounds.";
            return false;
        }
        if (!WorldMovement.CanOccupy(scene?.Movement ?? world.Map.Movement, destination))
        {
            result = "Coordinates are invalid or intersect configured server collision.";
            return false;
        }
        if (_teleportDestination != null)
        {
            result = "A teleport is already awaiting client movement confirmation.";
            return false;
        }
        // Build before changing state: an unsupported profile must leave the player untouched.
        var packet = world.PacketProjection.SetLocation(world.Profile, destination, rotation);
        world.Practice.Interrupt();
        if (scene != world.Scene) world.PrepareScene(scene);
        _teleportDestination = destination;
        _teleportScene = scene;
        _teleportConfirmationRadius = confirmationRadius;
        _teleportStarted = Stopwatch.GetTimestamp();
        _moveAckPending = false;
        if (native)
        {
            _preparedNativeLocation = (controller, packet);
        }
        else if (scene != world.Scene)
        {
            _preparedSceneTeleport = packet;
            _sceneTeleportController = controller;
        }
        else world.ActorObject(controller).Rpcs.Add(packet);
        result = $"Teleport queued to {destination}; waiting for client movement confirmation.";
        return true;
    }

    internal void SaveMapProgress(string key, MapProgress progress) => _persistence?.SetFeature(key,
        JsonSerializer.SerializeToElement(progress));

    internal bool BeginMapTeleport(NetworkGuid controller, MapTeleportDefinition point)
    {
        if (world.Profile.UsesReferenceLayouts || !_pawn.Valid || !world.Combat.IsAlive(_pawn)) return false;
        var packet = world.PacketProjection.EnterLevelTransfer(world.Profile, point.Level, point.Position,
            point.Rotation, point.Scale, point.Camera);
        var scene = world.Map.Scenes.Values.FirstOrDefault(value => value.Teleports.ContainsKey(point.Id));
        if (!RequestTeleport(controller, point.Position, scene, 2000, out _, native: true, rotation: point.Rotation)) return false;
        // On a networked client, UHTCharacterLevelTransferState (FadeMode=1) handles the loading
        // screen and World Partition streaming but never calls DoPlayerTeleportToLocation locally;
        // the server must move the pawn via ClientSetLocation alongside LevelTransfer.
        _nativeTeleportId = point.Id; _nativeTeleportRotation = point.Rotation; _nativeTransferExited = false; _nativeLandingCorrected = false; _nativeArrival = null;
        world.Actions.BeginLevelTransfer();
        _preparedNativeTransfer = packet;
        Logger.Info($"Map teleport started: {point.Id} -> {point.Position}");
        return true;
    }

    internal NetworkGuid QueuePreparedNativeTransfer()
    {
        if (_preparedNativeTransfer is not { } packet) return default;
        world.Objects[world.Actions.StateManagerGuid].Rpcs.Add(packet);
        _preparedNativeTransfer = null;
        if (_preparedNativeLocation is { } location)
        {
            world.ActorObject(location.Controller).Rpcs.Add(location.Packet);
            _preparedNativeLocation = null;
        }
        return _pawn;
    }

    internal void ConfirmLevelTransferExit()
    {
        if (_nativeTeleportId == null || _teleportDestination is not { } destination) return;
        if (ExpireTeleport()) return;
        _nativeTransferExited = true;
        var controller = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
        if (_nativeArrival is { } move && Math.Abs(move.Location.Z - destination.Z) <= 100)
        {
            AcceptMove(controller, _pawn, move);
        }
        else if (controller.Valid)
        {
            // Streaming is now complete; re-send ClientSetLocation so the pawn lands cleanly on loaded ground
            // (and recovers if it fell underground before World Partition finished streaming).
            _nativeArrival = null;
            world.ActorObject(controller).Rpcs.Add(
                world.PacketProjection.SetLocation(world.Profile, destination, _nativeTeleportRotation));
        }
    }

    public bool TeleportTo(NetworkGuid controller, string id, out string result)
    {
        if (id == "spawn") return Teleport(controller, world.Scene?.Spawn ?? world.Map.Spawn, out result);
        if (world.Map.Teleports.TryGetValue(id, out var position))
            return RequestTeleport(controller, position, null, 500, out result);
        foreach (var scene in world.Map.Scenes.Values)
        {
            if (scene.Teleports.TryGetValue(id, out position))
                return RequestTeleport(controller, position, scene, 500, out result);
        }
        result = $"Teleport '{id}' has no verified coordinates for map '{world.Map.Id}'.";
        return false;
    }

    public bool TravelToScene(NetworkGuid controller, string id, out string result)
    {
        if (id == "world") return RequestTeleport(controller, world.Map.Spawn, null, 500, out result);
        if (world.Map.Scenes.TryGetValue(id, out var scene))
            return RequestTeleport(controller, scene.Spawn, scene, 500, out result);
        result = $"Scene '{id}' has no verified definition in persistent world '{world.Map.Id}'.";
        return false;
    }

    internal NetworkGuid QueuePreparedSceneTeleport()
    {
        if (_preparedSceneTeleport is not { } packet) return default;
        world.ActorObject(_sceneTeleportController).Rpcs.Add(packet);
        _preparedSceneTeleport = null;
        return _sceneTeleportController;
    }

    public bool ExpireTeleport()
    {
        if (_teleportDestination == null) return false;
        var elapsed = Stopwatch.GetElapsedTime(_teleportStarted).TotalSeconds;
        var timeoutSeconds = _nativeTeleportId != null ? 30.0 : 10.0;
        // World Partition streaming typically finishes 2-3s after LevelTransfer starts.
        // Re-apply ClientSetLocation once after streaming settles so a pawn that fell
        // into unloaded terrain/buildings is placed cleanly on top of the loaded floor.
        if (_nativeTeleportId != null && !_nativeLandingCorrected && elapsed >= 2.5 && elapsed < timeoutSeconds)
        {
            _nativeLandingCorrected = true;
            _nativeArrival = null;
            var landingController = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
            if (landingController.Valid)
            {
                world.ActorObject(landingController).Rpcs.Add(
                    world.PacketProjection.SetLocation(world.Profile, _teleportDestination.Value, _nativeTeleportRotation));
                return true;
            }
        }
        if (elapsed < timeoutSeconds) return false;
        if (_nativeTeleportId != null && _nativeArrival is { } arrival)
        {
            // Client already reached the destination even though state-exit RPC was not observed;
            // commit the arrival instead of snapping the player back to the pre-teleport position.
            _nativeTransferExited = true;
            _nativeArrival = null;
            var arrivalController = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
            AcceptMoveCore(arrivalController, _pawn, arrival, checkExpiry: false);
            if (_teleportDestination == null) return false;
        }
        var native = _nativeTeleportId != null;
        if (native) world.Actions.CancelLevelTransfer();
        _nativeTeleportId = null; _nativeTeleportRotation = null; _nativeArrival = null; _nativeTransferExited = false; _nativeLandingCorrected = false;
        _preparedNativeTransfer = null;
        _preparedNativeLocation = null;
        _teleportDestination = null;
        _teleportScene = null;
        _preparedSceneTeleport = null;
        world.ActivateScene(world.Scene);
        // Every timed-out transfer needs a strict return confirmation, including
        // coordinate teleports; otherwise a late target move becomes an ordinary move.
        var controller = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
        RequestTeleport(controller, world.Actors[_pawn].Position, world.Scene, 1, out _);
        Logger.Warn("Teleport was not confirmed within 10 seconds; saved position was not changed.");
        return true;
    }

    public void LoadAccount(MintServerDatabase database, long accountId)
    {
        var defaultAvatarId = world.Profile.UsesReferenceLayouts ? ReferenceDefaultAvatarId : PlayerData.DefaultAvatarId;
        _persistence = new(database, world.Assets, accountId, world.Config.PlayerCharacter, defaultAvatarId,
            unlockAllCharacters: UnlockAllCharacters);
        if (world.Config.UnlockAllFashions) UnlockAllFashions();
        if (world.Config.UnlockAllVehicleKeys) GrantAllVehicleKeys();
        Cultivation = world.Profile.UsesReferenceLayouts ? null : new(_persistence, world.Assets);
        InventoryRecipes = !world.Profile.UsesReferenceLayouts && world.Assets.Inventory.Available ? new(_persistence, world.Assets.Inventory) : null;
        _sessionFormations = null;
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

    // "全皮肤": persist every catalog fashion of each owned character into the
    // account's FashionDyes map, so the inventory detail array carries all skins.
    private void UnlockAllFashions()
    {
        if (_persistence == null || world.Profile.UsesReferenceLayouts) return;
        var catalog = world.Assets.Appearance;
        if (catalog.AllFashionIds.Count == 0) return;
        _persistence.Update(data =>
        {
            foreach (var row in data.Characters)
            {
                if (!world.Assets.Characters.TryGetValue(row.Key, out var definition)) continue;
                foreach (var id in catalog.Fashions(definition.CharacterId)) row.FashionDyes.TryAdd(id, -1);
            }
            // The 1.5.14 client treats fashion outfits as real backpack items
            // (Fashion_character_1057_02 -> ItemToolData_UnlockAppearance
            // AppearanceID Fashion_1057_2, bAutoUseWhenAdd). Grant every mapped
            // fashion item so the client auto-uses and unlocks the appearance.
            var granted = 0;
            foreach (var fashionId in catalog.AllFashionIds)
            {
                var itemId = catalog.FashionItem(fashionId);
                if (itemId == null) continue;
                if (data.Inventory.Any(i => string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase))) continue;
                var instanceId = data.NextItemId;
                data.NextItemId = checked(instanceId + 1);
                data.Inventory.Add(new() { InstanceId = instanceId, Container = InventoryCatalog.Backpack, TemplateId = itemId, Quantity = 1 });
                granted++;
            }
            if (granted > 0) Logger.Info($"UnlockAllFashions: granted {granted} fashion backpack items");
        });
        Logger.Info($"UnlockAllFashions: {catalog.AllFashionIds.Count} fashion ids across {_persistence.Current.Characters.Count} owned characters");
    }

    // "全载具钥匙": the 1.5.14 client represents every vehicle as a backpack key item
    // (DT_VehicleItemData row ids, see VehicleKeys.AllIds). Grant all missing keys so the
    // vehicle list shows every car as owned. Idempotent: existing keys are kept as-is.
    private void GrantAllVehicleKeys()
    {
        if (_persistence == null || world.Profile.UsesReferenceLayouts) return;
        var granted = 0;
        _persistence.Update(data =>
        {
            foreach (var itemId in VehicleKeys.AllIds)
            {
                if (data.Inventory.Any(i => string.Equals(i.TemplateId, itemId, StringComparison.OrdinalIgnoreCase))) continue;
                var instanceId = data.NextItemId;
                data.NextItemId = checked(instanceId + 1);
                data.Inventory.Add(new() { InstanceId = instanceId, Container = InventoryCatalog.Backpack, TemplateId = itemId, Quantity = 1 });
                granted++;
            }
            if (granted > 0) Logger.Info($"GrantAllVehicleKeys: granted {granted} vehicle key items");
        });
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
        state.Initialize("avatar_id", UnrealName.Custom("1"));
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
    private bool HasFormationLayout(string key)
    {
        if (world.Profile.UsesReferenceLayouts) return true;
        bool HasLayout(string layout, string reflectedClass) =>
            world.Profile.TryLayoutBound(world.Profile.ResolveLayoutKey(layout, reflectedClass), out _);
        return HasLayout("HTPlayerCharacter", world.Assets.Characters[key].ReflectedClass)
            && (WeaponFor(key) is not { } weapon || HasLayout("WeaponBase", weapon.ReflectedClass));
    }

    private string[] ReplicatedMembers(PlayerFormationData formation) =>
        formation.CharacterKeys.OfType<string>().Where(HasFormationLayout).ToArray();

    private CharacterSpawnLayouts PrepareCharacterSpawn(string key)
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

    private NetworkGuid SpawnCharacter(NetworkGuid controller, NetworkGuid state, string key, UnrealVector location, CharacterSpawnLayouts layouts)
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
                ? world.Assets.Cultivation.SkillLevel(cultivation, savedCharacter, skillId) : 1U;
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
            : world.Assets.Appearance.ActorSelection(config.CharacterId, savedCharacter);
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
        _spawnedCharacters.Add(key, (guid, abilityGuid, stateManagerGuid));
        return guid;
    }

    public void AcknowledgePossession(NetworkGuid controller, NetworkGuid pawn)
    {
        if (pawn != _pawn || !pawn.Valid || !world.Combat.IsAlive(pawn)
            || world.ActorObject(pawn).Layout.Get<NetworkGuid>("controller") != controller) return;
        // fadia-rs parity: during the initial join the pawn ready flag is staged in
        // BroadcastReadyFlag(10) after the state drain. Character switches (DeferReadyFlag
        // is false once the join completed) still flip it on the possession ACK.
        var deferFirstAck = DeferReadyFlag;
        DeferReadyFlag = false;
        if (!deferFirstAck) world.ActorObject(pawn).Layout.Set("server_ready_flag", true);
        if (!_possessionAcknowledged && world.Profile == MintServerProtocolProfiles.Client1514)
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

    private void SelectCharacterPawn(NetworkGuid controller, string key, uint slot, uint serial)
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

    private void RefreshFormationActors(NetworkGuid controller, IReadOnlyList<string> keys)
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
        AcceptMoveCore(controller, actor, move, checkExpiry: true);

    private void AcceptMoveCore(NetworkGuid controller, NetworkGuid actor, CurrentPackedMovement move, bool checkExpiry)
    {
        if (!_possessionAcknowledged || actor != _pawn || !world.Combat.IsAlive(actor) ||
            world.ActorObject(actor).Layout.Get<NetworkGuid>("controller") != controller ||
            !float.IsFinite(move.Timestamp) || move.Timestamp <= 0 || !WorldCatalog.IsValidPosition(move.Location))
        {
            return;
        }
        // Incoming RPCs run before the maintenance tick. Enforce the deadline
        // here too so its final move cannot commit an already expired transfer.
        if (checkExpiry && ExpireTeleport()) return;
        if (!world.Movement.TryResolve(move, out move,
            allowUnregisteredStaticBases: world.Map.MovementBases.Count == 0 && !world.Movement.HasBases)) return;
        // The first observed move may already be near the client's 240s reset.
        // Compare elapsed time since the last accepted sample, not since login.
        var now = Stopwatch.GetTimestamp();
        if (_lastMove is { } previous)
        {
            var elapsed = _lastMoveReceivedAt is { } receivedAt
                ? Stopwatch.GetElapsedTime(receivedAt, now).TotalSeconds : 0;
            var delta = (double)move.Timestamp - previous.Timestamp;
            if (delta <= 0)
            {
                delta += MoveTimestampPeriod;
                if (delta <= 0 || delta > elapsed + MoveTimestampToleranceSeconds) return;
            }
            else if (delta > MoveTimestampPeriod / 2 && delta > elapsed + MoveTimestampToleranceSeconds)
                return; // A pre-reset packet cannot jump forward without matching server time.
        }
        if (_teleportDestination is { } destination)
        {
            if (_preparedSceneTeleport != null || _preparedNativeTransfer != null || _preparedNativeLocation != null) return;
            var dx = move.Location.X - destination.X;
            var dy = move.Location.Y - destination.Y;
            var dz = move.Location.Z - destination.Z;
            // Old queued moves must not undo the teleport or be acknowledged as accepted.
            if (dx * dx + dy * dy + dz * dz > _teleportConfirmationRadius * _teleportConfirmationRadius
                || !WorldMovement.CanOccupy(_teleportScene?.Movement ?? world.Map.Movement, move.Location)) return;
            if (_nativeTeleportId != null && !_nativeTransferExited)
            {
                var delta = _nativeArrival is { } previousArrival ? move.Timestamp - previousArrival.Timestamp : 1;
                if (delta > 0 && delta < MoveTimestampPeriod / 2 || delta < -MoveTimestampPeriod / 2)
                {
                    // Keep the resolved observation: a platform may move or disappear
                    // while the client is still completing its LevelTransfer state.
                    _nativeArrival = move;
                }
                return;
            }
            if (!TrySavePosition(move.Location, _teleportScene, _nativeTeleportId))
            {
                return;
            }
            _teleportDestination = null;
            world.ActivateScene(_teleportScene);
            _teleportScene = null;
            if (_nativeTeleportId is { } completed)
            {
                world.Maps.Arrived(completed);
                world.Actions.CompleteLevelTransfer();
                _nativeTeleportId = null; _nativeTeleportRotation = null; _nativeArrival = null; _nativeTransferExited = false; _nativeLandingCorrected = false;
            }
            world.Actors[controller].Position = move.Location;
            world.ActorObject(controller).Layout.Set("spawn_location", move.Location);
            Logger.Info($"Teleport confirmed on {world.Map.Id}: {move.Location}");
        }
        else if (!world.Movement.TryValidate(world.MovementDefinition, world.Actors[actor].Position, _lastMove, move, out var error))
        {
            // A correction must be confirmed very close to the last accepted position;
            // the ordinary teleport radius must not create a collision bypass.
            RequestTeleport(controller, world.Actors[actor].Position, world.Scene, 1, out _);
            Logger.Debug(error);
            return;
        }
        // Only accepted samples may be checkpointed; pending teleports never replace this position.
        world.Actors[actor].Position = move.Location;
        world.Actors[actor].Rotation = move.Rotation;
        _lastMoveReceivedAt = now;
        _lastMove = move;
        _moveAckPending = true;
    }

    public void CheckpointPosition(bool force = false)
    {
        if (Data is not { } saved || _lastMove is not { } move)
        {
            return;
        }
        if (saved.PositionMap == world.Map.Path && saved.PositionScene == world.Scene?.Id && saved.Position[0] == move.Location.X &&
            saved.Position[1] == move.Location.Y && saved.Position[2] == move.Location.Z)
        {
            return;
        }
        if (!force && Stopwatch.GetElapsedTime(_lastPositionSaveAttempt).TotalSeconds < PositionCheckpointSeconds)
        {
            return;
        }
        TrySavePosition(move.Location, world.Scene);
    }

    private bool TrySavePosition(UnrealVector position, SceneDefinition? scene, string? completedTeleport = null)
    {
        if (_persistence == null)
        {
            return true;
        }
        _lastPositionSaveAttempt = Stopwatch.GetTimestamp();
        var accountId = _persistence.Current.AccountId;
        try
        {
            _persistence.Update(data =>
            {
                WriteSavedPosition(data, position, scene);
                if (completedTeleport is { } id) world.Maps.WriteArrival(data, id);
            });
            return true;
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or System.Data.DBConcurrencyException)
        {
            Logger.Warn($"Position for account {accountId} could not be saved: {exception.Message}");
            return false;
        }
    }

    private void WriteSavedPosition(PlayerData data, UnrealVector position) => WriteSavedPosition(data, position, world.Scene);

    private void WriteSavedPosition(PlayerData data, UnrealVector position, SceneDefinition? scene)
    {
        data.Position = [position.X, position.Y, position.Z];
        data.PositionMap = world.Map.Path;
        data.PositionScene = scene?.Id;
    }

    internal bool TryTakeMoveAcknowledgement(out float timestamp)
    {
        timestamp = default;
        if (!_moveAckPending || _lastMove is not { } move) return false;
        var now = Stopwatch.GetTimestamp();
        // Coalesce responses on the existing reliable channel rather than enqueueing every sample.
        if (_lastMoveAckSent is { } last && Stopwatch.GetElapsedTime(last, now).TotalMilliseconds < 50) return false;
        _lastMoveAckSent = now;
        _moveAckPending = false;
        timestamp = move.Timestamp;
        return true;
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
                var appearance = world.Assets.Appearance.Selection(characterId, row);
                var attributes = GetCharacterAttributes(row.Key);
                return new CharacterInventoryItem(characterId, row.Slot, row.Serial,
                    checked((int)row.Level), checked((int)row.Experience), appearance.FashionId, appearance.DyeId)
                {
                    BreakthroughLevel = row.BreakthroughLevel, AwakenLevel = row.AwakenLevel, Attributes = attributes,
                    EquippedFashionId = world.Assets.Appearance.EquippedId(characterId, appearance.FashionId),
                    FashionDyes = world.Assets.Appearance.Dyes(characterId, row, appearance),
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
            ? world.Assets.Cultivation.AttributeModifiers(cultivation, character) : [];
        var attributes = world.Assets.CharacterAttributes.Calculate(definition, level, stage, modifiers);
        _characterAttributes[key] = (level, stage, growth, attributes);
        return attributes;
    }

    private static string AbilityId(string name)
    {
        var id = name.StartsWith("Default__", StringComparison.Ordinal) ? name[9..] : name;
        return id.EndsWith("_C", StringComparison.Ordinal) ? id[..^2] : id;
    }

    private CharacterSkillLevel[] CharacterSkills(CharacterData character, byte type)
    {
        var id = world.Assets.Characters[character.Key].CharacterId;
        if (!world.Assets.Cultivation.Characters.TryGetValue(id, out var definition)) return [];
        return definition.Skills.Values.Where(skill => skill.Type == type).OrderBy(skill => skill.Id, StringComparer.Ordinal)
            .Select(skill => new CharacterSkillLevel(skill.Id, skill.Tag, world.Assets.Cultivation.SkillLevel(definition, character, skill.Id))).ToArray();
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
        if (!_characterAttributes.TryGetValue(key, out var previous) || previous.Attributes != result.Attributes)
            world.Combat.UpdateCharacterAttributes(actor.Pawn, result.Attributes);
        var character = result.After;
        var definition = world.Assets.Cultivation.For(world.Assets.Characters[key].CharacterId);
        var abilities = world.Objects[actor.AbilitySystem].Layout.Get<AbilityArray>("activatable_abilities");
        var entries = world.Assets.Characters[key].Abilities;
        var changed = false;
        for (var index = 0; index < abilities.Items.Count; index++)
        {
            var level = world.Assets.Cultivation.SkillLevel(definition, character, AbilityId(entries[index].Name));
            if (abilities.Items[index].Get<uint>("level") == level) continue;
            abilities.Items[index].Set("level", level);
            changed = true;
        }
        if (changed) abilities.MarkChanged();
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

    public PlayerFormationsSnapshot GetFormationsSnapshot()
    {
        var data = Data;
        var characters = data?.Characters ?? DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList();
        var formations = data?.Formations ?? _sessionFormations ?? PlayerPersistence.DefaultFormations(characters, world.Assets);
        var charactersByKey = characters.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var snapshots = formations.Select(formation => new CharacterFormationSnapshot(
            formation.Name, formation.UgcId, formation.CharacterKeys.Select(key =>
            {
                if (key == null || !HasFormationLayout(key)) return null;
                var character = charactersByKey[key];
                return new FormationCharacterSnapshot(world.Assets.Characters[key].CharacterId, character.Slot, character.Serial);
            }).ToArray())).ToArray();
        return new(data?.CurrentFormationIndex ?? _sessionCurrentFormationIndex, snapshots);
    }

    public bool ActivateFormation(int formationIndex)
    {
        var (formations, _) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)) return false;
        return SaveFormations(formations, formationIndex);
    }

    public bool RenameFormation(int formationIndex, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return false;
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)) return false;
        formations[formationIndex].Name = name;
        return SaveFormations(formations, currentIndex);
    }

    public bool EquipCharacter(uint slot, uint serial, int formationIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)
            || FindCharacter(slot, serial) is not { } character || !HasFormationLayout(character.Key)) return false;
        var members = formations[formationIndex].CharacterKeys;
        if (members.Contains(character.Key, StringComparer.Ordinal)) return true;
        var memberIndex = members.FindIndex(key => key == null);
        if (memberIndex < 0) return false;
        members[memberIndex] = character.Key;
        return SaveFormations(formations, currentIndex);
    }

    public bool ChangeCharacterFormation(uint slot, uint serial, int formationIndex, int memberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, memberIndex)
            || FindCharacter(slot, serial) is not { } character || !HasFormationLayout(character.Key)) return false;
        var members = formations[formationIndex].CharacterKeys;
        var previousIndex = members.IndexOf(character.Key);
        if (previousIndex == memberIndex) return true;
        if (previousIndex >= 0)
        {
            members[previousIndex] = members[memberIndex];
        }
        members[memberIndex] = character.Key;
        return SaveFormations(formations, currentIndex);
    }

    public bool UnequipCharacter(int formationIndex, int memberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, memberIndex)) return false;
        formations[formationIndex].CharacterKeys[memberIndex] = null;
        return SaveFormations(formations, currentIndex);
    }

    public bool ExchangeFormationCharacters(int formationIndex, int firstMemberIndex, int secondMemberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, firstMemberIndex)
            || !ValidMemberIndex(formations, secondMemberIndex)) return false;
        (formations[formationIndex].CharacterKeys[firstMemberIndex], formations[formationIndex].CharacterKeys[secondMemberIndex]) =
            (formations[formationIndex].CharacterKeys[secondMemberIndex], formations[formationIndex].CharacterKeys[firstMemberIndex]);
        return SaveFormations(formations, currentIndex);
    }

    public bool ReplaceFormation(int formationIndex, IReadOnlyList<(string CharacterId, uint Slot, uint Serial)> items)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || items.Count > formations[formationIndex].CharacterKeys.Count) return false;
        var keys = Enumerable.Repeat<string?>(null, 4).ToList();
        var index = 0;
        foreach (var item in items)
        {
            if (item is ("None", 0, 0))
            {
                index++;
                continue;
            }
            var character = FindCharacter(item.Slot, item.Serial);
            if (character == null || !HasFormationLayout(character.Key) || world.Assets.Characters[character.Key].CharacterId != item.CharacterId
                || keys.Contains(character.Key, StringComparer.Ordinal)) return false;
            keys[index++] = character.Key;
        }
        formations[formationIndex].CharacterKeys = keys;
        return SaveFormations(formations, currentIndex);
    }

    private (List<PlayerFormationData> Formations, int CurrentIndex) CopyFormations()
    {
        var data = Data;
        var source = data?.Formations ?? _sessionFormations;
        var formations = source == null
            ? PlayerPersistence.DefaultFormations(data?.Characters ?? DefaultRoster()
                .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList(), world.Assets)
            : source.Select(formation => new PlayerFormationData
                { Name = formation.Name, UgcId = formation.UgcId, CharacterKeys = formation.CharacterKeys.ToList() }).ToList();
        return (formations, data?.CurrentFormationIndex ?? _sessionCurrentFormationIndex);
    }

    private bool SaveFormations(List<PlayerFormationData> formations, int currentIndex)
    {
        if (formations.Count is < 1 or > 10 || (uint)currentIndex >= (uint)formations.Count
            || formations.Any(formation => formation.CharacterKeys.Count != 4))
            throw new InvalidDataException("Invalid character formation state.");
        // A profile that displays an unavailable saved slot as empty must not erase it
        // when the client sends back its visible team, or overwrite it during a swap.
        var stored = Data?.Formations ?? _sessionFormations;
        if (stored != null)
        {
            if (stored.Count != formations.Count) return false;
            for (var team = 0; team < stored.Count; team++)
            {
                var members = formations[team].CharacterKeys;
                for (var slot = 0; slot < members.Count; slot++)
                {
                    var saved = stored[team].CharacterKeys[slot];
                    if (members[slot] is { } member && member != saved && !HasFormationLayout(member)) return false;
                    if (saved == null || members[slot] == saved || HasFormationLayout(saved)) continue;
                    if (members[slot] != null) return false;
                    members[slot] = saved;
                }
            }
        }
        var ownedKeys = (Data?.Characters ?? DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList())
            .Select(character => character.Key).ToHashSet(StringComparer.Ordinal);
        if (formations.Any(formation => formation.CharacterKeys.OfType<string>().Any(key => !ownedKeys.Contains(key))
            || formation.CharacterKeys.OfType<string>().Distinct(StringComparer.Ordinal).Count() !=
                formation.CharacterKeys.OfType<string>().Count()))
            throw new InvalidDataException("Character formation contains an unowned or duplicate character.");
        var keys = ReplicatedMembers(formations[currentIndex]);
        if (keys.Length == 0) return false;
        var oldKey = CharacterKey;
        var nextKey = keys.Contains(oldKey, StringComparer.Ordinal) ? oldKey : keys[0];
        if (nextKey != oldKey && (!_possessionAcknowledged || _teleportDestination != null
            || world.Actions.IsInState(CharacterState.Dead) || world.Actions.IsInState(CharacterState.HitStun)
            || world.Actions.IsInState(CharacterState.Dialogue) || world.Actions.IsInState(CharacterState.Driving))) return false;
        // Resolve every new actor and outgoing RPC before committing the candidate save.
        var prepared = keys.Where(key => !_spawnedCharacters.ContainsKey(key))
            .ToDictionary(key => key, PrepareCharacterSpawn, StringComparer.Ordinal);
        var controller = world.ActorObject(_pawn).Layout.Get<NetworkGuid>("controller");
        var changed = nextKey == oldKey ? ((uint Index, BitBuffer Data)?)null
            : world.PacketProjection.CharacterChanged(world.Profile, world.Assets.Characters[nextKey].CharacterId,
                world.Assets.Characters[oldKey].CharacterId);
        var restartIndex = changed == null ? (uint?)null : world.Profile.Rpc(MintServerRpc.ClientRestart);
        var location = changed == null || world.Profile.UsesReferenceLayouts ? ((uint Index, BitBuffer Data)?)null
            : world.PacketProjection.SetLocation(world.Profile, world.Actors[_pawn].Position, _lastMove?.ControlRotation);
        var copy = formations.Select(formation => new PlayerFormationData
            { Name = formation.Name, UgcId = formation.UgcId, CharacterKeys = formation.CharacterKeys.ToList() }).ToList();
        if (_persistence != null)
        {
            _persistence.Update(data =>
            {
                data.Formations = copy;
                data.CurrentFormationIndex = currentIndex;
                data.ActiveCharacter = nextKey;
                if (nextKey != oldKey && _lastMove is { } move) WriteSavedPosition(data, move.Location);
            });
        }
        else
        {
            _sessionFormations = copy;
            _sessionCurrentFormationIndex = currentIndex;
        }
        foreach (var (key, layouts) in prepared)
        {
            SpawnCharacter(controller, _state, key, world.Actors[_pawn].Position, layouts);
        }
        if (changed is { } change && restartIndex is { } index)
        {
            var character = FindCharacterByKey(nextKey);
            SelectCharacterPawn(controller, nextKey, character.Slot, character.Serial);
            var rpcs = world.ActorObject(controller).Rpcs;
            rpcs.Add(world.PacketProjection.PlayerObject(index, _pawn));
            if (location is { } correction) rpcs.Add(correction);
            rpcs.Add(change);
        }
        else RefreshFormationActors(controller, keys);
        FormationReplicationPending = true;
        return true;
    }

    private CharacterData? FindCharacter(uint slot, uint serial) =>
        (Data?.Characters ?? DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList())
        .SingleOrDefault(character => character.Slot == slot && character.Serial == serial);

    private CharacterData FindCharacterByKey(string key) =>
        Data?.Characters.Single(character => character.Key == key)
        ?? new CharacterData { Key = key, Slot = checked((uint)DefaultRoster().ToList().IndexOf(key) + 1) };


    private static bool ValidFormationIndex(IReadOnlyList<PlayerFormationData> formations, int index) =>
        (uint)index < (uint)formations.Count;

    private static bool ValidMemberIndex(IReadOnlyList<PlayerFormationData> formations, int index) => index is >= 0 and < 4;

    public void SetLockDirection() { _lockDirectionRequested = true; }

    // fadia-rs P129_READY parity: PlayerState handle=35 first (stage 9), then the
    // controlled character handle=89/94 (stage 10), after possession ACK, the
    // initial state drain and a 1.5 s spacing between the two stages.
    public void BroadcastReadyFlag(int stage)
    {
        if (stage == 9 && _state.Valid)
        {
            world.ActorObject(_state).Layout.Set("server_ready_flag", true);
            Logger.Info($"P129_READY stage=9 target=PlayerState handle=35 actor={_state.Value} ack={_possessionAcknowledged} bootstrap_drained=true");
        }
        else if (stage == 10 && _pawn.Valid)
        {
            world.ActorObject(_pawn).Layout.Set("server_ready_flag", true);
            DeferReadyFlag = false;
            Logger.Info($"P129_READY stage=10 target=Character handle=89 actor={_pawn.Value} ack={_possessionAcknowledged} bootstrap_drained=true");
        }
    }
    public void Rename(string name)
    {
        if (!_state.Valid || string.IsNullOrWhiteSpace(name) || name.Length > 128) return;
        _persistence?.Update(data => data.Name = name);
        var state = world.ActorObject(_state).Layout;
        state.Set("str_role_name", name);
        if (_persistence != null) state.Set("player_name_private", name);
    }
}
