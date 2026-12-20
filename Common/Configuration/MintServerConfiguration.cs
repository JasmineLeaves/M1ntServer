using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintServer.Configuration;

public sealed class MintServerConfiguration
{
    public const string SymphonicGameSdkAddress = "127.0.0.1:30031";
    public const string SymphonicPatcherAddress = "127.0.0.1:10001";
    public const string SymphonicPlayerCharacter = "player_033_adler";
    public const string DefaultProtocolProfile = "native-current";
    public const string DefaultPlayerCharacter = "Player_019_Mint";
    public const string DefaultNativeServerListPath = "Config/NativeServerList.json";
    private const string DefaultDatabasePath = "PlayerData/MintServer.sqlite3";

    public string ProtocolProfile { get; set; } = DefaultProtocolProfile;
    public string UdpAddress { get; set; } = "127.0.0.1:30150";
    public string GameSdkAddress { get; set; } = "127.0.0.1:30031";
    public string PatcherAddress { get; set; } = "127.0.0.1:10001";
    public bool ChatSdkEnabled { get; set; } = true;
    public string ChatSdkAddress { get; set; } = "127.0.0.1:30032";
    public string ChatSdkHttpAddress { get; set; } = "127.0.0.1:30033";
    public string AssetsPath { get; set; } = "Resources";
    public string Map { get; set; } = "/Game/Maps/Map_bigworld/XL_map_bigworld_test";
    public double[]? SpawnPosition { get; set; }
    public string GameName { get; set; } = "/Game/Blueprints/GameMode/BP_HTGameMode.BP_HTGameMode_C";
    public string RedirectUrl { get; set; } = " -HybridMode=1";
    public string PlayerCharacter { get; set; } = DefaultPlayerCharacter;
    public bool UnlockAllCharacters { get; set; } = true;
    public bool ShowAllGameUi { get; set; } = true;
    public bool UnlockAllMapRecords { get; set; } = true;
    public bool CombatPracticeEnabled { get; set; }
    public bool ZeroSkillCooldowns { get; set; } = true;
    public bool InfiniteUltimateCharge { get; set; } = true;
    public bool InfiniteStamina { get; set; } = true;
    public string AdvertisedGameAddress { get; set; } = "127.0.0.1:30150";
    public int SessionIdleSeconds { get; set; } = 120;
    public bool NativeLoginEnabled { get; set; }
    public string NativeAccountsPath { get; set; } = "Config/NativeAccounts.json";
    public string NativeServerListPath { get; set; } = DefaultNativeServerListPath;
    // Retained for old configuration files. Local credentials no longer expire.
    public int NativeSessionMinutes { get; set; }
    public bool DatabaseEnabled { get; set; } = true;
    public string DatabasePath { get; set; } = DefaultDatabasePath;
    public string NativeSdkCredentialsPath { get; set; } = "Config/NativeSdkCredentials";
    public bool NativePhoneLoginEnabled { get; set; }
    public bool NativePhoneAutoRegister { get; set; } = true;
    public string NativePhoneAccountsPath { get; set; } = "Config/NativePhoneAccounts.json";
    public bool NativeAccountLoginEnabled { get; set; } = true;
    public bool NativeAccountAutoRegister { get; set; } = true;
    public bool NativeAccountAcceptAnyPassword { get; set; } = true;

    public string AssetDirectory => Path.GetFullPath(
        AssetsPath is "EbonCoreAssets" or "MintServerAssets" ? "Resources" : AssetsPath, AppContext.BaseDirectory);

    [JsonIgnore]
    public string EffectiveDatabasePath => DatabasePath == DefaultDatabasePath && !File.Exists(DatabasePath)
        && File.Exists("PlayerData/EbonCore.sqlite3") ? "PlayerData/EbonCore.sqlite3" : DatabasePath;

    public static string DefaultConfigPath() => File.Exists("Config/MintServer.json") || !File.Exists("Config/EbonCore.json")
        ? "Config/MintServer.json" : "Config/EbonCore.json";
    public static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public void ApplySymphonicPreset()
    {
        ProtocolProfile = "current";
        GameSdkAddress = SymphonicGameSdkAddress;
        PatcherAddress = SymphonicPatcherAddress;
        PlayerCharacter = SymphonicPlayerCharacter;
    }

    public void ApplyNativeLoginPreset()
    {
        ProtocolProfile = DefaultProtocolProfile;
        PlayerCharacter = DefaultPlayerCharacter;
        NativeLoginEnabled = true;
    }

    public void ApplyPhoneLoginPreset()
    {
        ApplyNativeLoginPreset();
        NativePhoneLoginEnabled = true;
        NativePhoneAutoRegister = true;
    }

    public static MintServerConfiguration Load(string path)
    {
        MintServerConfiguration config;
        if (File.Exists(path))
            config = JsonSerializer.Deserialize<MintServerConfiguration>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException($"Empty MintServer configuration: {path}");
        else
        {
            config = new();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, config, JsonOptions);
        }
        config.Validate();
        return config;
    }

    public void Validate()
    {
        foreach (var value in new[] { UdpAddress, GameSdkAddress, PatcherAddress, AdvertisedGameAddress })
            _ = Endpoint(value);
        if (ChatSdkEnabled)
        {
            _ = Endpoint(ChatSdkAddress);
            _ = Endpoint(ChatSdkHttpAddress);
        }
        if (string.IsNullOrWhiteSpace(ProtocolProfile) || string.IsNullOrWhiteSpace(Map) || string.IsNullOrWhiteSpace(PlayerCharacter)
            || string.IsNullOrWhiteSpace(AssetsPath) || SessionIdleSeconds <= 0)
            throw new InvalidDataException("Invalid MintServer gameplay/assets/session configuration.");
        if (SpawnPosition != null && (SpawnPosition.Length != 3 || SpawnPosition.Any(value => !double.IsFinite(value) || Math.Abs(value) > 100_000_000)))
            throw new InvalidDataException("SpawnPosition requires three finite coordinates within the world bounds.");
        if (NativeLoginEnabled && (string.IsNullOrWhiteSpace(NativeAccountsPath) || string.IsNullOrWhiteSpace(NativeServerListPath)
            || string.IsNullOrWhiteSpace(NativeSdkCredentialsPath)
            || NativeSessionMinutes is < 0 or > 1440))
        {
            throw new InvalidDataException("Invalid native login account path or session lifetime.");
        }
        if (NativePhoneLoginEnabled && (!NativeLoginEnabled || string.IsNullOrWhiteSpace(NativePhoneAccountsPath)
            || string.Equals(Path.GetFullPath(NativeAccountsPath), Path.GetFullPath(NativePhoneAccountsPath), StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Phone login requires native authentication and a separate phone account file.");
        }
        if (DatabaseEnabled && string.IsNullOrWhiteSpace(DatabasePath))
        {
            throw new InvalidDataException("SQLite database path must be configured.");
        }
    }

    public static IPEndPoint Endpoint(string address)
    {
        if (!IPEndPoint.TryParse(address, out var endpoint) || endpoint.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || endpoint.Port == 0)
            throw new InvalidDataException($"Expected an IPv4 address and port: {address}");
        return endpoint;
    }
}
