namespace MintServer.GameServer.Game.MintServer.State;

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

    // Preserve the existing sandbox behavior when the complete native table set is absent.
    // These authored defaults are never labelled as captured character growth.
    public static CharacterAttributes ServerDefaults { get; } = new()
    {
        MaxHealth = 1000, Attack = 75, Defense = 60, CritChance = 0.05F, CritDamage = 0.5F,
        ChargeMax = 100, SatietyMax = 100, ChargeEfficiency = 1, UnbalanceAccrueEfficiency = 1,
        UnbalanceReduceNatur = 100, UnbalanceReset = 200, TenacityRecoverSpeed = 10, TenacityResetTime = 3,
        Source = "server-defaults: native base/growth/breakthrough tables unavailable"
    };

    public CharacterVitals InitialVitals => new(1, MaxHealth, ChargeMax, SatietyMax, SatietyMax);

    public float ReplicatedValue(string field) => field[..field.LastIndexOf('_')] switch
    {
        "hp_max" => MaxHealth, "atk" => Attack, "def" => Defense,
        "crit" => CritChance, "crit_damage" => CritDamage,
        "charge_max" => ChargeMax, "charge_get_efficiency" => ChargeEfficiency,
        "unbal_accrue_efficiency" => UnbalanceAccrueEfficiency, "unbal_reduce_natur" => UnbalanceReduceNatur,
        "tenacity_recover_speed" => TenacityRecoverSpeed, "tenacity_reset_time" => TenacityResetTime,
        "satiety_max" => SatietyMax,
        _ => throw new InvalidDataException($"Unsupported character attribute projection: {field}")
    };
}

public sealed record CharacterVitals(float HealthPercent, float MaxHealth, float Charge, float Satiety, float SatietyMax);
