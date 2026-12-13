using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.WebServer.MintServer;

namespace MintServer.Tests;

internal static class NativePhoneAccountsTests
{
    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-phone-auth-");
        var missingSso = Path.Combine(directory.FullName, "unused-sso.json");
        var phoneFile = Path.Combine(directory.FullName, "phones.json");
        try
        {
            using var authentication = new NativeAuthentication(missingSso, 60, allowEmptyAccounts: true);
            var phones = new NativePhoneAccounts(authentication, phoneFile, true);
            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(authentication.PublicKey), out _);
            string Encrypt(string password) => Convert.ToBase64String(key.Encrypt(Encoding.UTF8.GetBytes(password), RSAEncryptionPadding.Pkcs1));
            Require(!File.Exists(phoneFile) && !File.Exists(missingSso), "Starting phone mode does not create accounts or touch the SSO file");
            Require(!phones.TryLogin("086", "13000000000", "bad-base64", out _, out _, out _)
                && !File.Exists(phoneFile), "Malformed passwords do not register a phone account");
            Require(phones.TryLogin("086", "13000000000", Encrypt("Local-test-password-123"), out var userId, out var token, out var created)
                && created && authentication.AuthorizesGameSdk(userId.ToString(), token), "First phone password registers and issues a valid local SDK token");
            var original = File.ReadAllBytes(phoneFile);
            var content = Encoding.UTF8.GetString(original);
            Require(!content.Contains("Local-test-password-123", StringComparison.Ordinal) && !content.Contains(token, StringComparison.Ordinal),
                "The account file stores neither plaintext passwords nor SDK tokens");
            Require(!phones.TryLogin("86", "13000000000", Encrypt("wrong-password"), out _, out _, out _)
                && File.ReadAllBytes(phoneFile).AsSpan().SequenceEqual(original), "Wrong password cannot change an existing account");
            Require(phones.TryLogin("86", "13000000000", Encrypt("Local-test-password-123"), out var sameId, out var nextToken, out var recreated)
                && sameId == userId && !recreated && authentication.AuthorizesGameSdk(sameId.ToString(), nextToken)
                && File.ReadAllBytes(phoneFile).AsSpan().SequenceEqual(original), "Normalized country codes reuse the account without rewriting its password");

            using var restarted = new NativeAuthentication(missingSso, 60, allowEmptyAccounts: true);
            var reopened = new NativePhoneAccounts(restarted, phoneFile, true);
            using var nextKey = RSA.Create();
            nextKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(restarted.PublicKey), out _);
            var encrypted = Convert.ToBase64String(nextKey.Encrypt(Encoding.UTF8.GetBytes("Local-test-password-123"), RSAEncryptionPadding.Pkcs1));
            Require(reopened.TryLogin("86", "13000000000", encrypted, out var recoveredId, out var freshToken, out var recoveredCreated)
                && recoveredId == userId && !recoveredCreated && restarted.AuthorizesGameSdk(recoveredId.ToString(), freshToken)
                && !restarted.AuthorizesGameSdk(userId.ToString(), token), "Restart recovers the password hash and user ID but invalidates old tokens");
            var outcomes = new bool[3];
            var parallelPassword = Encrypt("Concurrent-password-123");
            Parallel.For(0, outcomes.Length, index =>
            {
                outcomes[index] = phones.TryLogin("86", "1300000000" + (index + 1), parallelPassword, out _, out _, out _);
            });
            using var snapshot = JsonDocument.Parse(File.ReadAllBytes(phoneFile));
            Require(outcomes.All(value => value) && snapshot.RootElement.GetProperty("accounts").GetArrayLength() == 4,
                "Concurrent different phone registrations keep every account");
            var disabledFile = Path.Combine(directory.FullName, "disabled.json");
            var disabled = new NativePhoneAccounts(authentication, disabledFile, false);
            Require(!disabled.TryLogin("86", "13000000009", Encrypt("Local-test-password-123"), out _, out _, out _) && !File.Exists(disabledFile),
                "Disabling auto-registration rejects unknown phones without creating an account");
            Require(!phones.TryLogin("invalid", "phone", Encrypt("Local-test-password-123"), out _, out _, out _), "Invalid phone identities fail before registration");
            Console.WriteLine("[RESULT] Phone authentication 10 checks passed; synthetic identities only.");
        }
        finally
        {
            // Only files created in this test's freshly allocated directory are removed.
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidDataException(description);
        Console.WriteLine("[PASS] " + description);
    }
}
