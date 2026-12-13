using System.Collections.Frozen;

namespace MintServer.GameServer.Game.MintServer.Assets;

public enum EffectDuration { Instant, Infinite, Timed }
public enum EffectModifierOperation { AddBase, MultiplyAdditive, DivideAdditive, Override, MultiplyCompound, AddFinal }
public sealed record EffectModifier(string Attribute, EffectModifierOperation Operation, double Magnitude);
public sealed record EffectExecutionDefinition(string CalculationClass, double[] Params)
{
    public IReadOnlyDictionary<string, double> NamedParams { get; init; } =
        System.Collections.Frozen.FrozenDictionary<string, double>.Empty;
    public double AtkRate { get; init; }
    public double DefRate { get; init; }
    public double HpRate { get; init; }
    public int ElementType { get; init; }
    public double ChargeAdd { get; init; }
    public double UnbalValue { get; init; }
    public double HeterochromeAdd { get; init; }
    public double FixedCritRate { get; init; }
    public double[] AtkRateByLevel { get; init; } = [];
    public double[] DefRateByLevel { get; init; } = [];
    public double[] HpRateByLevel { get; init; } = [];

    public double ScaleFor(string name, double fallback = 0) =>
        NamedParams.TryGetValue(name, out var v) ? v : fallback;
}

public sealed record EffectDefinition(string Id, EffectDuration DurationType, double Duration, double Period,
    bool ExecuteOnApplication, int StackType, int StackLimit, bool RefreshDuration, bool ResetPeriod,
    int ExpirationPolicy, IReadOnlyList<EffectModifier> Modifiers, IReadOnlySet<string> Tags,
    IReadOnlySet<string> BlockedAbilities, IReadOnlySet<string> RequiredTags, IReadOnlySet<string> IgnoredTags,
    IReadOnlySet<string> RemoveTags, string? UnsupportedReason = null)
{
    public IReadOnlyList<EffectExecutionDefinition> Executions { get; init; } = [];
}
public sealed record AbilityCombatDefinition(string Id, double? Cooldown, IReadOnlySet<string> CooldownTags,
    IReadOnlyList<EffectModifier> Costs, IReadOnlyList<string> ApplyOnStart, IReadOnlyList<string> RemoveOnEnd,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Events, string? UnsupportedCost = null)
{
    public IReadOnlySet<string> OwnerEvents { get; init; } = new HashSet<string>();
}

public sealed class CombatCatalog(
    IReadOnlyDictionary<string, EffectDefinition> effects,
    IReadOnlyDictionary<string, AbilityCombatDefinition> abilities,
    IReadOnlyList<string> diagnostics)
{
    public static CombatCatalog Empty { get; } = new(
        FrozenDictionary<string, EffectDefinition>.Empty,
        FrozenDictionary<string, AbilityCombatDefinition>.Empty, []);
    public IReadOnlyDictionary<string, EffectDefinition> Effects { get; } = effects;
    public IReadOnlyDictionary<string, AbilityCombatDefinition> Abilities { get; } = abilities;
    public IReadOnlyList<string> Diagnostics { get; } = diagnostics;
}
