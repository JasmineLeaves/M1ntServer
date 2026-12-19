using Microsoft.Extensions.Hosting;

namespace MintServer.Program.Hosting;

internal sealed class DelegateHostedService(Action start, Action stop) : IHostedService
{
    private int _started;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        start();
        Interlocked.Exchange(ref _started, 1);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 0) != 0) stop();
        return Task.CompletedTask;
    }
}
