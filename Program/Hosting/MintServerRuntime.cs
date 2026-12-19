using MintServer.Configuration;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.WebServer.MintServer;
using MintServer.Util;
using System.Security.Cryptography;
using System.Text;
using MintServer.Command.Command;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MintServer.Program.Hosting;

/// <summary>Retains Program → GameServer/WebServer/Common assembly ownership.</summary>
internal sealed class MintServerRuntime : IDisposable
{
    private static readonly Logger ResourceLogger = new("Resources");
    private static readonly Logger GameLogger = new("GameServer");
    private static readonly Logger SdkLogger = new("GameSDK");
    private static readonly Logger ChatSdkLogger = new("ChatSDK");
    private static readonly Logger WebLogger = new("WebServer");
    private readonly Stack<IDisposable> _services = new();
    private MintServerUdpServer? _game;
    private GameSdkServer? _sdk;
    private ChatSdkServer? _chatSdk;
    private PatcherServer? _patcher;
    private NativeSdkCredentials? _sdkCredentials;
    private readonly CommandManager _commands = new();
    private MintServerDatabase? _database;
    private GameAssets? _assets;
    private MintServerConfiguration? _config;
    private IHost? _host;

    public void Start(MintServerConfiguration config, string? sdkEnrollmentUserId = null, string? sdkEnrollmentIdentity = null)
    {
        var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled);
        profile.EnsureReady();
        if (!profile.UsesReferenceLayouts)
        {
            var abilities = MintServerLayouts.Create("AbilitySystemComponent", profile)["activatable_abilities"];
            var item = MintServerLayouts.Create("GameplayAbilitySpec", profile);
            if (abilities.Index == 0 || abilities.Kind != "FastArraySerializerClassic<GameplayAbilitySpec>"
                || item.Fields.Count != 7)
                throw new InvalidDataException($"Missing {profile.ClientVersion} initial ability container bindings.");
        }
        ResourceLogger.Info($"Loading game assets from {config.AssetDirectory}");
        var assets = GameAssets.Load(config.AssetDirectory);
        // A large import leaves temporary JSON and index storage in older generations.
        // Reclaim it once, before any listener or player session can be stalled by a full GC.
        if (assets.SourceFormat == "dumper-jsonl" && GC.GetGCMemoryInfo().TotalCommittedBytes >= 256L * 1024 * 1024)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        foreach (var diagnostic in assets.Diagnostics) ResourceLogger.Warn(diagnostic);
        _assets = assets;
        _config = config;
        config.Map = assets.Worlds.Resolve(config.Map).Path;
        config.Validate();
        if (!assets.Characters.ContainsKey(config.PlayerCharacter))
            throw new InvalidDataException($"Unknown MintServer player character: {config.PlayerCharacter}");
        if (!assets.Characters[config.PlayerCharacter].AbilitiesCaptured)
            throw new InvalidDataException($"No captured ability configuration for active character {config.PlayerCharacter}.");
        if (!assets.Characters[config.PlayerCharacter].WeaponAssociationCaptured)
            throw new InvalidDataException($"No captured weapon association for active character {config.PlayerCharacter}.");
        profile.EnsureLayoutClass("HTPlayerCharacter", assets.Characters[config.PlayerCharacter].ReflectedClass);
        if (assets.WeaponFor(config.PlayerCharacter) is { } weapon)
            profile.EnsureLayoutClass("WeaponBase", weapon.ReflectedClass);
        ResourceLogger.Info($"Loaded {assets.Characters.Count} characters, {assets.Weapons.Count} weapon configs, " +
            $"{assets.AvatarIds.Count} avatars and {assets.FunctionIds.Count} function unlocks; map {config.Map}");
        MintServerDatabase? database = null;
        GameAdmission? admission = null;
        if (config.DatabaseEnabled)
        {
            database = new MintServerDatabase(config.EffectiveDatabasePath);
            _database = database;
            _services.Push(database);
            admission = new GameAdmission();
            if (!config.NativeLoginEnabled)
                GameLogger.Info("Sandbox GameSDK sessions use a stable local identity; player progress and position are saved in SQLite.");
        }
        NativeAuthentication? authentication = null;
        NativePhoneAccounts? phoneAccounts = null;
        if (config.NativeLoginEnabled)
        {
            authentication = new NativeAuthentication(Path.GetFullPath(config.NativeAccountsPath), config.NativeSessionMinutes,
                allowEmptyAccounts: config.NativePhoneLoginEnabled || config.NativeAccountLoginEnabled, database: database);
            _services.Push(authentication);
            if (config.NativePhoneLoginEnabled)
            {
                phoneAccounts = new NativePhoneAccounts(authentication, config.NativePhoneAccountsPath, config.NativePhoneAutoRegister, database);
            }
            _sdkCredentials = new NativeSdkCredentials(config.NativeSdkCredentialsPath,
                profile.ClientSha256 ?? throw new InvalidDataException("Missing native client build identity."), config.NativeSessionMinutes, database: database);
            if (sdkEnrollmentUserId != null)
            {
                var identityHash = sdkEnrollmentIdentity == null ? null
                    : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sdkEnrollmentIdentity)));
                _sdkCredentials.Arm(sdkEnrollmentUserId, identityHash);
            }
        }
        var mapDelivery = new GameSdkMapDelivery();
        var services = new ServiceCollection();
        services.AddSingleton(config);
        services.AddSingleton(assets);
        services.AddSingleton(mapDelivery);
        services.AddSingleton<CommandManager>(_commands);
        if (database != null)
        {
            services.AddSingleton(database);
            services.AddSingleton<IPlayerStore>(database);
            services.AddSingleton<IAccountStore>(database);
            services.AddSingleton<ISocialStore>(database);
            services.AddSingleton<ISdkCredentialStore>(database);
        }
        if (admission != null) services.AddSingleton(admission);
        if (authentication != null) services.AddSingleton(authentication);
        if (phoneAccounts != null) services.AddSingleton(phoneAccounts);
        if (_sdkCredentials != null) services.AddSingleton(_sdkCredentials);

        _game = new MintServerUdpServer(config, assets, database, admission, mapDelivery);
        services.AddSingleton(_game);
        services.AddSingleton<IHostedService>(sp => new DelegateHostedService(
            () =>
            {
                _game!.Start();
                GameLogger.Info($"Game server listening on {config.UdpAddress} (UDP)");
            },
            () => _game!.Dispose()));

        _sdk = new GameSdkServer(config, authentication, _sdkCredentials, database, admission,
            mapDelivery, playerStore: database);
        services.AddSingleton(_sdk);
        services.AddSingleton<IHostedService>(sp => new DelegateHostedService(
            () =>
            {
                _sdk!.Start();
                SdkLogger.Info($"GameSDK server listening on {config.GameSdkAddress} (TCP)");
            },
            () => _sdk!.Dispose()));

        if (config.ChatSdkEnabled)
        {
            _chatSdk = new ChatSdkServer(config, authentication, database);
            services.AddSingleton(_chatSdk);
            services.AddSingleton<IHostedService>(sp => new DelegateHostedService(
                () =>
                {
                    _chatSdk!.Start();
                    ChatSdkLogger.Info($"ChatSDK server listening on {config.ChatSdkAddress} (TCP) and http://{config.ChatSdkHttpAddress}/ (HTTP)");
                },
                () => _chatSdk!.Dispose()));
        }

        _patcher = new PatcherServer(config, authentication, phoneAccounts);
        services.AddSingleton(_patcher);
        services.AddSingleton<IHostedService>(sp => new DelegateHostedService(
            () =>
            {
                _patcher!.Start();
                WebLogger.Info($"HTTP server listening on http://{config.PatcherAddress}/");
            },
            () => _patcher!.Dispose()));

        _host = new HostBuilder().ConfigureServices(collection =>
        {
            foreach (var service in services) collection.Add(service);
        }).Build();
        _host.StartAsync().GetAwaiter().GetResult();
    }

    public void ArmSdkCredential(string userId, string identitySha256)
    {
        if (_sdkCredentials == null) throw new InvalidOperationException("Native SDK credential binding is not enabled.");
        _sdkCredentials.Arm(userId, identitySha256);
    }

    public Task RunConsoleAsync(CancellationTokenSource shutdown)
    {
        var game = _game ?? throw new InvalidOperationException("Game server has not started.");
        var config = _config ?? throw new InvalidOperationException("Server configuration is unavailable.");
        var assets = _assets ?? throw new InvalidOperationException("Server assets are unavailable.");
        return _commands.RunConsoleAsync(arg => game.ExecuteCommandAsync(sessions => _commands.Execute(arg,
            new CommandContext(config, assets, _database, sessions, shutdown.Cancel, ArmSdkCredential))),
            shutdown.Token, new ConsoleCommandSender(new Logger("Command")));
    }

    public void ThrowIfFailed()
    {
        _game?.ThrowIfFailed(); _sdk?.ThrowIfFailed(); _patcher?.ThrowIfFailed();
    }

    public void Dispose()
    {
        List<Exception> errors = [];
        if (_host != null)
        {
            try { _host.StopAsync().GetAwaiter().GetResult(); }
            catch (Exception exception) { errors.Add(exception); }
            try { _host.Dispose(); }
            catch (Exception exception) { errors.Add(exception); }
            _host = null;
        }
        while (_services.TryPop(out var service))
            try { service.Dispose(); } catch (Exception exception) { errors.Add(exception); }
        if (errors.Count > 0) throw new AggregateException("MintServer service shutdown failed.", errors);
    }
}
