using MintServer.Configuration;
using MintServer.NteProtocol;

namespace MintServer.Tests;

internal static class SymphonicTests
{
    public static void Run()
    {
        var config = new MintServerConfiguration
        {
            UdpAddress = "127.0.0.1:45210",
            AdvertisedGameAddress = "192.0.2.10:45210",
            GameSdkAddress = "127.0.0.1:45211",
            PatcherAddress = "127.0.0.1:45212",
            AssetsPath = "custom-assets",
            SessionIdleSeconds = 42
        };
        config.ApplySymphonicPreset();
        config.Validate();
        var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile);
        profile.EnsureReady();
        if (profile != MintServerProtocolProfiles.CurrentClient || profile.NetworkVersion != 0
            || config.GameSdkAddress != "127.0.0.1:30031" || config.PatcherAddress != "127.0.0.1:10001"
            || config.PlayerCharacter != "player_033_adler"
            || config.UdpAddress != "127.0.0.1:45210" || config.AdvertisedGameAddress != "192.0.2.10:45210"
            || config.AssetsPath != "custom-assets" || config.SessionIdleSeconds != 42)
        {
            throw new InvalidOperationException("Symphonic preset changed the UDP/assets configuration or selected an incompatible build.");
        }
        Console.WriteLine("[PASS] Symphonic preset selects the patch endpoints and current build while retaining UDP/assets settings");
    }
}
