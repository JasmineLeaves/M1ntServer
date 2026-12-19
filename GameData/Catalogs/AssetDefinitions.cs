namespace MintServer.GameData.Catalogs;

public enum AbilityActionKind { BasicAttack, Evade, Skill, Ultimate }
public sealed record AbilityActionDefinition(AbilityActionKind Kind, string DefaultSection, IReadOnlySet<string> Sections);
public sealed record AbilityDefinition(string OuterPath, string Name, uint InputId)
{
    public AbilityActionDefinition? Action { get; init; }
    public string ReflectedClass => OuterPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}
public sealed record CharacterDefinition(string Key, string ClassPath, string Name, string CharacterId,
    IReadOnlyList<AbilityDefinition> Abilities)
{
    public bool AbilitiesCaptured { get; init; } = true;
    public bool WeaponAssociationCaptured { get; init; } = true;
    public bool IsPublic { get; init; } = true;
    public bool ActorConfigurationCaptured => AbilitiesCaptured && WeaponAssociationCaptured;
    public string? SourceFile { get; init; }
    public string? WeaponKey { get; init; }
    public CharacterGrowthDefinition? Growth { get; init; }
    public string ReflectedClass => ClassPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}
public sealed record WeaponDefinition(string ClassPath, string Name)
{
    public string ReflectedClass => ClassPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}
public sealed record CharacterGrowthDefinition(string BasePack, string LevelPack, string BreakthroughPack);