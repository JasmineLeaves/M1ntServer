namespace MintServer.Util;

/// <summary>Shared console logging for the game, SDK and host services.</summary>
public sealed class Logger(string moduleName)
{
    public void Info(string message, Exception? exception = null) => ServerConsole.WriteLog(moduleName, LogLevel.Info, message, exception);
    public void Warn(string message, Exception? exception = null) => ServerConsole.WriteLog(moduleName, LogLevel.Warn, message, exception);
    public void Error(string message, Exception? exception = null) => ServerConsole.WriteLog(moduleName, LogLevel.Error, message, exception);
    public void Debug(string message, Exception? exception = null) => ServerConsole.WriteLog(moduleName, LogLevel.Debug, message, exception);
}
