namespace MintServer.Util;

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Debug
}

public static class ConsoleLogFormatter
{
    public static string Format(DateTime timestamp, string module, LogLevel level, string message, bool color)
    {
        var label = level.ToString().ToUpperInvariant();
        if (!color) return $"[{timestamp:HH:mm:ss}] [{module}] [{label}] {message}";
        var levelColor = level switch
        {
            LogLevel.Info => 96,
            LogLevel.Warn => 93,
            LogLevel.Error => 91,
            LogLevel.Debug => 94,
            _ => 37
        };
        return $"[\u001b[1;38;2;0;175;215m{timestamp:HH:mm:ss}\u001b[0m] " +
            $"[\u001b[37m{module}\u001b[0m] [\u001b[{levelColor}m{label}\u001b[0m] {message}";
    }
}
