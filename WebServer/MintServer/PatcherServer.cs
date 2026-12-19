using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

public sealed class PatcherServer(MintServerConfiguration config, NativeAuthentication? authentication = null,
    NativePhoneAccounts? phoneAccounts = null) : IDisposable
{
    private static readonly Logger Logger = new("MintServerPatcher");
    private readonly HttpListener _listener = new();
    private readonly Channel<HttpListenerContext> _requests = Channel.CreateBounded<HttpListenerContext>(
        new BoundedChannelOptions(128) { SingleReader = false, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false });
    private Task? _worker;
    private volatile bool _stopping;
    private byte[]? _serverList;
    private readonly CancellationTokenSource _stop = new();
    private readonly NativeAuthHttp? _nativeAuth = authentication == null ? null : new(authentication, phoneAccounts);
    private readonly string _root = Path.GetFullPath(Path.Combine(config.AssetDirectory, "patchersdk")) + Path.DirectorySeparatorChar;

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
                // A stock 1.6.5 installation ships a bundled single-server list fallback when the default path is absent.
                // A separately configured template must still be readable.
                var isDefaultNativeFallback = profile == MintServerProtocolProfiles.Client165;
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
        _listener.Prefixes.Add($"http://{MintServerConfiguration.Endpoint(config.PatcherAddress)}/");
        _listener.Start();
        _worker = Run();
    }

    private Task Run()
    {
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 2, 16))
            .Select(_ => DispatchRequests()).ToArray();
        var accept = AcceptRequests();
        return Task.WhenAll(workers.Append(accept));
    }

    private async Task AcceptRequests()
    {
        try
        {
            while (!_stopping)
            {
                var context = await _listener.GetContextAsync();
                try
                {
                    await _requests.Writer.WriteAsync(context, _stop.Token);
                }
                catch
                {
                    context.Response.Close();
                    throw;
                }
            }
        }
        catch (OperationCanceledException) when (_stopping) { }
        catch (Exception exception) when (_stopping && exception is (HttpListenerException or ObjectDisposedException)) { }
        finally
        {
            _requests.Writer.TryComplete();
        }
    }

    private async Task DispatchRequests()
    {
        await foreach (var context in _requests.Reader.ReadAllAsync())
        {
            try
            {
                if (_nativeAuth != null && await _nativeAuth.TryHandleAsync(context, _stop.Token)) continue;
                var path = Uri.UnescapeDataString(context.Request.Url?.AbsolutePath ?? "/");
                var file = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
                if (_serverList != null && IsServerListPath(path))
                {
                    if (context.Request.HttpMethod is not ("GET" or "HEAD"))
                    {
                        context.Response.StatusCode = 405;
                        continue;
                    }
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = _serverList.Length;
                    if (context.Request.HttpMethod == "GET")
                        await context.Response.OutputStream.WriteAsync(_serverList);
                }
                else if (!file.StartsWith(_root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)
                    || HasReparsePoint(file))
                {
                    context.Response.StatusCode = 404;
                    context.Response.ContentType = "text/plain; charset=utf-8";
                    var message = System.Text.Encoding.UTF8.GetBytes("requested asset was not found");
                    context.Response.ContentLength64 = message.Length;
                    if (context.Request.HttpMethod != "HEAD") await context.Response.OutputStream.WriteAsync(message);
                }
                else if (context.Request.HttpMethod is not ("GET" or "HEAD")) context.Response.StatusCode = 405;
                else
                {
                    await using var input = File.OpenRead(file);
                    context.Response.ContentLength64 = input.Length;
                    context.Response.ContentType = Path.GetExtension(file).ToLowerInvariant() switch
                    {
                        ".json" => "application/json", ".jpg" or ".jpeg" => "image/jpeg",
                        ".png" => "image/png", ".html" => "text/html", ".txt" => "text/plain",
                        _ => "application/octet-stream"
                    };
                    if (context.Request.HttpMethod == "GET") await input.CopyToAsync(context.Response.OutputStream);
                }
            }
            catch (OperationCanceledException) when (_stopping)
            {
                // Shutdown cancels pending authentication and response writes before the HTTP workers drain.
            }
            catch (Exception exception) when (exception is IOException or HttpListenerException or ArgumentException or UnauthorizedAccessException)
            {
                Logger.Debug($"Patcher request ended: {exception.Message}");
            }
            finally
            {
                try { context.Response.Close(); }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException) { }
            }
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
        if (_worker?.IsFaulted == true) _worker.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _stop.Cancel();
        _listener.Close();
        try
        {
            _worker?.GetAwaiter().GetResult();
        }
        finally
        {
            _stop.Dispose();
        }
    }
}
