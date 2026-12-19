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
    /// Native DamageExecutionCalculation formula aligned with HTGame client analysis.
    /// True damage (element == 7) bypasses damage-up multipliers, resistance, and defense mitigation.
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
        double defenseScale = DefenseScale)
    {
        var baseDamage = (def * defRate)
            + (atk * ((rangeFalloff * atkRate) * (1.0 + skillDmgMult) + skillDmgAdd))
            + (maxHp * hpRate)
            + skillExtraDmg;
        if (baseDamage <= 0) return 0;
        var critMult = crit ? (1.0 + Math.Max(0, critDamage)) * (1.0 + reactionCritBonus) : 1.0;
        if (element == 7) return Math.Max(0, baseDamage * critMult);
        var elemBonus = Math.Max(0, 1.0 + genericDmgUp + elemDmgUp);
        var netResist = targetResist - attackerPen;
        var resistMult = netResist >= 1.0 ? 0.0 : Math.Clamp(1.0 - netResist, 0.0, 2.0);
        var effectiveDef = Math.Max(0, (1.0 - defIgnore) * targetDef);
        var scale = defenseScale > 0 ? defenseScale : DefenseScale;
        var defMult = scale / (effectiveDef + scale);
        return Math.Max(0, baseDamage * elemBonus * resistMult * defMult * critMult);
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
