using System.Net;
using System.Security.Cryptography;
using System.Text;
using MintServer.WebServer.MintServer;

namespace MintServer.Tests;

internal static class NativeSdkCredentialsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-sdk-binding-");
        var path = Path.Combine(directory.FullName, "179774990.json");
        const string client = "test-client-build";
        const string id = "179774990";
        var token = new string('a', 64);
        var replacement = new string('b', 64);
        var clock = new Clock();
        try
        {
            var store = new NativeSdkCredentials(directory.FullName, client, 60, clock);
            Require(!store.AuthorizesOrBind(id, token, IPAddress.Loopback) && !File.Exists(path), "No credential is accepted or written without enrollment");
            store.Arm(id);
            Require(!store.AuthorizesOrBind("179774991", token, IPAddress.Loopback)
                && !store.AuthorizesOrBind(id, token, IPAddress.Parse("192.0.2.30"))
                && !store.AuthorizesOrBind(id, "short", IPAddress.Loopback), "Enrollment is restricted to the requested user, loopback and a nonempty token");
            Require(store.AuthorizesOrBind(id, token, IPAddress.Loopback) && File.Exists(path), "The first approved local SDK request creates its credential");
            var bytes = File.ReadAllBytes(path);
            Require(!File.ReadAllText(path).Contains(token, StringComparison.Ordinal), "Credential file contains no plaintext token");
            Require(store.AuthorizesOrBind(id, token, IPAddress.Loopback)
                && !store.AuthorizesOrBind(id, replacement, IPAddress.Loopback)
                && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes), "Completed enrollment cannot silently bind another token");
            var reloaded = new NativeSdkCredentials(directory.FullName, client, 60, clock);
            Require(reloaded.AuthorizesOrBind(id, token, IPAddress.Loopback), "A saved hash can authenticate after restart");
            reloaded.Arm(id);
            Require(reloaded.AuthorizesOrBind(id, replacement, IPAddress.Loopback)
                && !reloaded.AuthorizesOrBind(id, token, IPAddress.Loopback), "Explicit re-enrollment replaces only the selected user's credential");
            clock.Now = clock.Now.AddMinutes(61);
            Require(reloaded.AuthorizesOrBind(id, replacement, IPAddress.Loopback), "Persisted SDK credentials do not expire");
            var expired = new NativeSdkCredentials(directory.FullName, client, 60, clock);
            expired.Arm(id);
            clock.Now = clock.Now.AddMinutes(11);
            Require(!expired.AuthorizesOrBind(id, token, IPAddress.Loopback), "Unused enrollment expires after ten minutes");
            var opaqueIdentity = "synthetic-channel:user-object";
            expired.Arm(id, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(opaqueIdentity))));
            Require(!expired.AuthorizesOrBind("different-channel:user-object", token, IPAddress.Loopback)
                && expired.AuthorizesOrBind(opaqueIdentity, token, IPAddress.Loopback), "Opaque SDK identities bind only by the explicitly selected identity hash");
            var opaqueReloaded = new NativeSdkCredentials(directory.FullName, client, 60, clock);
            Require(opaqueReloaded.AuthorizesOrBind(opaqueIdentity, token, IPAddress.Loopback)
                && !opaqueReloaded.AuthorizesOrBind(id, token, IPAddress.Loopback)
                && !File.ReadAllText(path).Contains(opaqueIdentity, StringComparison.Ordinal), "Saved binding preserves exact SDK identity without storing its plaintext");
            Console.WriteLine("[RESULT] Native SDK binding 11 checks passed; synthetic tokens only.");
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
        Console.WriteLine("[PASS] " + message);
    }
}
