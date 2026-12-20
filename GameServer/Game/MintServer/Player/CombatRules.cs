using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

// Rules for MintServer sparring only. Native DamageExecutionCalculation uses a separate catalog.
internal static class CombatRules
{
    internal const double DefenseScale = 100;

    internal static double Damage(double attack, double multiplier, double defense, double critChance,
        double critBonus, double damageBonus, double resistance, double roll)
    {
        var critical = roll < Math.Clamp(critChance, 0, 1) ? 1 + Math.Max(0, critBonus) : 1;
        return Math.Max(0, attack) * multiplier * Math.Max(0, 1 + damageBonus) * critical
            * (DefenseScale / (DefenseScale + Math.Max(0, defense)))
            * (1 - Math.Clamp(resistance, -1, 0.9));
    }

    /// <summary>
    /// Native DamageExecutionCalculation formula aligned with HTGame 1.5.x decompilation
    /// (UDamageExecutionCalculation @ 0x1477dc280) and 1.6.5 BP_HTAbilityDataAssetSet constants.
    /// DAMAGE_TYPE_PSYCHICALLY (7) skips defense mitigation while retaining element damage-up and resistance.
    /// DAMAGE_TYPE_TRUE (8) skips elemental damage-up switch and resistance table in 1.5.x control flow.
    /// </summary>
    internal static double CalculateNativeDamage(
        double atk,
        double atkRate,
        double def,
        double defRate,
        double maxHp,
        double hpRate,
        double skillExtraDmg = 0,
        double skillDmgMult = 0,
        double skillDmgAdd = 0,
        double rangeFalloff = 1.0,
        double genericDmgUp = 0,
        double elemDmgUp = 0,
        int element = 0,
        double targetResist = 0,
        double attackerPen = 0,
        double targetDef = 0,
        double defIgnore = 0,
        bool crit = false,
        double critDamage = 0,
        double reactionCritBonus = 0,
        double? defenseScale = null,
        double targetImmu = 0,
        int attackerLevel = 1,
        int targetLevel = 1,
        bool applyLevelSuppress = false,
        double ftAtkRateCoeff = 1.0,
        int damageSourceCategory = 0,
        double fixedCritRate = 0,
        double finalDamageUp = 0,
        double targetDamageTakenMult = 1.0,
        double reactionGeneralDamageUp = 0,
        double? reactionBaseDamage = null,
        int produceReactionType = 0,
        double randomRoll = 0.5,
        double damageMultiplierCount = 1.0,
        CombatCalculationConfig? config = null,
        bool applyNativeRounding = true)
    {
        var cfg = config ?? CombatCalculationConfig.Default;
        var levelSuppress = applyLevelSuppress ? cfg.LevelSuppress.Evaluate(attackerLevel - targetLevel) : 1.0;
        var rawAtkRate = atkRate * ftAtkRateCoeff * levelSuppress;
        var finalAtkRate = cfg.ClampProp("AtkRateBase", (rangeFalloff * rawAtkRate) * (1.0 + skillDmgMult) + skillDmgAdd);
        var finalDefRate = cfg.ClampProp("DefRateBase", defRate);
        var finalHpRate = cfg.ClampProp("HPRateBase", hpRate);
        var baseDamage = (def * finalDefRate) + (atk * finalAtkRate) + (maxHp * finalHpRate) + skillExtraDmg;
        var isReaction = damageSourceCategory == 7;
        var effectiveBase = isReaction && reactionBaseDamage.HasValue ? reactionBaseDamage.Value : baseDamage;
        if (effectiveBase <= 0) return 0;

        var dmgUpMult = isReaction ? 1.0 : (1.0 + genericDmgUp + (element is >= 0 and <= 7 ? elemDmgUp : 0.0));
        var defMult = CalculateDefenseMultiplier(element, targetDef, defIgnore, attackerLevel, cfg, defenseScale);
        var resistMult = CalculateResistanceMultiplier(element, targetResist, attackerPen, targetImmu, cfg);
        var critMult = isReaction && fixedCritRate <= 0
            ? 1.0
            : (crit ? (1.0 + Math.Max(0, critDamage)) * (1.0 + reactionCritBonus) : 1.0);
        var reactionScale = isReaction ? (1.0 + reactionGeneralDamageUp) : 1.0;
        var finalAndTargetMult = (1.0 + finalDamageUp) * Math.Max(targetDamageTakenMult, 1.0) * (damageMultiplierCount * reactionScale);
        var randomMult = cfg.FloatCoeff1 != 0.0
            ? 1.0 + (2.0 * Math.Clamp(randomRoll, 0.0, 1.0) - 1.0) * cfg.FloatCoeff1
            : 1.0;

        double total;
        if (isReaction)
        {
            if (element == 7)
                total = effectiveBase * finalAndTargetMult * resistMult;
            else if (produceReactionType == 1)
                total = effectiveBase * finalAndTargetMult * resistMult * defMult;
            else if (produceReactionType == 3)
                total = effectiveBase * finalAndTargetMult * resistMult * defMult * critMult;
            else
                total = effectiveBase * finalAndTargetMult * resistMult * defMult * critMult * dmgUpMult * randomMult;
        }
        else
        {
            total = (effectiveBase * critMult) * dmgUpMult * defMult * resistMult * finalAndTargetMult * randomMult;
        }

        return applyNativeRounding ? ClampNativeDamage(total, cfg) : Math.Max(0, total);
    }

    internal static double CalculateDefenseMultiplier(
        int element,
        double targetDef,
        double defIgnore,
        int attackerLevel,
        CombatCalculationConfig? config = null,
        double? defenseScaleOverride = null)
    {
        // Matches sub_1477E1510 and UDamageExecutionCalculation line 435: only DamageTypeEX == 7 bypasses defense.
        if (element == 7) return 1.0;
        var cfg = config ?? CombatCalculationConfig.Default;
        var effectiveDef = Math.Max(0.0, (1.0 - defIgnore) * targetDef);
        var levelFactor = defenseScaleOverride is { } overrideScale && overrideScale > 0
            ? overrideScale
            : Math.Max(1, attackerLevel) * cfg.DefCoeff1 + cfg.DefCoeff2;
        var denom = effectiveDef + levelFactor;
        return denom > 0.0 ? levelFactor / denom : 1.0;
    }

    internal static double CalculateResistanceMultiplier(
        int element,
        double targetResist,
        double attackerPen,
        double targetImmu = 0,
        CombatCalculationConfig? config = null)
    {
        // Matches sub_1477E4B20 (incl. mid-branch check on un-penetrated targetResist).
        if (element is < 0 or > 7) return 1.0;
        if (Math.Abs(targetImmu) > 1e-8)
            return Math.Abs(targetImmu - 1.0) <= 1e-8 ? 0.0 : 1.0;
        var cfg = config ?? CombatCalculationConfig.Default;
        var netResist = targetResist - attackerPen;
        if (netResist < cfg.ResistCoeff1)
        {
            var denom = netResist * cfg.ResistCoeff4 + cfg.ResistCoeff3;
            return Math.Abs(denom) > 1e-8 ? (1.0 / denom) + cfg.ResistCoeff5 : 1.0;
        }
        if (netResist > cfg.ResistCoeff2)
        {
            var denom = netResist * cfg.ResistCoeff7 + cfg.ResistCoeff6;
            return Math.Abs(denom) > 1e-8 ? (1.0 / denom) + cfg.ResistCoeff8 : 1.0;
        }
        if (cfg.ResistCoeff1 <= targetResist && targetResist <= cfg.ResistCoeff2)
            return 1.0 - netResist;
        return 1.0;
    }

    // Matches sub_1477E6EF0 (DamageSourceCategory == 8): single party member contribution.
    internal static double CalculateUnbalanceBreakMemberDamage(
        double unbalLevelCurveValue,
        double targetUnbalMax,
        double unbalIntensity,
        double unbalDamageUp,
        int memberElement,
        int memberLevel,
        double targetDef,
        double defIgnore,
        double targetResist,
        double attackerPen,
        double targetImmu = 0,
        CombatCalculationConfig? config = null)
    {
        var cfg = config ?? CombatCalculationConfig.Default;
        var maxFactor = cfg.UnbalIntensityCoef2 > 0 ? targetUnbalMax / cfg.UnbalIntensityCoef2 : 1.0;
        var intensityFactor = 1.0 + unbalIntensity + unbalDamageUp;
        var defMult = CalculateDefenseMultiplier(memberElement, targetDef, defIgnore, memberLevel, cfg);
        var resistMult = CalculateResistanceMultiplier(memberElement, targetResist, attackerPen, targetImmu, cfg);
        var total = resistMult * maxFactor * (defMult * intensityFactor * unbalLevelCurveValue);
        return ClampNativeDamage(total, cfg);
    }

    // Matches sub_149ACE410: values with |x| > 1e-8 are floored and clamped to [1, DamageLimit].
    internal static double ClampNativeDamage(double value, CombatCalculationConfig? config = null)
    {
        if (!double.IsFinite(value) || value <= 0.0 || Math.Abs(value) <= 1e-8) return 0.0;
        var cfg = config ?? CombatCalculationConfig.Default;
        return Math.Clamp(Math.Floor(value), 1.0, Math.Max(1.0, cfg.DamageLimit));
    }

    internal static UnrealVector Facing(double yaw)
    {
        var angle = yaw * Math.PI / 180;
        return new(Math.Cos(angle), Math.Sin(angle), 0);
    }

    internal static UnrealVector Along(UnrealVector origin, UnrealVector direction, double distance) =>
        new(origin.X + direction.X * distance, origin.Y + direction.Y * distance, origin.Z + direction.Z * distance);

    internal static double LengthSquared(UnrealVector a, UnrealVector b) =>
        Square(a.X - b.X) + Square(a.Y - b.Y) + Square(a.Z - b.Z);

    internal static UnrealVector Direction(UnrealVector from, UnrealVector to)
    {
        var distance = Math.Sqrt(LengthSquared(from, to));
        return distance == 0 ? default : new((to.X - from.X) / distance, (to.Y - from.Y) / distance, (to.Z - from.Z) / distance);
    }

    // The start of the swept sphere can already be inside a target. Return its first entry time.
    internal static double SphereHit(UnrealVector from, UnrealVector to, UnrealVector center, double radius)
    {
        var x = from.X - center.X;
        var y = from.Y - center.Y;
        var z = from.Z - center.Z;
        var c = Square(x) + Square(y) + Square(z) - Square(radius);
        if (c <= 0) return 0;
        var a = LengthSquared(from, to);
        if (a == 0) return double.PositiveInfinity;
        var b = x * (to.X - from.X) + y * (to.Y - from.Y) + z * (to.Z - from.Z);
        var d = b * b - a * c;
        if (b >= 0 || d < 0) return double.PositiveInfinity;
        var entry = (-b - Math.Sqrt(d)) / a;
        return entry is >= 0 and <= 1 ? entry : double.PositiveInfinity;
    }

    internal static double WallHit(UnrealVector from, UnrealVector to, double radius, IReadOnlyList<CollisionBox> boxes)
    {
        var first = double.PositiveInfinity;
        foreach (var box in boxes)
        {
            var entry = 0.0;
            var exit = 1.0;
            if (Clip(from.X, to.X, box.Minimum.X, box.Maximum.X, radius, ref entry, ref exit)
                && Clip(from.Y, to.Y, box.Minimum.Y, box.Maximum.Y, radius, ref entry, ref exit)
                && Clip(from.Z, to.Z, box.Minimum.Z, box.Maximum.Z, radius, ref entry, ref exit))
            {
                first = Math.Min(first, entry);
            }
        }
        return first;
    }

    private static bool Clip(double start, double finish, double min, double max, double radius,
        ref double entry, ref double exit)
    {
        var delta = finish - start;
        min -= radius;
        max += radius;
        if (delta == 0) return start >= min && start <= max;
        var low = (min - start) / delta;
        var high = (max - start) / delta;
        entry = Math.Max(entry, Math.Min(low, high));
        exit = Math.Min(exit, Math.Max(low, high));
        return entry <= exit;
    }

    private static double Square(double value) => value * value;
}
