using System.Collections.Frozen;

namespace MintServer.GameData.Models;

/// <summary>Immutable character totals before equipment and temporary combat effects.</summary>
public sealed record CharacterAttributes
{
    public required float MaxHealth { get; init; }
    public required float Attack { get; init; }
    public required float Defense { get; init; }
    public required float CritChance { get; init; }
    public required float CritDamage { get; init; }
    public required float ChargeMax { get; init; }
    public required float SatietyMax { get; init; }
    public required float ChargeEfficiency { get; init; }
    public required float UnbalanceAccrueEfficiency { get; init; }
    public required float UnbalanceReduceNatur { get; init; }
    public required float UnbalanceReset { get; init; }
    public required float TenacityRecoverSpeed { get; init; }
    public required float TenacityResetTime { get; init; }
    public required string Source { get; init; }
    public IReadOnlyDictionary<string, float> Values { get; init; } = FrozenDictionary<string, float>.Empty;

    // Preserve the existing sandbox behavior when the complete native table set is absent.
    // These authored defaults are never labelled as captured character growth.
    public static CharacterAttributes ServerDefaults { get; } = new()
    {
        MaxHealth = 1000, Attack = 75, Defense = 60, CritChance = 0.05F, CritDamage = 0.5F,
        ChargeMax = 100, SatietyMax = 100, ChargeEfficiency = 1, UnbalanceAccrueEfficiency = 1,
        UnbalanceReduceNatur = 100, UnbalanceReset = 200, TenacityRecoverSpeed = 10, TenacityResetTime = 3,
        Source = "server-defaults: native base/growth/breakthrough tables unavailable",
        Values = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["HPMaxBase"] = 1000, ["AtkBase"] = 75, ["DefBase"] = 60,
            ["CritBase"] = 0.05F, ["CritDamageBase"] = 0.5F,
            ["ChargeMax"] = 100, ["SatietyMax"] = 100, ["ChargeGetEfficiencyBase"] = 1,
            ["UnbalAccrueEfficiencyBase"] = 1, ["UnbalReduceNatur"] = 100, ["UnbalReduceReset"] = 200,
            ["TenacityRecoverSpeed"] = 10, ["TenacityResetTime"] = 3
        }.ToFrozenDictionary(StringComparer.Ordinal)
    };

    public CharacterVitals InitialVitals => new(1, MaxHealth, ChargeMax, SatietyMax, SatietyMax);

    public float ReplicatedValue(string field)
    {
        var pathSeparator = field.LastIndexOf('.');
        if (pathSeparator > 0 && field[(pathSeparator + 1)..] is ("BaseValue" or "CurrentValue"))
        {
            var qualifiedNativeName = field[..pathSeparator];
            return Values.TryGetValue(qualifiedNativeName, out var qualifiedValue) ? qualifiedValue : 0F;
        }
        var separator = field.LastIndexOf('_');
        if (separator <= 0 || field[(separator + 1)..] is not ("base" or "cur"))
            throw new InvalidDataException($"Unsupported character attribute projection: {field}");
        var stem = field[..separator];
        var projected = stem switch
        {
            "hp_max" => MaxHealth, "atk" => Attack, "def" => Defense,
            "crit" => CritChance, "crit_damage" => CritDamage,
            "charge_max" => ChargeMax, "charge_get_efficiency" => ChargeEfficiency,
            "unbal_accrue_efficiency" => UnbalanceAccrueEfficiency,
            "unbal_reduce_natur" => UnbalanceReduceNatur,
            "tenacity_recover_speed" => TenacityRecoverSpeed,
            "tenacity_reset_time" => TenacityResetTime,
            "satiety_max" => SatietyMax,
            _ => float.NaN
        };
        if (!float.IsNaN(projected)) return projected;
        var nativeName = NativeAttributeName(stem);
        return Values.TryGetValue(nativeName, out var value) ? value : 0F;
    }

    public static string NativeAttributeName(string fieldStem)
    {
        var parts = fieldStem.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new InvalidDataException($"Invalid native attribute name: {fieldStem}");
        return string.Concat(parts.Select(part => part.Equals("hp", StringComparison.OrdinalIgnoreCase)
            ? "HP"
            : char.ToUpperInvariant(part[0]) + part[1..]));
    }

    public bool Equals(CharacterAttributes? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (MaxHealth != other.MaxHealth || Attack != other.Attack || Defense != other.Defense
            || CritChance != other.CritChance || CritDamage != other.CritDamage
            || ChargeMax != other.ChargeMax || SatietyMax != other.SatietyMax
            || ChargeEfficiency != other.ChargeEfficiency
            || UnbalanceAccrueEfficiency != other.UnbalanceAccrueEfficiency
            || UnbalanceReduceNatur != other.UnbalanceReduceNatur
            || UnbalanceReset != other.UnbalanceReset
            || TenacityRecoverSpeed != other.TenacityRecoverSpeed
            || TenacityResetTime != other.TenacityResetTime
            || !string.Equals(Source, other.Source, StringComparison.Ordinal)
            || Values.Count != other.Values.Count)
            return false;
        foreach (var (key, value) in Values)
            if (!other.Values.TryGetValue(key, out var otherValue) || !value.Equals(otherValue))
                return false;
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(MaxHealth); hash.Add(Attack); hash.Add(Defense);
        hash.Add(CritChance); hash.Add(CritDamage); hash.Add(ChargeMax); hash.Add(SatietyMax);
        hash.Add(ChargeEfficiency); hash.Add(UnbalanceAccrueEfficiency);
        hash.Add(UnbalanceReduceNatur); hash.Add(UnbalanceReset);
        hash.Add(TenacityRecoverSpeed); hash.Add(TenacityResetTime);
        hash.Add(Source, StringComparer.Ordinal);
        hash.Add(Values.Count);
        return hash.ToHashCode();
    }
}

public sealed record CharacterVitals(float HealthPercent, float MaxHealth, float Charge, float Satiety, float SatietyMax);
