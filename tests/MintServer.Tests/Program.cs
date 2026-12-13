using MintServer.Tests;

try
{
    if (args.Length is 1 or 2 && args[0] == "--character-switch")
    {
        CharacterSwitchTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
        return 0;
    }
    if (args.Length == 1 && args[0] == "--character-page")
    {
        CharacterPageTests.Run();
        return 0;
    }
    if (args.Length == 0)
    {
        CharacterPageTests.Run();
    }
    if (args.Length == 1 && args[0] == "--character-cultivation")
    {
        CharacterCultivationTests.Run();
        return 0;
    }
    if (args.Length == 2 && args[0] == "--mintserver-vectors")
    {
        MintServerVectorTests.Run(Path.GetFullPath(args[1]));
        return 0;
    }
    if (args.Length == 1 && args[0] == "--mail")
    {
        MailTests.Run();
        return 0;
    }
    if (args.Length == 1 && args[0] == "--activities")
    {
        ActivityTests.Run();
        return 0;
    }
    if (args.Length == 1 && args[0] == "--map-interaction")
    {
        MapInteractionTests.Run();
        return 0;
    }
    if (args.Length == 1 && args[0] == "--character-attributes")
    {
        CharacterAttributeTests.Run();
        return 0;
    }
    if (args.Length == 1 && args[0] == "--combat")
    {
        CombatTests.Run();
        return 0;
    }
    if (args.Length == 2 && args[0] == "--inspect-dumper")
    {
        DumperAssetsTests.InspectActual(Path.GetFullPath(args[1]));
        return 0;
    }
    if (args.Length == 1 && args[0] == "--dumper-assets")
    {
        DumperAssetsTests.Run();
        return 0;
    }
    if (args.Length == 1 && args[0] == "--gacha")
    {
        GachaAndSupplementTests.Run();
        return 0;
    }
    if (args.Any(argument => argument is not ("--mintserver" or "--mintserver-vectors" or "--current-client" or "--symphonic" or "--native-login" or "--client-version" or "--phone-login" or "--database" or "--map-teleport" or "--map-movement" or "--social" or "--console-commands" or "--character-actions" or "--position-persistence" or "--character-switch-persistence" or "--formations" or "--gacha")))
        throw new ArgumentException("Supported test arguments: --mintserver, --mintserver-vectors, --current-client, --symphonic, --native-login, --client-version, --phone-login, --database, --map-teleport, --map-movement, --social, --console-commands, --character-actions, --position-persistence, --character-switch-persistence, --formations, --gacha. No arguments runs all suites.");
    if (args.Length == 0) { CharacterSwitchTests.Run(); ActivityTests.Run(); DumperAssetsTests.Run(); CombatTests.Run(); CharacterAttributeTests.Run(); CharacterCultivationTests.Run(); MapInteractionTests.Run(); MailTests.Run(); }
    if (args.Length == 0 || args.Contains("--gacha", StringComparer.Ordinal)) GachaAndSupplementTests.Run();
    if (args.Length == 0 || args.Contains("--character-actions", StringComparer.Ordinal)) CharacterActionTests.Run();
    if (args.Length == 0 || args.Contains("--console-commands", StringComparer.Ordinal)) ConsoleCommandTests.Run();
    if (args.Length == 0 || args.Contains("--social", StringComparer.Ordinal)) SocialTests.Run();
    if (args.Length == 0 || args.Contains("--map-teleport", StringComparer.Ordinal)) MapTeleportTests.Run();
    if (args.Length == 0 || args.Contains("--map-movement", StringComparer.Ordinal)) MapMovementTests.Run();
    if (args.Length == 0 || args.Contains("--position-persistence", StringComparer.Ordinal)) PositionPersistenceTests.Run();
    if (args.Length == 0 || args.Contains("--character-switch-persistence", StringComparer.Ordinal)) CharacterSwitchPersistenceTests.Run();
    if (args.Length == 0 || args.Contains("--formations", StringComparer.Ordinal)) CharacterFormationTests.Run();
    if (args.Length == 0 || args.Contains("--mintserver", StringComparer.Ordinal)) MintServerTests.Run();
    if (args.Length == 0 || args.Contains("--mintserver-vectors", StringComparer.Ordinal)) MintServerVectorTests.Run();
    if (args.Length == 0 || args.Contains("--current-client", StringComparer.Ordinal)) CurrentClientTests.Run();
    if (args.Length == 0 || args.Contains("--client-version", StringComparer.Ordinal)) ClientVersionTests.Run();
    if (args.Length == 0 || args.Contains("--symphonic", StringComparer.Ordinal)) SymphonicTests.Run();
    if (args.Length == 0 || args.Contains("--native-login", StringComparer.Ordinal)) NativeAuthenticationTests.Run();
    if (args.Length == 0 || args.Contains("--phone-login", StringComparer.Ordinal)) NativePhoneAccountsTests.Run();
    if (args.Length == 0 || args.Contains("--native-login", StringComparer.Ordinal)) NativeSdkCredentialsTests.Run();
    if (args.Length == 0 || args.Contains("--database", StringComparer.Ordinal)) DatabaseTests.Run();
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}
