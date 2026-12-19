using System.Collections.Frozen;

namespace MintServer.GameData.Catalogs;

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
    public string? AbilityId { get; init; }
    public double[] AtkRateByLevel { get; init; } = [];
    public double[] DefRateByLevel { get; init; } = [];
    public double[] HpRateByLevel { get; init; } = [];

    internal bool HasLevelRates => AtkRateByLevel.Length != 0 || DefRateByLevel.Length != 0 || HpRateByLevel.Length != 0;

    internal EffectExecutionDefinition? AtLevel(uint level)
    {
        static double? Rate(double[] values, uint level) => values.Length == 0 ? 0d
            : level > 0 && level <= values.Length && double.IsFinite(values[level - 1]) ? values[level - 1] : null;
        if (Rate(AtkRateByLevel, level) is not { } attack || Rate(DefRateByLevel, level) is not { } defense
            || Rate(HpRateByLevel, level) is not { } hp) return null;
        return this with { AtkRate = attack, DefRate = defense, HpRate = hp };
    }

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
    internal Func<uint, double?>? CooldownCurve { get; init; }
    internal double? CooldownAt(uint level) => CooldownCurve == null ? Cooldown : CooldownCurve(level);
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
