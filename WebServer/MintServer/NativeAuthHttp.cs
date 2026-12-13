using System.Net;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

/// <summary>Adapters for native account HTTP contracts recovered from the supplied client.</summary>
public sealed class NativeAuthHttp(NativeAuthentication authentication, NativePhoneAccounts? phoneAccounts = null)
{
    private const int MaximumBodyBytes = 65536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Logger PhoneLogger = new("NativePhoneAuth");

    public async Task<bool> TryHandleAsync(HttpListenerContext context, CancellationToken stopping)
    {
        var path = context.Request.Url?.AbsolutePath;
        var phonePath = path is "/c/api/config/getV2" or "/c/api/phone/password/exist" or "/c/api/phone/login/password";
        if (path is not ("/sso/api/getLoginData" or "/sso/api/login" or "/openApi/third/pwNativeLogin")
            && !(phonePath && phoneAccounts != null))
        {
            return false;
        }
        if (context.Request.HttpMethod != "POST")
        {
            await Error(context, 405, "POST is required.", stopping);
            return true;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Dictionary<string, string> fields;
        try
        {
            fields = await ReadFields(context.Request, timeout.Token);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            await Error(context, 408, "Request body timed out.", stopping);
            return true;
        }
        catch (InvalidDataException)
        {
            await Error(context, 400, "Invalid native authentication request.", stopping);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or UriFormatException)
        {
            await Error(context, 400, "Invalid native authentication request encoding.", stopping);
            return true;
        }
        if (phonePath && phoneAccounts != null)
        {
            await HandlePhone(context, path, fields, phoneAccounts, stopping);
            return true;
        }
        if (path == "/openApi/third/pwNativeLogin")
        {
            if (!fields.TryGetValue("thirdId", out var identity) || !fields.TryGetValue("code", out var authorizationCode)
                || !authentication.TryRedeemAuthorizationCode(identity, authorizationCode, out var token))
            {
                await Reply(context, new { code = 1, message = "Local authorization code is invalid or expired." }, stopping);
                return true;
            }
            // Successful redemption binds identity to a canonical numeric ID loaded from the local account file.
            var localUserId = long.Parse(identity, CultureInfo.InvariantCulture);
            await Reply(context, new { code = 0, message = "", result = new { userId = localUserId, token } }, stopping);
            return true;
        }
        if (!fields.TryGetValue("username", out var username) || string.IsNullOrWhiteSpace(username)
            || !fields.TryGetValue("service", out var service) || service != "passport")
        {
            await Error(context, 400, "Username and passport service are required.", stopping);
            return true;
        }
        if (path == "/sso/api/getLoginData")
        {
            await Reply(context, new { code = 0, message = "", result = new { publicKey = authentication.PublicKey } }, stopping);
            return true;
        }
        if (!fields.TryGetValue("password", out var password)
            || !authentication.TryPasswordLogin(username, password, out var userId, out var passwordAuthorizationCode))
        {
            await Reply(context, new { code = 1, message = "Local account or password is invalid." }, stopping);
            return true;
        }
        // The native callback reads userId as a JSON Double before converting to Int64.
        await Reply(context, new { code = 0, message = "", result = new { userId, authCode = passwordAuthorizationCode } }, stopping);
        return true;
    }

    private async Task HandlePhone(HttpListenerContext context, string? path, Dictionary<string, string> fields,
        NativePhoneAccounts accounts, CancellationToken stopping)
    {
        if (path == "/c/api/config/getV2")
        {
            await Reply(context, new { code = 0, message = "", result = new
            {
                loginTypes = new[] { 7 }, clientPublicKey = authentication.PublicKey
            } }, stopping);
            PhoneLogger.Info("Local phone SDK configuration served.");
            return;
        }
        if (path == "/c/api/phone/password/exist")
        {
            // These two values stay AES/Base64 opaque on the wire. No private AppKey is needed:
            // local auto-registration mode offers the password page to any well-formed query.
            if (!fields.TryGetValue("countryCode", out var encryptedCountry) || !IsOpaquePhoneQuery(encryptedCountry)
                || !fields.TryGetValue("phoneNumber", out var encryptedPhone) || !IsOpaquePhoneQuery(encryptedPhone))
            {
                await Error(context, 400, "Invalid encoded phone query.", stopping);
                return;
            }
            await Reply(context, new { code = 0, message = "", result = new { exist = 1 } }, stopping);
            PhoneLogger.Info("Local password page requested; no account created by the query.");
            return;
        }
        if (!fields.TryGetValue("countryCode", out var country) || !fields.TryGetValue("phoneNumber", out var phone)
            || !fields.TryGetValue("password", out var password))
        {
            await Error(context, 400, "Phone number, country code and encrypted password are required.", stopping);
            return;
        }
        try
        {
            if (!accounts.TryLogin(country, phone, password, out var userId, out var token, out var created))
            {
                await Reply(context, new { code = 1, message = "Local phone account or password is invalid." }, stopping);
                PhoneLogger.Info("Local phone password login rejected.");
                return;
            }
            // The Global result model reads uid, not the separate Passport userId/authCode contract.
            await Reply(context, new { code = 0, message = "", result = new
            {
                uid = userId.ToString(CultureInfo.InvariantCulture), token, loginType = 7,
                username = Uri.EscapeDataString(phone.Trim()), isNewCreate = created ? 1 : 0,
                avatar = "", thirdUsers = Array.Empty<object>(), phoneNumber = phone.Trim(), needSetPassword = 0
            } }, stopping);
            PhoneLogger.Info($"Local phone password login succeeded; new account: {created}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            await Error(context, 500, "Local phone account storage could not be updated safely.", stopping);
        }
    }

    private static bool IsOpaquePhoneQuery(string value)
    {
        if (value.Length is < 24 or > 4096) return false;
        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length is >= 16 and <= 2048 && bytes.Length % 16 == 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static async Task<Dictionary<string, string>> ReadFields(HttpListenerRequest request, CancellationToken cancellation)
    {
        if (request.ContentLength64 > MaximumBodyBytes)
        {
            throw new InvalidDataException("Native authentication body exceeds its limit.");
        }
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await request.InputStream.ReadAsync(buffer, cancellation);
            if (read == 0)
            {
                break;
            }
            if (body.Length > MaximumBodyBytes - read)
            {
                throw new InvalidDataException("Native authentication body exceeds its limit.");
            }
            body.Write(buffer, 0, read);
        }
        var text = StrictUtf8.GetString(body.ToArray());
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var mediaType = request.ContentType?.Split(';')[0].Trim();
        if (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Expected a JSON object.");
            }
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString() ?? "",
                    JsonValueKind.Number => property.Value.GetRawText(),
                    _ => throw new InvalidDataException("Expected string or numeric request fields.")
                };
                AddField(fields, property.Name, value);
            }
        }
        else if (string.Equals(mediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = part.IndexOf('=');
                if (separator < 1)
                {
                    throw new InvalidDataException("Expected form key=value pairs.");
                }
                var key = Uri.UnescapeDataString(part[..separator].Replace('+', ' '));
                var value = Uri.UnescapeDataString(part[(separator + 1)..].Replace('+', ' '));
                AddField(fields, key, value);
            }
        }
        else
        {
            throw new InvalidDataException("Unsupported native authentication content type.");
        }
        return fields;
    }

    private static void AddField(Dictionary<string, string> fields, string key, string value)
    {
        if (key.Length is < 1 or > 128 || value.Length > 16384 || fields.Count >= 64 || !fields.TryAdd(key, value))
        {
            throw new InvalidDataException("Invalid or duplicated native authentication fields.");
        }
    }

    private static async Task Error(HttpListenerContext context, int status, string message, CancellationToken stopping)
    {
        context.Response.StatusCode = status;
        await Reply(context, new { code = 1, message }, stopping);
    }

    private static async Task Reply(HttpListenerContext context, object payload, CancellationToken stopping)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes, stopping);
    }
}
