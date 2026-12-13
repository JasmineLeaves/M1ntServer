namespace MintServer.Command.Command;

[AttributeUsage(AttributeTargets.Class)]
public sealed class CommandInfoAttribute(string name, string description, params string[] aliases) : Attribute
{
    public string Name { get; } = name;
    public string Description { get; } = description;
    public IReadOnlyList<string> Aliases { get; } = Array.AsReadOnly(aliases);
}

[AttributeUsage(AttributeTargets.Method)]
public class CommandMethodAttribute(string name, string usage, string description, int minimumArguments = 0,
    int maximumArguments = 0) : Attribute
{
    public string Name { get; } = name;
    public string Usage { get; } = usage;
    public string Description { get; } = description;
    public int MinimumArguments { get; } = minimumArguments;
    public int MaximumArguments { get; } = maximumArguments;
    public bool RequiresUid { get; set; }
    public string Permission { get; set; } = "";
    public int[] AllowedArgumentCounts { get; set; } = [];
}

public sealed class CommandDefaultAttribute(string usage, string description, int minimumArguments = 0,
    int maximumArguments = 0) : CommandMethodAttribute("", usage, description, minimumArguments, maximumArguments);

public sealed record CommandDefinition(string Name, string Usage, string Description, int MinimumArguments,
    int MaximumArguments, bool RequiresUid, string Permission, IReadOnlyList<string> Aliases,
    IReadOnlyList<int> AllowedArgumentCounts);
