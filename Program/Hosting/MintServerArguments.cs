namespace MintServer.Program.Hosting;

internal sealed record MintServerArguments(
    string? ConfigPath,
    string? CharacterOverride,
    bool CheckProfile,
    string? CheckedProfileId,
    bool Symphonic,
    bool NativeLogin,
    bool PhoneLogin,
    string? SdkEnrollmentUserId,
    string? SdkEnrollmentIdentity,
    string? MapOverride,
    double[]? SpawnOverride)
{
    public static MintServerArguments Parse(string[] args)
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
                throw new ArgumentException("--entry-test has been removed; 1.6.5 is now the default protocol (start directly with --native-login).");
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
        return new(path, characterOverride, checkProfile, checkedProfileId, symphonic, nativeLogin,
            phoneLogin, sdkEnrollmentUserId, sdkEnrollmentIdentity, mapOverride, spawnOverride);
    }
}
