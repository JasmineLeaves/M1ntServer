using System.Globalization;
using System.Reflection;
using System.Threading.Channels;
using MintServer.Database;
using MintServer.Util;

namespace MintServer.Command.Command;

public sealed class CommandManager
{
    private readonly Dictionary<string, Func<CommandArg, string>> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ICommand> _commands = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, ICommand> Commands => _commands.AsReadOnly();
    public IReadOnlyList<CommandDefinition> Definitions { get; }

    public CommandManager()
    {
        List<CommandDefinition> definitions = [];
        foreach (var type in typeof(CommandManager).Assembly.GetTypes().Where(type => typeof(ICommand).IsAssignableFrom(type)
                     && !type.IsAbstract).OrderBy(type => type.Name, StringComparer.Ordinal))
        {
            var info = type.GetCustomAttribute<CommandInfoAttribute>()
                ?? throw new InvalidOperationException($"Command metadata missing: {type.Name}");
            var instance = (ICommand)(Activator.CreateInstance(type) ?? throw new InvalidOperationException(type.Name));
            if (!_commands.TryAdd(info.Name, instance)) throw new InvalidOperationException("Duplicate command: " + info.Name);
            foreach (var alias in info.Aliases)
            {
                if (!_aliases.TryAdd(alias, info.Name)) throw new InvalidOperationException("Duplicate alias: " + alias);
            }
            var methods = 0;
            foreach (var method in type.GetMethods().OrderBy(method => method.MetadataToken))
            {
                var entry = method.GetCustomAttribute<CommandMethodAttribute>();
                if (entry == null) continue;
                var name = info.Name + (entry.Name.Length == 0 ? "" : " " + entry.Name);
                if (entry.MinimumArguments < 0 || entry.MaximumArguments < entry.MinimumArguments)
                    throw new InvalidOperationException("Invalid command argument bounds: " + name);
                var handler = method.CreateDelegate<Func<CommandArg, string>>(instance);
                if (!_handlers.TryAdd(name, handler)) throw new InvalidOperationException("Duplicate command method: " + name);
                definitions.Add(new(name, entry.Usage, entry.Description, entry.MinimumArguments, entry.MaximumArguments,
                    entry.RequiresUid, entry.Permission, info.Aliases, Array.AsReadOnly(entry.AllowedArgumentCounts)));
                methods++;
            }
            if (methods == 0) throw new InvalidOperationException("Command has no handlers: " + info.Name);
        }
        if (_aliases.Keys.Any(_commands.ContainsKey)) throw new InvalidOperationException("Command alias shadows a command.");
        Definitions = definitions.AsReadOnly();
    }

    public CommandArg Parse(string input, ICommandSender sender)
    {
        if (!sender.IsConsole && sender.Uid is not (>= 1 and <= MintServerDatabase.MaximumAccountId))
            throw new ArgumentException("游戏内指令需要有效的已认证发送者 UID。");
        var words = CommandArg.Tokenize(input);
        if (words.Count == 0) throw new ArgumentException("请输入指令；/help 查看全部用法。");
        var verb = words[0].Value.ToLowerInvariant();
        verb = _aliases.GetValueOrDefault(verb, verb);
        if (!_commands.ContainsKey(verb)) throw new ArgumentException("未知指令；/help 查看全部用法。");
        var name = verb;
        var prefixLength = 1;
        if (!_handlers.ContainsKey(name) && words.Count >= 2)
        {
            name += " " + words[1].Value.ToLowerInvariant();
            prefixLength++;
        }
        var definition = Definitions.FirstOrDefault(entry => entry.Name == name)
            ?? throw new ArgumentException("未知子命令；/help 查看全部用法。");
        if (!sender.HasPermission(definition.Permission)) throw new ArgumentException("没有执行此指令的权限。");
        var end = words.Count;
        long? uid = null;
        if (definition.RequiresUid)
        {
            var target = words[^1];
            if (end > prefixLength && !target.Quoted && target.Value.StartsWith('@'))
            {
                if (!long.TryParse(target.Value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    || parsed is < 1 or > MintServerDatabase.MaximumAccountId)
                    throw new ArgumentException("@UID 必须是有效的正整数账号编号。");
                uid = parsed;
                end--;
            }
            else uid = sender.Uid ?? throw new ArgumentException($"请在末尾指定有效的 @UID。用法：{definition.Usage}");
            if (!sender.IsConsole && uid != sender.Uid && !sender.HasPermission("command.others"))
                throw new ArgumentException("没有操作其他账号的权限。");
        }
        if (words.Skip(prefixLength).Take(end - prefixLength).Any(word => !word.Quoted && word.Value.StartsWith('@')))
            throw new ArgumentException(definition.RequiresUid
                ? "只能在末尾指定一个 @UID；正文中的 @文本 请放入引号。"
                : $"此全局指令不接受 @UID。用法：{definition.Usage}");
        var arguments = words.Skip(prefixLength).Take(end - prefixLength).Select(word => word.Value).ToArray();
        if (arguments.Length < definition.MinimumArguments || arguments.Length > definition.MaximumArguments
            || definition.AllowedArgumentCounts.Count > 0 && !definition.AllowedArgumentCounts.Contains(arguments.Length))
            throw new ArgumentException($"参数数量不正确。用法：{definition.Usage}");
        return new(this, definition, sender, Array.AsReadOnly(arguments), uid);
    }

    public string Execute(CommandArg arg, CommandContext context)
    {
        if (!ReferenceEquals(arg.Manager, this)) throw new ArgumentException("Command belongs to a different manager.");
        if (!arg.Sender.HasPermission(arg.Definition.Permission)) throw new ArgumentException("没有执行此指令的权限。");
        if (!arg.Sender.IsConsole)
        {
            _ = context.FindPlayer(arg.Sender.Uid ?? throw new ArgumentException("Missing sender UID."));
            if (arg.TargetUid != null && arg.TargetUid != arg.Sender.Uid && !arg.Sender.HasPermission("command.others"))
                throw new ArgumentException("没有操作其他账号的权限。");
        }
        return _handlers[arg.Name](arg.WithContext(context));
    }

    public string HelpText(IReadOnlyList<string>? arguments = null, bool inGame = false)
    {
        var filter = arguments == null ? "" : string.Join(' ', arguments).TrimStart('/').ToLowerInvariant();
        filter = _aliases.GetValueOrDefault(filter, filter);
        var entries = Definitions.Where(entry => filter.Length == 0 || entry.Name == filter
            || entry.Name.StartsWith(filter + " ", StringComparison.Ordinal)).ToArray();
        if (entries.Length == 0) throw new ArgumentException("没有找到该指令的帮助；/help 查看全部用法。");
        return (inGame ? "游戏内指令：省略 @UID 默认自身；跨账号和管理指令需要相应权限。\n"
                      : "服务端终端指令：玩家指令必须以 @UID 结尾，UID 为角色/账号编号。\n")
            + string.Join('\n', entries.Select(entry =>
                $"{(inGame ? entry.Usage.Replace("@UID", "[@UID]", StringComparison.Ordinal) : entry.Usage)}\n    {entry.Description}"
                + (entry.Aliases.Count == 0 ? "" : " 别名：" + string.Join(", ", entry.Aliases.Select(alias => "/" + alias)))
                + (entry.Permission.Length == 0 ? "" : " 权限：" + entry.Permission)))
            + "\n好友和私聊目前仅操作服务端数据，游戏聊天协议尚未接通。";
    }

    public async Task RunConsoleAsync(Func<CommandArg, Task<string>> execute, CancellationToken stopping, ICommandSender sender)
    {
        using var inputStopping = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var input = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var reader = new Thread(() =>
        {
            try
            {
                while (!inputStopping.IsCancellationRequested)
                {
                    var line = ServerConsole.ReadCommand(inputStopping.Token);
                    if (line == null || !input.Writer.TryWrite(line)) break;
                }
                input.Writer.TryComplete();
            }
            catch (Exception exception) { input.Writer.TryComplete(exception); }
        }) { IsBackground = true, Name = "MintServer console input" };
        reader.Start();
        try
        {
            while (await input.Reader.WaitToReadAsync(stopping))
            {
                if (!input.Reader.TryRead(out var line) || string.IsNullOrWhiteSpace(line)) continue;
                try { sender.SendMsg(await execute(Parse(line, sender))); }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                    or InvalidDataException or System.Data.Common.DbException or OverflowException or FormatException)
                {
                    sender.SendMsg("Server command rejected: " + exception.Message);
                }
            }
            await Task.Delay(Timeout.Infinite, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        finally
        {
            inputStopping.Cancel();
            input.Writer.TryComplete();
            ServerConsole.HidePrompt();
        }
    }
}
