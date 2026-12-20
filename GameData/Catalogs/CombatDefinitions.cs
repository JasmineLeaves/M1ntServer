using System.Collections.Frozen;

namespace MintServer.GameData.Catalogs;

public enum EffectDuration { Instant, Infinite, Timed }
public enum EffectModifierOperation { AddBase, MultiplyAdditive, DivideAdditive, Override, MultiplyCompound, AddFinal }
public sealed record EffectModifier(string Attribute, EffectModifierOperation Operation, double Magnitude);
public sealed record CombatPropLimit(double Min, double Max)
{
    public double Clamp(double value) => Math.Clamp(value, Min, Max);
}

public sealed record LevelSuppressConfig(
    int LevelDiffThreshold,
    double[] HighLevelCoefficients,
    double[] LowLevelCoefficients)
{
    // Source: BP_HTAbilityDataAssetSet.jsonl (build 6417e7c8...), sub_1478C10D0.
    public static LevelSuppressConfig Default { get; } = new(
        LevelDiffThreshold: 5,
        HighLevelCoefficients: [1, 1, 1, 1.10000002, 1.39999998, 2, 3.29999995, 10, 20, 100],
        LowLevelCoefficients: [1, 1, 1, 0.899999976, 0.699999988, 0.5, 0.300000012, 0.100000001, 0.0500000007, 0.00999999978]);

    public double Evaluate(int levelDiff)
    {
        if (levelDiff == 0 || LevelDiffThreshold <= 0) return 1.0;
        var table = levelDiff > 0 ? HighLevelCoefficients : LowLevelCoefficients;
        if (table.Length == 0) return 1.0;
        var absDiff = Math.Abs((long)levelDiff);
        var idx = 0;
        while (idx < table.Length - 1 && absDiff > (long)(idx + 1) * LevelDiffThreshold)
            idx++;
        return table[idx];
    }
}

public sealed record ReactionDamageConfig(string Id, int ProduceReactionType, double[] DamageByLevel)
{
    // Matches sub_1477E6770: level 1..5 -> idx 0, 6..10 -> idx 1, ..., clamped to last entry.
    public double Evaluate(uint level)
    {
        if (DamageByLevel.Length == 0) return 1.0;
        var idx = level <= 1 ? 0 : (int)((level - 1) / 5);
        return DamageByLevel[Math.Clamp(idx, 0, DamageByLevel.Length - 1)];
    }
}

public sealed record CombatCalculationConfig
{
    public double DefCoeff1 { get; init; } = 6.0;
    public double DefCoeff2 { get; init; } = 600.0;
    public double ResistCoeff1 { get; init; } = 0.0;
    public double ResistCoeff2 { get; init; } = 0.600000024;
    public double ResistCoeff3 { get; init; } = -1.0;
    public double ResistCoeff4 { get; init; } = 1.0;
    public double ResistCoeff5 { get; init; } = 2.0;
    public double ResistCoeff6 { get; init; } = -1.25;
    public double ResistCoeff7 { get; init; } = 6.25;
    public double ResistCoeff8 { get; init; } = 0.0;
    public double FloatCoeff1 { get; init; } = 0.0;
    public double DamageLimit { get; init; } = 9.99999898e+09;
    // Present in 1.6.5 BP_HTAbilityDataAssetSet; trigger branch is not present in the 1.5.x offline analysis image.
    public double SuperCritCoeff1 { get; init; } = 2.0;
    public double SuperCritCoeff2 { get; init; } = 0.0;
    public string UnbalLevelCurveName { get; init; } = "UnbaldamagePara";
    public double UnbalMaxCoef { get; init; } = 3.0;
    public double UnbalIntensityCoef1 { get; init; } = 1.0;
    public double UnbalIntensityCoef2 { get; init; } = 300.0;
    public double UnbalIntensityCoef3 { get; init; } = 0.0;
    public double FallAtkHeightThreshold { get; init; } = 0.100000001;
    public double FallAtkAdvRateValue { get; init; } = 0.300000012;
    public double FallAtkRateLimit { get; init; } = 2.0;
    public LevelSuppressConfig LevelSuppress { get; init; } = LevelSuppressConfig.Default;
    public IReadOnlyDictionary<string, CombatPropLimit> PropLimits { get; init; } =
        FrozenDictionary<string, CombatPropLimit>.Empty;
    internal Func<uint, double?>? UnbalLevelCurve { get; init; }
    public string Source { get; init; } = "native-defaults:BP_HTAbilityDataAssetSet(6417e7c8)";

    public static CombatCalculationConfig Default { get; } = new();

    public double ClampProp(string name, double value) =>
        PropLimits.TryGetValue(name, out var limit) && limit.Min <= limit.Max ? limit.Clamp(value) : value;
}

public sealed record EffectExecutionDefinition(string CalculationClass, double[] Params)
{
    public IReadOnlyDictionary<string, double> NamedParams { get; init; } =
        System.Collections.Frozen.FrozenDictionary<string, double>.Empty;
    public double AtkRate { get; init; }
    public double DefRate { get; init; }
    public double HpRate { get; init; }
    public int ElementType { get; init; }
    public int DamageSourceCategory { get; init; }
    public double ChargeAdd { get; init; }
    public double UnbalValue { get; init; }
    public double HeterochromeAdd { get; init; }
    public double FixedCritRate { get; init; }
    public double FixedSuperCritRate { get; init; }
    public double StoryBalanceRate { get; init; }
    public double FtAtkRateBaseCoefficient { get; init; } = 1.0;
    public int ProduceReactionType { get; init; }
    public double[] ReactionDamageByLevel { get; init; } = [];
    public bool FromMonsterTable { get; init; }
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
    public CombatCalculationConfig Calculation { get; init; } = CombatCalculationConfig.Default;
    public IReadOnlyDictionary<string, ReactionDamageConfig> ReactionDamages { get; init; } =
        FrozenDictionary<string, ReactionDamageConfig>.Empty;
}
