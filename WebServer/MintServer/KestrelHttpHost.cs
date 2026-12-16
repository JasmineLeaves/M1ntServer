using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace MintServer.WebServer.MintServer;

/// <summary>Hosts one Kestrel endpoint on a plain socket, without HTTP.sys URL reservations.</summary>
internal sealed class KestrelHttpHost
{
    private readonly WebApplication _app;

    private KestrelHttpHost(WebApplication app)
    {
        _app = app;
    }

    public static KestrelHttpHost Create(IPEndPoint endpoint, RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls();
        builder.WebHost.ConfigureKestrel(options => options.Listen(endpoint));
        var app = builder.Build();
        ((IApplicationBuilder)app).Run(handler);
        return new KestrelHttpHost(app);
    }

    public void Start() => _app.StartAsync().GetAwaiter().GetResult();

    public void Stop()
    {
        try { _app.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        try { _app.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
    }
}
