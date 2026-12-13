using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MintServer.Util;

/// <summary>Serializes log output and interactive command editing on one console.</summary>
public static class ServerConsole
{
    private static readonly object Sync = new();
    private static readonly StringBuilder Input = new();
    private static readonly List<string> History = [];
    private static bool _interactive;
    private static bool _color;
    private static bool _promptVisible;
    private static int _cursor;
    private static int _historyIndex;
    private static StreamWriter? _fileWriter;
    private static string? _logFilePath;

    public static string? LogFilePath { get { lock (Sync) return _logFilePath; } }

    public static string EnableFileLogging(string directory = "Logs")
    {
        lock (Sync)
        {
            CloseFileLoggingLocked();
            var fullDirectory = Path.GetFullPath(directory);
            Directory.CreateDirectory(fullDirectory);
            var fileName = $"mintserver-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log";
            var fullPath = Path.Combine(fullDirectory, fileName);
            var stream = new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            _fileWriter = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            _logFilePath = fullPath;
            return fullPath;
        }
    }

    public static void CloseFileLogging()
    {
        lock (Sync) CloseFileLoggingLocked();
    }

    private static void CloseFileLoggingLocked()
    {
        if (_fileWriter != null)
        {
            try { _fileWriter.Dispose(); } catch (IOException) { }
            _fileWriter = null;
        }
        _logFilePath = null;
    }

    public static void Initialize()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        _interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected;
        _color = !Console.IsOutputRedirected && EnableAnsi();
        if (OperatingSystem.IsWindows() && _interactive) Console.Title = "MintServer Server";
    }

    public static void WriteLog(string module, LogLevel level, string message, Exception? exception = null)
    {
        lock (Sync)
        {
            if (_promptVisible) ClearPrompt();
            var timestamp = DateTime.Now;
            foreach (var line in message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                Console.WriteLine(ConsoleLogFormatter.Format(timestamp, module, level, line, _color));
                WriteFileLine(timestamp, module, level, line);
            }
            if (exception != null)
            {
                foreach (var line in exception.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                {
                    Console.WriteLine(ConsoleLogFormatter.Format(timestamp, module, level, line, _color));
                    WriteFileLine(timestamp, module, level, line);
                }
            }
            if (_promptVisible) DrawPrompt();
        }
    }

    private static void WriteFileLine(DateTime timestamp, string module, LogLevel level, string line)
    {
        if (_fileWriter == null) return;
        try
        {
            _fileWriter.WriteLine($"[{timestamp:yyyy-MM-dd HH:mm:ss}] [{module}] [{level.ToString().ToUpperInvariant()}] {line}");
        }
        catch (IOException)
        {
            // Keep console logging operational if the log file cannot be written.
        }
    }

    public static string? ReadCommand(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return null;
        if (!_interactive) return Console.ReadLine();
        lock (Sync)
        {
            if (cancellationToken.IsCancellationRequested) return null;
            Input.Clear(); _cursor = 0; _historyIndex = History.Count;
            _promptVisible = true;
            DrawPrompt();
        }
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!Console.KeyAvailable) { cancellationToken.WaitHandle.WaitOne(25); continue; }
            var key = Console.ReadKey(intercept: true);
            lock (Sync)
            {
                switch (key.Key)
                {
                    case ConsoleKey.Enter:
                        var command = Input.ToString();
                        Console.WriteLine(); _promptVisible = false;
                        if (!string.IsNullOrWhiteSpace(command) && !ContainsPassword(command))
                        {
                            if (History.Count == 10) History.RemoveAt(0);
                            History.Add(command);
                        }
                        return command;
                    case ConsoleKey.Backspace:
                        if (_cursor > 0)
                        {
                            var previous = PreviousCharacter(Input.ToString(), _cursor);
                            Input.Remove(previous, _cursor - previous);
                            _cursor = previous;
                        }
                        break;
                    case ConsoleKey.Delete:
                        if (_cursor < Input.Length) Input.Remove(_cursor, NextCharacter(Input.ToString(), _cursor) - _cursor);
                        break;
                    case ConsoleKey.LeftArrow: _cursor = PreviousCharacter(Input.ToString(), _cursor); break;
                    case ConsoleKey.RightArrow: _cursor = NextCharacter(Input.ToString(), _cursor); break;
                    case ConsoleKey.Home: _cursor = 0; break;
                    case ConsoleKey.End: _cursor = Input.Length; break;
                    case ConsoleKey.UpArrow:
                        if (_historyIndex > 0) Recall(--_historyIndex);
                        break;
                    case ConsoleKey.DownArrow:
                        if (_historyIndex < History.Count) Recall(++_historyIndex);
                        break;
                    default:
                        if (!char.IsControl(key.KeyChar) && Input.Length < 4096)
                            Input.Insert(_cursor++, key.KeyChar);
                        break;
                }
                ClearPrompt(); DrawPrompt();
            }
        }
        HidePrompt();
        return null;
    }

    public static void HidePrompt()
    {
        lock (Sync)
        {
            if (_promptVisible) ClearPrompt();
            _promptVisible = false;
        }
    }

    public static bool ContainsPassword(string command)
    {
        var words = command.Trim().TrimStart('/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words[0].Trim('\'', '"').Equals("account", StringComparison.OrdinalIgnoreCase);
    }

    private static void Recall(int index)
    {
        Input.Clear();
        if (index < History.Count) Input.Append(History[index]);
        _cursor = Input.Length;
    }

    private static void ClearPrompt()
    {
        if (_color) Console.Write("\r\u001b[2K");
        else
        {
            Console.SetCursorPosition(0, Console.CursorTop);
            Console.Write(new string(' ', Math.Max(0, Console.WindowWidth - 1)));
            Console.SetCursorPosition(0, Console.CursorTop);
        }
    }

    private static void DrawPrompt()
    {
        var view = InputView(Input.ToString(), _cursor, Math.Max(1, Console.WindowWidth - 3));
        Console.Write("> " + view.Text);
        var trailing = Columns(view.Text) - view.CursorColumns;
        if (trailing == 0) return;
        if (_color) Console.Write($"\u001b[{trailing}D");
        else Console.SetCursorPosition(Math.Max(0, Console.CursorLeft - trailing), Console.CursorTop);
    }

    public static (string Text, int CursorColumns) InputView(string text, int cursor, int columns)
    {
        if (cursor < 0 || cursor > text.Length || columns < 1) throw new ArgumentOutOfRangeException(nameof(cursor));
        var start = 0;
        var cursorColumns = Columns(text[..cursor]);
        while (cursorColumns >= columns && start < cursor)
        {
            var next = NextCharacter(text, start);
            cursorColumns -= Columns(text[start..next]);
            start = next;
        }
        var end = start;
        var width = 0;
        while (end < text.Length)
        {
            var next = NextCharacter(text, end);
            var characterWidth = Columns(text[end..next]);
            if (width + characterWidth > columns) break;
            width += characterWidth;
            end = next;
        }
        return (text[start..end], cursorColumns);
    }

    private static int PreviousCharacter(string text, int cursor) => cursor == 0 ? 0
        : cursor >= 2 && char.IsLowSurrogate(text[cursor - 1]) && char.IsHighSurrogate(text[cursor - 2]) ? cursor - 2 : cursor - 1;

    private static int NextCharacter(string text, int cursor) => cursor == text.Length ? cursor
        : cursor + 1 < text.Length && char.IsHighSurrogate(text[cursor]) && char.IsLowSurrogate(text[cursor + 1]) ? cursor + 2 : cursor + 1;

    private static int Columns(string text)
    {
        var columns = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) continue;
            var value = rune.Value;
            columns += value is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF
                or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE6F
                or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF
                or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
        }
        return columns;
    }

    private static bool EnableAnsi()
    {
        if (!OperatingSystem.IsWindows()) return true;
        var output = GetStdHandle(-11);
        return GetConsoleMode(output, out var mode) && SetConsoleMode(output, mode | 4);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint handle, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint handle, uint mode);
}
