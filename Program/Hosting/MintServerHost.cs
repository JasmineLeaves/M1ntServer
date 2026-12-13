using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.Util;

namespace MintServer.Program.Hosting;

internal static class MintServerHost
{
    private static readonly Logger Logger = new("Program");

    public static async Task<int> Run(string[] args, CancellationTokenSource shutdown)
    {
        string? path = null;
        string? characterOverride = null;
        var checkProfile = false;
        string? checkedProfileId = null;
        var symphonic = false;
        var nativeLogin = false;
        var phoneLogin = false;
        string? sdkEnrollmentUserId = null;
        string? sdkEnrollmentIdentity = null;
        string? mapOverride = null;
        double[]? spawnOverride = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--mintserver" or "--eboncore") continue;
            if (args[i] == "--entry-test")
                throw new ArgumentException("--entry-test has been removed; 1.5.14 is now the default protocol (start directly with --native-login).");
            if ((args[i] is "--mintserver-config" or "--eboncore-config") && i + 1 < args.Length)
            {
                path = args[++i];
                continue;
            }
            if (args[i] == "--player-character" && i + 1 < args.Length) { characterOverride = args[++i]; continue; }
            if (args[i] == "--map" && i + 1 < args.Length) { mapOverride = args[++i]; continue; }
            if (args[i] == "--spawn" && i + 3 < args.Length)
            {
                spawnOverride = new double[3];
                for (var axis = 0; axis < 3; axis++)
                {
                    if (!double.TryParse(args[++i], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out spawnOverride[axis]))
                        throw new ArgumentException("--spawn requires x y z coordinates.");
                }
                continue;
            }
            if (args[i] == "--check-profile")
            {
                checkProfile = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    checkedProfileId = args[++i];
                continue;
            }
            if (args[i] == "--symphonic") { symphonic = true; continue; }
            if (args[i] == "--native-login") { nativeLogin = true; continue; }
            if (args[i] == "--phone-login") { nativeLogin = true; phoneLogin = true; continue; }
            if (args[i] == "--enroll-native-account" && i + 1 < args.Length) { sdkEnrollmentUserId = args[++i]; continue; }
            if (args[i] == "--enroll-sdk-identity" && i + 1 < args.Length) { sdkEnrollmentIdentity = args[++i]; continue; }
            throw new ArgumentException($"Unknown or incomplete MintServer argument: {args[i]}");
        }
        Logger.Info("MintServer starting...");
        if (nativeLogin && symphonic)
        {
            throw new ArgumentException("Select either --native-login or --symphonic.");
        }
        if (sdkEnrollmentUserId != null && !nativeLogin)
        {
            throw new ArgumentException("Use --native-login with --enroll-native-account.");
        }
        if (sdkEnrollmentIdentity != null && sdkEnrollmentUserId == null)
        {
            throw new ArgumentException("Use --enroll-native-account with --enroll-sdk-identity.");
        }
        if (checkProfile)
        {
            var requested = MintServerProtocolProfiles.Select(checkedProfileId ??
                (symphonic ? "current" : MintServerConfiguration.DefaultProtocolProfile), nativeLogin);
            Logger.Info($"Protocol profile: {requested.Id}; client version: {requested.ClientVersion}; client SHA-256: {requested.ClientSha256}");
            foreach (var missing in requested.MissingEvidence) Logger.Warn($"Missing evidence: {missing}");
            foreach (var observed in requested.ObservedClasses("HTPlayerCharacter"))
                Logger.Info($"Observed player class: {observed}");
            foreach (var observed in requested.ObservedClasses("WeaponBase"))
                Logger.Info($"Observed weapon class: {observed}");
            Logger.Info(requested.CanStart ? "Profile codecs are available; select an observed character and weapon for startup." : "Profile is incomplete; server was not started.");
            if (requested == MintServerProtocolProfiles.Client1514)
                Logger.Info("1.5.14 已设为默认协议，可直接使用 --native-login 启动（已实机验证进门，完整玩法逐包抓包仍待后续补充）。");
            return requested.CanStart ? 0 : 2;
        }
        var logFile = ServerConsole.EnableFileLogging("Logs");
        Logger.Info($"Log file: {logFile}");
        path ??= MintServerConfiguration.DefaultConfigPath();
        var config = MintServerConfiguration.Load(path);
        // Validate the saved selector before a preset can replace it.
        var configuredProfile = MintServerProtocolProfiles.Select(config.ProtocolProfile);
        configuredProfile.EnsureReady();
        if (symphonic) config.ApplySymphonicPreset();
        if (nativeLogin) config.ApplyNativeLoginPreset();
        if (phoneLogin) config.ApplyPhoneLoginPreset();
        if (characterOverride != null) config.PlayerCharacter = characterOverride;
        if (mapOverride != null) config.Map = mapOverride;
        if (spawnOverride != null) config.SpawnPosition = spawnOverride;
        var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled);
        Logger.Info($"Game profile: Neverness to Everness {profile.ClientVersion}; protocol profile: {profile.Id}");
        Logger.Info($"Configuration loaded: {Path.GetFullPath(path)}");
        if (symphonic)
        {
            Logger.Info($"Symphonic preset: HTTP {config.PatcherAddress}; GameSDK TCP {config.GameSdkAddress}; character {config.PlayerCharacter}");
        }
        if (config.NativeLoginEnabled)
        {
            Logger.Info($"Native local account login enabled; account file: {Path.GetFullPath(config.NativeAccountsPath)}");
        }
        if (config.NativePhoneLoginEnabled)
        {
            Logger.Info($"Local phone password login enabled; auto-registration: {config.NativePhoneAutoRegister}");
        }
        using var runtime = new MintServerRuntime();
        runtime.Start(config, sdkEnrollmentUserId, sdkEnrollmentIdentity);
        Logger.Info($"Server started: {config.UdpAddress} (UDP). Type stop to shut down. Type /help for command usage; player commands require @UID.");
        async Task Monitor()
        {
            try
            {
                while (!shutdown.IsCancellationRequested)
                {
                    runtime.ThrowIfFailed();
                    await Task.Delay(250, shutdown.Token);
                }
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
            catch { shutdown.Cancel(); throw; }
        }
        var monitor = Monitor();
        try
        {
            await runtime.RunConsoleAsync(shutdown);
        }
        finally
        {
            shutdown.Cancel();
            await monitor;
        }
        Logger.Info("Stopping services...");
        return 0;
    }
}
