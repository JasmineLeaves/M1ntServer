using System.Runtime.InteropServices;
using MintServer.Program.Hosting;
using MintServer.Util;

namespace MintServer.Program.Program;

public static class EntryPoint
{
    private static readonly Logger Logger = new("Program");

    public static async Task<int> Main(string[] args)
    {
        ServerConsole.Initialize();
        using var shutdown = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };
        Console.CancelKeyPress += cancel;
        using var termination = OperatingSystem.IsWindows() ? null :
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                shutdown.Cancel();
            });

        try
        {
            return await MintServerHost.Run(args, shutdown);
        }
        catch (Exception exception)
        {
            Logger.Error("Server failed", exception);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            ServerConsole.CloseFileLogging();
        }
    }
}
