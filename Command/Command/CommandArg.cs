using System.Globalization;
using System.Text;
using MintServer.Database;
using MintServer.GameServer.Server.MintServer;

namespace MintServer.Command.Command;

public sealed class CommandArg
{
    private readonly CommandContext? _context;
    public CommandManager Manager { get; }
    public CommandDefinition Definition { get; }
    public string Name => Definition.Name;
    public ICommandSender Sender { get; }
    public IReadOnlyList<string> Arguments { get; }
    public long? TargetUid { get; }
    public long RequiredUid => TargetUid ?? throw new ArgumentException("此指令需要目标 UID。");
    public CommandContext Context => _context ?? throw new InvalidOperationException("指令尚未进入执行上下文。");
    public MintServerSession Target => Context.FindPlayer(RequiredUid);

    internal CommandArg(CommandManager manager, CommandDefinition definition, ICommandSender sender,
        IReadOnlyList<string> arguments, long? targetUid, CommandContext? context = null)
    {
        Manager = manager;
        Definition = definition;
        Sender = sender;
        Arguments = arguments;
        TargetUid = targetUid;
        _context = context;
    }

    internal CommandArg WithContext(CommandContext context) => new(Manager, Definition, Sender, Arguments, TargetUid, context);

    public long GetPositiveLong(int index) =>
        long.TryParse(Arguments[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value : throw new ArgumentException("Expected a positive integer.");

    public long GetOtherUid(int index)
    {
        var text = Arguments[index];
        if (text == "0" || text.Equals("gm", StringComparison.OrdinalIgnoreCase)) return 0;
        var value = GetPositiveLong(index);
        return value <= MintServerDatabase.MaximumAccountId ? value : throw new ArgumentException("Account ID is out of range.");
    }

    internal sealed record Token(string Value, bool Quoted);

    internal static IReadOnlyList<Token> Tokenize(string input)
    {
        List<Token> words = [];
        var word = new StringBuilder();
        char quote = '\0';
        var started = false;
        var quoted = false;
        var text = input.Trim().TrimStart('/');
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
                else if (character == '\\' && index + 1 < text.Length && (text[index + 1] == quote || text[index + 1] == '\\'))
                    word.Append(text[++index]);
                else word.Append(character);
            }
            else if (character is '\'' or '"')
            {
                quote = character;
                started = true;
                quoted = true;
            }
            else if (char.IsWhiteSpace(character))
            {
                if (started)
                {
                    words.Add(new(word.ToString(), quoted));
                    word.Clear(); started = false; quoted = false;
                }
            }
            else { word.Append(character); started = true; }
        }
        if (quote != '\0') throw new ArgumentException("Unclosed command quote.");
        if (started) words.Add(new(word.ToString(), quoted));
        return words.AsReadOnly();
    }
}
