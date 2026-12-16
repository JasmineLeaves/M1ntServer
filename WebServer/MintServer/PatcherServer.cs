using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

public sealed class PatcherServer(MintServerConfiguration config, NativeAuthentication? authentication = null,
    NativePhoneAccounts? phoneAccounts = null) : IDisposable
{
    private static readonly Logger Logger = new("MintServerPatcher");
    private readonly NativeAuthHttp? _nativeAuth = authentication == null ? null : new(authentication, phoneAccounts);
    private readonly string _root = Path.GetFullPath(Path.Combine(config.AssetDirectory, "patchersdk")) + Path.DirectorySeparatorChar;
    private readonly CancellationTokenSource _stop = new();
    private KestrelHttpHost? _http;
    private volatile bool _stopping;
    private byte[]? _serverList;

    public void Start()
    {
        if (config.NativeLoginEnabled && authentication == null)
        {
            throw new InvalidDataException("Native HTTP login requires the shared local authentication service.");
        }
        if (config.NativePhoneLoginEnabled && phoneAccounts == null)
        {
            throw new InvalidDataException("Phone HTTP login requires the local phone account service.");
        }
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException(_root);
        var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled);
        if (!profile.UsesReferenceLayouts)
        {
            var path = Path.Combine(_root, "serverlist_hhtest.json");
            if (config.NativeLoginEnabled)
            {
                var nativePath = Path.GetFullPath(config.NativeServerListPath);
                // A stock 1.5.14 installation ships a bundled single-server list fallback when the default path is absent.
                // A separately configured template must still be readable.
                var isDefaultNativeFallback = profile == MintServerProtocolProfiles.Client1514;
                if (!isDefaultNativeFallback || File.Exists(nativePath) ||
                    !string.Equals(nativePath, Path.GetFullPath(MintServerConfiguration.DefaultNativeServerListPath), StringComparison.OrdinalIgnoreCase))
                    path = nativePath;
            }
            var list = JsonNode.Parse(File.ReadAllBytes(path)) as JsonArray;
            if (list is not { Count: 1 } || list[0] is not JsonObject server)
            {
                throw new InvalidDataException("Expected one server in the patcher server-list template.");
            }
            var endpoint = MintServerConfiguration.Endpoint(config.GameSdkAddress);
            server["IP"] = endpoint.Address.ToString();
            server["Port"] = endpoint.Port;
            server["SessionName"] = "MintServer";
            _serverList = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(list);
        }
        _http = KestrelHttpHost.Create(MintServerConfiguration.Endpoint(config.PatcherAddress), HandleAsync);
        _http.Start();
    }

    private async Task HandleAsync(HttpContext context)
    {
        try
        {
            if (_nativeAuth != null && await _nativeAuth.TryHandleAsync(context, _stop.Token))
            {
                return;
            }
            var path = Uri.UnescapeDataString(context.Request.Path.Value ?? "/");
            var method = context.Request.Method;
            if (_serverList != null && IsServerListPath(path))
            {
                if (method is not ("GET" or "HEAD"))
                {
                    context.Response.StatusCode = 405;
                    return;
                }
                context.Response.ContentType = "application/json";
                context.Response.ContentLength = _serverList.Length;
                if (method == "GET")
                {
                    await context.Response.Body.WriteAsync(_serverList, context.RequestAborted);
                }
                return;
            }
            var file = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
            if (!file.StartsWith(_root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)
                || HasReparsePoint(file))
            {
                context.Response.StatusCode = 404;
                context.Response.ContentType = "text/plain; charset=utf-8";
                var message = System.Text.Encoding.UTF8.GetBytes("requested asset was not found");
                context.Response.ContentLength = message.Length;
                if (method != "HEAD") await context.Response.Body.WriteAsync(message, context.RequestAborted);
            }
            else if (method is not ("GET" or "HEAD")) context.Response.StatusCode = 405;
            else
            {
                await using var input = File.OpenRead(file);
                context.Response.ContentLength = input.Length;
                context.Response.ContentType = Path.GetExtension(file).ToLowerInvariant() switch
                {
                    ".json" => "application/json", ".jpg" or ".jpeg" => "image/jpeg",
                    ".png" => "image/png", ".html" => "text/html", ".txt" => "text/plain",
                    _ => "application/octet-stream"
                };
                if (method == "GET") await input.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (_stopping || context.RequestAborted.IsCancellationRequested)
        {
            // Shutdown or client disconnect cancels a pending request.
        }
        catch (Exception exception) when (exception is IOException or BadHttpRequestException or ArgumentException or UnauthorizedAccessException)
        {
            Logger.Debug($"Patcher request ended: {exception.Message}");
        }
    }

    private static bool IsServerListPath(string path) =>
        path is "/serverlist_hhtest.json"
            or "/clientRes/CCB1-ServerList/serverlist_hhtest.json"
            or "/clientRes/OBServerList/YHob.json";

    private bool HasReparsePoint(string file)
    {
        for (var current = new FileInfo(file) as FileSystemInfo; current != null; current = (current as DirectoryInfo)?.Parent ?? (current as FileInfo)?.Directory)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            if (string.Equals(current.FullName.TrimEnd(Path.DirectorySeparatorChar), _root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    public void ThrowIfFailed()
    {
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _stop.Cancel();
        _http?.Stop();
        _stop.Dispose();
    }
}
