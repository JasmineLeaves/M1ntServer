using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.WebServer.MintServer;

namespace MintServer.Tests;

internal static class NativeAuthenticationTests
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-11-15T00:00:00Z", CultureInfo.InvariantCulture);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-native-auth-");
        var accountFile = Path.Combine(directory.FullName, "accounts.json");
        var invalidFile = Path.Combine(directory.FullName, "invalid.json");
        try
        {
            // SHA-256 PBKDF2 fixture independently computed by Python hashlib:
            // password UTF-8, salt bytes 0..15, 100000 iterations, 32-byte output.
            var entry = new
            {
                username = "native-test", userId = 10001L,
                salt = Convert.ToBase64String(Enumerable.Range(0, 16).Select(value => (byte)value).ToArray()),
                passwordHash = "YeuJnAx6bpJH/W5kUN4S00FG/XbHMk3Z150SL9EJvVY=", iterations = 100000
            };
            File.WriteAllBytes(accountFile, JsonSerializer.SerializeToUtf8Bytes(new { format = "eboncore-native-accounts-v1", accounts = new[] { entry } }));
            var original = File.ReadAllBytes(accountFile);
            var clock = new TestClock();
            using var authentication = new NativeAuthentication(accountFile, 1, clock);
            using var publicKey = RSA.Create();
            publicKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(authentication.PublicKey), out _);
            string Encrypt(string password, RSAEncryptionPadding? padding = null) => Convert.ToBase64String(
                publicKey.Encrypt(Encoding.UTF8.GetBytes(password), padding ?? RSAEncryptionPadding.Pkcs1));

            Require(authentication.TryPasswordLogin("native-test", Encrypt("native-test-password"), out var userId, out var code)
                && userId == 10001 && code.Length == 64, "Native UTF-8 / SPKI / PKCS#1 v1.5 / Base64 password contract");
            Require(!authentication.TryPasswordLogin("native-test", Encrypt("wrong"), out _, out _)
                && !authentication.TryPasswordLogin("missing", Encrypt("native-test-password"), out _, out _)
                && !authentication.TryPasswordLogin("native-test", "not Base64", out _, out _)
                && !authentication.TryPasswordLogin("native-test", Encrypt("native-test-password", RSAEncryptionPadding.OaepSHA256), out _, out _),
                "Wrong accounts, passwords, encodings and padding are rejected");
            Require(!authentication.AuthorizesGameSdk("10001", code)
                && !authentication.TryRedeemAuthorizationCode("10002", code, out _)
                && !authentication.TryRedeemAuthorizationCode("10001", "wrong-code", out _),
                "SSO authorization codes are distinct from SDK tokens and bound to the local user");
            Require(authentication.TryRedeemAuthorizationCode("10001", code, out var token)
                && authentication.AuthorizesGameSdk("10001", token)
                && !authentication.TryRedeemAuthorizationCode("10001", code, out _)
                && !authentication.AuthorizesGameSdk("10002", token)
                && !authentication.AuthorizesGameSdk("10001", "wrong-token"),
                "Single-use code exchange and user-bound token validation");
            var replacementToken = "";
            Require(authentication.TryPasswordLogin("native-test", Encrypt("native-test-password"), out _, out var replacementCode)
                && authentication.TryRedeemAuthorizationCode("10001", replacementCode, out replacementToken)
                && !authentication.AuthorizesGameSdk("10001", token)
                && authentication.AuthorizesGameSdk("10001", replacementToken),
                "A new SDK token replaces the previous local session");
            clock.Now = clock.Now.AddMinutes(2);
            Require(authentication.AuthorizesGameSdk("10001", replacementToken), "Local SDK tokens remain valid past the legacy session lifetime");
            Require(authentication.TryPasswordLogin("native-test", Encrypt("native-test-password"), out _, out var expiredCode), "Local login can issue another authorization code");
            clock.Now = clock.Now.AddMinutes(6);
            Require(!authentication.TryRedeemAuthorizationCode("10001", expiredCode, out _), "Unredeemed authorization codes expire");
            Require(File.ReadAllBytes(accountFile).AsSpan().SequenceEqual(original), "Authentication leaves the account file unchanged");

            File.WriteAllBytes(invalidFile, JsonSerializer.SerializeToUtf8Bytes(new { format = "eboncore-native-accounts-v1", accounts = new[] { entry, entry } }));
            var rejected = false;
            try
            {
                using var invalid = new NativeAuthentication(invalidFile, 1);
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Require(rejected, "Duplicate account identities fail startup");
            var configuration = new MintServerConfiguration
            {
                UdpAddress = "127.0.0.1:45210", GameSdkAddress = "127.0.0.1:45211", PatcherAddress = "127.0.0.1:45212"
            };
            configuration.ApplyNativeLoginPreset();
            Require(configuration.NativeLoginEnabled && configuration.ProtocolProfile == "native-current"
                && configuration.PlayerCharacter == MintServerConfiguration.DefaultPlayerCharacter && configuration.PatcherAddress == "127.0.0.1:45212"
                && configuration.GameSdkAddress == "127.0.0.1:45211" && configuration.UdpAddress == "127.0.0.1:45210",
                "Native login preset selects the current client without replacing configured listener ports");
            VerifyConcurrentPatcherRequests();            Console.WriteLine("[RESULT] Native authentication 11 checks passed; synthetic credentials only.");
        }
        finally
        {
            File.Delete(accountFile);
            File.Delete(invalidFile);
            directory.Delete();
        }
    }

    private static void VerifyConcurrentPatcherRequests()
    {
        using var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        var config = new MintServerConfiguration
        {
            ProtocolProfile = "current",
            PatcherAddress = $"127.0.0.1:{port}",
            AssetsPath = TestAssets.Directory
        };
        using var server = new PatcherServer(config);
        server.Start();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var uri = $"http://127.0.0.1:{port}/config/OB/obaccount_list";
        var requests = Enumerable.Range(0, 32).Select(async _ =>
        {
            using var response = await client.GetAsync(uri);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync();
        }).ToArray();
        Task.WhenAll(requests).GetAwaiter().GetResult();
        var results = requests.Select(request => request.Result).ToArray();
        if (results.Any(result => result.Length == 0 || !result.AsSpan().SequenceEqual(results[0])))
            throw new InvalidDataException("Concurrent PatcherServer static requests returned inconsistent content.");
        Console.WriteLine("[PASS] Patcher HTTP bounded concurrent workers serve parallel static requests and shut down cleanly");
    }
    private static void Require(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidDataException(description);
        }
        Console.WriteLine("[PASS] " + description);
    }
}
