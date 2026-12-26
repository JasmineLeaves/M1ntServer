using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.Util;

namespace MintServer.Program.Hosting;

internal static class MintServerHost
{
    private static readonly Logger Logger = new("Program");

    public static async Task<int> Run(string[] args, CancellationTokenSource shutdown)
    {
        var (path, characterOverride, checkProfile, checkedProfileId, symphonic, nativeLogin, phoneLogin,
            sdkEnrollmentUserId, sdkEnrollmentIdentity, mapOverride, spawnOverride) = MintServerArguments.Parse(args);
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
            if (requested == MintServerProtocolProfiles.Client165)
                Logger.Info("1.6.5 已设为默认协议，可直接使用 --native-login 启动（已核对 1.6.5 SDK 与代码证据，真实客户端实机验收待补）。");
            return requested.CanStart ? 0 : 2;
        }
        var logFile = ServerConsole.EnableFileLogging("Logs");
        Logger.Info("""
            M1ntServer 在 GitHub 完全免费开源，仅供个人学习与技术交流。
            本项目不收取任何费用，也未与任何第三方店铺合作。
            若你是付费获取的，建议尽快联系平台退款，避免不必要的损失。
            项目地址：https://github.com/JasmineLeaves/M1ntServer
            """);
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
