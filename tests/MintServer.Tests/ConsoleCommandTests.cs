using MintServer.Command.Command;
using MintServer.Util;

namespace MintServer.Tests;

internal static class ConsoleCommandTests
{
    public static void Run()
    {
        var manager = new CommandManager();
        var console = new ConsoleCommandSender(new Logger("CommandTests"));
        CommandArg Parse(string text, long? senderUid = null) => manager.Parse(text,
            senderUid == null ? console : new PlayerCommandSender(senderUid.Value, _ => { }, ["command.others"]));
        var count = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            count++;
        }

        var create = Parse(" /AcCoUnT CREATE '玩家甲' \"MiXeD 密码\" @10001 ");
        Check(create.Name == "account create" && create.TargetUid == 10001
            && create.Arguments.SequenceEqual(new[] { "玩家甲", "MiXeD 密码" }), "Only command names are case-folded");
        var quoted = Parse("/chat send gm \"@10002\" @10001");
        Check(quoted.TargetUid == 10001 && quoted.Arguments[1] == "@10002", "Quoted mentions remain message text");
        var escaped = Parse("/chat send gm \"他说\\\"你好\\\"\" @10001");
        Check(escaped.Arguments[1] == "他说\"你好\"", "Escaped quotes remain message text");
        Check(Parse("/tp -1.5 2 3 @10001").Arguments[0] == "-1.5", "Negative coordinates remain arguments");
        Check(Parse("/friend request 10002 @10001").TargetUid == 10001, "The target UID is the acting account");
        Check(Parse("/tp spawn", 10001).TargetUid == 10001, "In-game target defaults to the authenticated sender");
        Check(Parse("/tp spawn @10002", 10001).TargetUid == 10002, "An explicit in-game target overrides the default");
        Check(Parse("/chat send gm '@123'", 10001).Arguments[1] == "@123", "A quoted final mention is not consumed as an in-game target");
        Check(Parse("/friend list", 10001).TargetUid == 10001, "In-game social commands use the same default");
        Check(Parse("/help", 10001).TargetUid == null, "Global commands do not acquire an implicit target");
        Check(manager.Commands.ContainsKey("activity") && manager.Definitions.Any(row => row.Name == "activity signin")
            && Parse("/combat status @10001").TargetUid == 10001 && Parse("/activity status @10001").TargetUid == 10001,
            "Commands are discovered from the dedicated assembly and their attributed methods");
        Check(Parse("/h").Name == "help" && Parse("/exit").Name == "stop" && Parse("/shutdown").Name == "stop",
            "Aliases resolve to their registered command handler");
        var player = new PlayerCommandSender(10001, _ => { });
        foreach (var restricted in new[] { "/tp spawn @10002", "/account create Test password @10001", "/stop", "/status", "/bind-sdk hash @10001", "/combat start" })
        {
            try { manager.Parse(restricted, player); throw new InvalidOperationException("Player permission check was bypassed"); }
            catch (ArgumentException) { count++; }
        }
        Check(manager.Parse("/where", player).TargetUid == 10001, "A player can select their own default target without cross-account permission");

        foreach (var line in new[] { "/tp spawn", "/where", "/friend list", "/account create A B", "/bind-sdk abcd",
            "/tp spawn @0", "/tp spawn @-1", "/tp spawn @9007199254740992", "/tp spawn @9_1234",
            "/tp spawn @abc", "/tp spawn '@10001'", "/tp @10001 spawn", "/tp spawn @10001 @10002",
            "/chat send gm @123 @10001", "/status @10001", "/stop @10001", "/help @10001", "/tp 1 2 @10001",
            "/friend list 10001", "/account create 'unfinished", "/unknown SecretPassword" })
        {
            try { Parse(line); throw new InvalidOperationException("Accepted invalid command: " + line); }
            catch (ArgumentException) { count++; }
        }
        try { Parse("/tp spawn", 0); throw new InvalidOperationException("Accepted unauthenticated game sender"); }
        catch (ArgumentException) { count++; }
        try { Parse("/tp spawn @invalid", 10001); throw new InvalidOperationException("Invalid explicit target fell back to self"); }
        catch (ArgumentException) { count++; }

        var help = manager.HelpText();
        foreach (var definition in manager.Definitions)
        {
            Check(help.Contains(definition.Usage, StringComparison.Ordinal)
                && help.Contains(definition.Description, StringComparison.Ordinal), "Help is complete for " + definition.Name);
        }
        Check(manager.HelpText(["friend"]).Contains("/friend block", StringComparison.Ordinal)
            && !manager.HelpText(["friend"]).Contains("/tp ", StringComparison.Ordinal), "Group help is scoped");
        Check(manager.HelpText(["tp"], inGame: true).Contains("[@UID]", StringComparison.Ordinal), "Game help shows an optional target");
        Check(manager.HelpText(["h"]).Contains("/help", StringComparison.Ordinal)
            && manager.HelpText(["exit"]).Contains("/stop", StringComparison.Ordinal), "Alias help uses the canonical handler");
        Check(ServerConsole.ContainsPassword("/'account' create A Secret @10001"), "Quoted account verbs also bypass terminal history");
        var longInput = new string('中', 120) + "🙂末尾";
        var view = ServerConsole.InputView(longInput, longInput.Length, 20);
        Check(view.Text.EndsWith("🙂末尾", StringComparison.Ordinal) && view.CursorColumns < 20,
            "Long Unicode commands scroll without losing the input or splitting a surrogate");
        var start = ServerConsole.InputView("abcdef" + new string('x', 100), 2, 12);
        Check(start.Text.StartsWith("abcdef", StringComparison.Ordinal) && start.CursorColumns == 2,
            "Moving to the start of a long line brings the cursor back into view");

        var logDir = Path.Combine(Path.GetTempPath(), "mintserver-log-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logFile = ServerConsole.EnableFileLogging(logDir);
            Check(File.Exists(logFile) && ServerConsole.LogFilePath == logFile, "EnableFileLogging creates a log file in the target Logs folder");
            new Logger("LogTest").Info("hello-log-line");
            string content;
            using (var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                content = reader.ReadToEnd();
            Check(content.Contains("[LogTest] [INFO] hello-log-line", StringComparison.Ordinal) && !content.Contains('\u001b'),
                "Log file captures plain-text entries while open for concurrent reading");
        }
        finally
        {
            ServerConsole.CloseFileLogging();
            if (Directory.Exists(logDir)) Directory.Delete(logDir, recursive: true);
        }

        Console.WriteLine($"[RESULT] Console commands {count} checks passed; terminal and in-game parsing are distinct.");
    }
}
