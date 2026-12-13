using MintServer.Configuration;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;

namespace MintServer.GameServer.Game.MintServer;

/// <summary>One mutable world per UDP session, owned by the server receive thread.</summary>
public sealed class MintServerWorld : IDisposable
{
    private readonly MintServerDatabase? _database;
    private readonly GameAdmission? _admission;
    private long? _accountId;
    internal MintServerDatabase? Database => _database;
    internal long? AccountId => _accountId ?? Player.Persistence?.Current.AccountId;
    private string? _uniqueId;
    private GameSdkMapDelivery? _mapDelivery;
    private System.Net.IPAddress? _remoteAddress;
    private readonly Dictionary<NetworkGuid, NetworkGuid> _outers = [];
    public GameAssets Assets { get; }
    public MapDefinition Map { get; }
    public SceneDefinition? Scene { get; private set; }
    public WorldMovement Movement { get; } = new();
    public MovementDefinition MovementDefinition => Scene?.Movement ?? Map.Movement;
    public MintServerConfiguration Config { get; }
    public NetworkGuidCache Guids { get; }
    public Dictionary<NetworkGuid, WorldActor> Actors { get; } = [];
    public Dictionary<NetworkGuid, ReplicatedObject> Objects { get; } = [];
    public MintServerPlayerService Player { get; }
    public MapRecordService Maps { get; }
    public MailService Mail { get; }
    public GachaService Gacha { get; }
    public CharacterActionService Actions { get; }
    public CombatService Combat { get; }
    public CombatPractice Practice { get; }
    private readonly IPlayerPacketProjection? _packetProjection;
    public IPlayerPacketProjection PacketProjection => _packetProjection
        ?? throw new InvalidOperationException("A Send-layer player packet projection must be supplied by the server or test composition root.");
    public MintServerProtocolProfile Profile { get; }
    public NetworkGuid GameState { get; }
    public NetworkGuid DataLayers { get; }
    public NetworkGuid PersistentLevel { get; }
    public NetworkGuid ControllerClass { get; }
    public NetworkGuid PlayerStateClass { get; }
    public NetworkGuid HudClass { get; }

    public MintServerWorld(GameAssets assets, MintServerConfiguration config, MintServerDatabase? database = null,
        GameAdmission? admission = null, IPlayerPacketProjection? packetProjection = null)
        : this(assets, config, MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled),
            database, admission, packetProjection: packetProjection)
    {
    }

    internal MintServerWorld(GameAssets assets, MintServerConfiguration config, MintServerProtocolProfile profile,
        MintServerDatabase? database = null, GameAdmission? admission = null, TimeProvider? combatClock = null,
        IPlayerPacketProjection? packetProjection = null)
    {
        _database = database;
        _admission = admission;
        Assets = assets; Config = config;
        Map = assets.Worlds.Resolve(config.Map);
        Profile = profile;
        _packetProjection = packetProjection;
        Guids = new(Map.Path);
        var gameModeClass = Static("/Game/Blueprints/GameMode/BP_HTGameMode", "BP_HTGameMode_C");
        ControllerClass = Static("/Game/Blueprints/Share/Character/Player/BP_PlayerControllerBase", "Default__BP_PlayerControllerBase_C");
        PlayerStateClass = Static("/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase", "Default__BP_PlayerStateBase_C");
        var stateClass = Static("/Game/Blueprints/GameMode/BP_GameStateBase", "Default__BP_GameStateBase_C");
        HudClass = Static("/Game/HUD/BP_HTHUD", "BP_HTHUD_C");
        var spectator = Static("/Script/Engine", "SpectatorPawn");
        var stateGuid = Guids.Dynamic();
        var experienceGuid = Guids.Dynamic("GameExperienceComponent");
        var experienceClass = Static("/Game/GameExperiences/BP_MassExperience", "Default__BP_MassExperience_C");
        var experience = CreateLayout("GameExperienceComponent");
        experience.Initialize("current_game_experience", experienceClass);
        experience.RequiredExports.Add(experienceClass);
        var state = Roles("HTGameState", 1, 3);
        state.Set("game_mode_class", gameModeClass); state.Set("spectator_class", spectator);
        state.Initialize("replicated_has_begun_play", true);
        state.Initialize("match_state", UnrealName.Custom("InProgress"));
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        state.Set("hotta_server_date_time_now", now);
        state.Set("hotta_server_date_time_utc_now", now - 3 * 3600 * 1000);
        state.RequiredExports.AddRange([gameModeClass, spectator]);
        GameState = Spawn(stateGuid, stateClass, state, default, [(experienceGuid, experience)]);
        var mapName = Map.Path.Split('/')[^1];
        PersistentLevel = Static(Map.Path, mapName, "PersistentLevel");
        var layersGuid = Static("PersistentLevel", "WorldDataLayers");
        var layers = Roles("WorldDataLayers", 1, 3);
        var active = Map.ActiveDataLayers.Select(UnrealName.Custom).ToArray();
        var loaded = Map.LoadedDataLayers.Select(UnrealName.Custom).ToArray();
        layers.Set("rep_active_data_layer_names", active);
        layers.Set("rep_effective_active_data_layer_names", active);
        layers.Set("rep_loaded_data_layer_names", loaded);
        layers.Set("rep_effective_loaded_data_layer_names", loaded);
        DataLayers = Spawn(layersGuid, layersGuid, layers, default, []);
        foreach (var basis in Map.MovementBases)
        {
            // Keep a fully qualified key: different platforms often share a Root component name.
            var component = Guids.Static(basis.Path);
            Movement.SetBase(component, new(basis.Position, basis.Rotation), basis.Relative);
            state.RequiredExports.Add(component);
        }
        Player = new(this);
        Maps = new(this);
        Mail = new(this);
        Gacha = new(this);
        combatClock ??= TimeProvider.System;
        Combat = new(assets.Combat, combatClock);
        Actions = new(this);
        Practice = new(this, combatClock);
        Combat.Died += Actions.ActorDied;
        Combat.Died += Practice.Died;
        Combat.Revived += Actions.ActorRevived;
    }

    internal bool TickCombat() => Combat.Tick() | Practice.Tick();

    internal void PrepareScene(SceneDefinition? target)
    {
        // Preload the target without hiding the source before the client confirms arrival.
        SetLayers((Scene?.ActiveDataLayers ?? Map.ActiveDataLayers).Concat(target?.ActiveDataLayers ?? Map.ActiveDataLayers),
            (Scene?.LoadedDataLayers ?? Map.LoadedDataLayers).Concat(target?.LoadedDataLayers ?? Map.LoadedDataLayers));
    }

    internal void ActivateScene(SceneDefinition? scene)
    {
        if (Scene != scene && Practice.Running) Practice.Stop();
        Scene = scene;
        SetLayers(scene?.ActiveDataLayers ?? Map.ActiveDataLayers, scene?.LoadedDataLayers ?? Map.LoadedDataLayers);
        Movement.Reset();
    }

    private void SetLayers(IEnumerable<string> activeNames, IEnumerable<string> loadedNames)
    {
        var activeValues = activeNames.Distinct(StringComparer.Ordinal).ToArray();
        var active = activeValues.Select(UnrealName.Custom).ToArray();
        var loaded = loadedNames.Except(activeValues, StringComparer.Ordinal).Select(UnrealName.Custom).ToArray();
        var layout = ActorObject(DataLayers).Layout;
        layout.Set("rep_active_data_layer_names", active);
        layout.Set("rep_effective_active_data_layer_names", active);
        layout.Set("rep_loaded_data_layer_names", loaded);
        layout.Set("rep_effective_loaded_data_layer_names", loaded);
    }

    public ReplicatedLayout CreateLayout(string name, string? characterKey = null)
    {
        if (name is "HTPlayerCharacter" or "WeaponBase") characterKey ??= Player.CharacterKey;
        string? actualClass = name switch
        {
            "HTPlayerCharacter" => Assets.Characters[characterKey!].ReflectedClass,
            "WeaponBase" => Player.WeaponFor(characterKey!)?.ReflectedClass
                ?? throw new InvalidDataException($"No equipped weapon for {characterKey}."),
            _ => null
        };
        return MintServerLayouts.Create(name, Profile, actualClass);
    }

    public ReplicatedLayout Roles(string name, uint remote, uint role, string? characterKey = null)
    {
        var layout = CreateLayout(name, characterKey);
        layout.Initialize("remote_role", remote); layout.Initialize("role", role);
        return layout;
    }

    public NetworkGuid Static(params string[] paths)
    {
        NetworkGuid previous = default;
        foreach (var path in paths)
        {
            var guid = Guids.Static(path);
            if (previous.Valid) _outers[guid] = previous;
            previous = guid;
        }
        return previous;
    }
    public void Attach(NetworkGuid child, NetworkGuid parent) => _outers[child] = parent;

    public NetworkGuid Spawn(NetworkGuid guid, NetworkGuid archetype, ReplicatedLayout layout, UnrealVector position,
        IReadOnlyList<(NetworkGuid Guid, ReplicatedLayout Layout)> children)
    {
        Actors.Add(guid, new(guid, archetype, position));
        var actor = new ReplicatedObject(guid == archetype ? layout : CreateLayout("NullLayout"));
        Objects.Add(guid, actor);
        if (guid != archetype)
        {
            Objects.Add(archetype, new(layout));
        }
        foreach (var child in children)
        {
            actor.Children.Add(child.Guid); Objects.Add(child.Guid, new(child.Layout));
            if (child.Guid.Dynamic) Attach(child.Guid, guid);
        }
        if (guid != archetype) actor.Children.Add(archetype);
        return guid;
    }

    public ReplicatedObject ActorObject(NetworkGuid guid) => Objects[Actors[guid].Archetype];

    public void ExportForChannel(NetworkGuid guid, ActorChannel channel)
    {
        channel.Export(ExportChain(guid.Dynamic ? PersistentLevel : guid));
        ExportObject(guid, channel);
    }
    private void ExportObject(NetworkGuid guid, ActorChannel channel)
    {
        var value = Objects[guid];
        foreach (var child in value.Children)
        {
            channel.Export(ExportChain(child)); ExportObject(child, channel);
        }
        foreach (var required in value.Layout.RequiredExports) channel.Export(ExportChain(required));
    }
    public IReadOnlyList<(NetworkGuid Guid, string Path, bool NoLoad)> ExportChain(NetworkGuid guid)
    {
        List<(NetworkGuid, string, bool)> chain = [];
        while (guid.Valid)
        {
            var (path, noLoad) = Guids.Get(guid);
            chain.Add((guid, path, noLoad));
            guid = _outers.GetValueOrDefault(guid);
        }
        return chain;
    }

    public bool HasChanges(NetworkGuid guid)
    {
        var value = Objects[guid];
        return value.Layout.Changed || value.Rpcs.Count != 0 || value.Children.Any(HasChanges);
    }

    internal string? UniqueId => _uniqueId;

    public bool Login(string unique, System.Net.IPAddress remoteAddress, string? requestUrl = null)
    {
        if (_uniqueId != null) return true;
        var resolvedUnique = unique;
        if (_admission != null)
        {
            if (!_admission.TryEnter(unique, requestUrl, remoteAddress, out var accountId, out var issuedUnique, out _))
                throw new InvalidDataException("UDP login has no valid, unused SDK admission or this account is already online.");
            _accountId = accountId;
            resolvedUnique = issuedUnique;
            try
            {
                if (_database != null) Player.LoadAccount(_database, accountId);
            }
            catch
            {
                _admission.Leave(accountId);
                _accountId = null;
                throw;
            }
        }
        _uniqueId = resolvedUnique;
        _remoteAddress = remoteAddress;
        return true;
    }

    internal void AttachMapDelivery(GameSdkMapDelivery? delivery) => _mapDelivery = delivery;
    internal bool PublishMap(GameMapSnapshot snapshot) => _uniqueId != null && _remoteAddress != null
        && _mapDelivery?.Publish(_uniqueId, _remoteAddress, snapshot) == true;

    public PlayerSpawnState? Join()
    {
        if (_uniqueId == null || Player.PawnGuid.Valid) return null;
        return Player.Spawn(_uniqueId);
    }

    public void Dispose()
    {
        try
        {
            // The receive thread checkpoints before releasing the account for a reconnect.
            Player.CheckpointPosition(force: true);
        }
        finally
        {
            if (_accountId is { } id) _admission?.Leave(id);
            _accountId = null;
            _uniqueId = null;
            Objects.Clear();
            Actors.Clear();
        }
    }
}
