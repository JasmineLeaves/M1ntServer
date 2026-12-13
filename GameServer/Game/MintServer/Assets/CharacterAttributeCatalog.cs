using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Nodes;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed record CharacterGrowthDefinition(string BasePack, string LevelPack, string BreakthroughPack);

/// <summary>Native table inputs; a calculation never mutates the shared resource catalog.</summary>
public sealed class CharacterAttributeCatalog
{
    private sealed record Modifier(string Property, float Value, string Operation, int SortKey);
    private sealed record Breakthrough(int MaximumLevel, string ModifyPack);
    private readonly FrozenDictionary<string, FrozenDictionary<string, float>> _bases;
    private readonly FrozenDictionary<string, Modifier[]> _modifiers;
    private readonly FrozenDictionary<string, Breakthrough> _breakthroughs;
    public bool Available { get; }
    public static CharacterAttributeCatalog Empty { get; } = new();

    private CharacterAttributeCatalog()
    {
        _bases = new Dictionary<string, FrozenDictionary<string, float>>().ToFrozenDictionary();
        _modifiers = new Dictionary<string, Modifier[]>().ToFrozenDictionary();
        _breakthroughs = new Dictionary<string, Breakthrough>().ToFrozenDictionary();
    }

    internal CharacterAttributeCatalog(JsonObject basePacks, JsonObject modifyPacks, JsonObject breakthroughs)
    {
        _bases = basePacks.ToFrozenDictionary(row => row.Key, row => ReadBase(row.Key, row.Value), StringComparer.OrdinalIgnoreCase);
        _modifiers = modifyPacks.ToFrozenDictionary(row => row.Key, row => ReadModifiers(row.Key, row.Value), StringComparer.OrdinalIgnoreCase);
        _breakthroughs = breakthroughs.ToFrozenDictionary(row => row.Key, row =>
        {
            var maximum = row.Value?["MaxCharacterLevel"]?.GetValue<int>()
                ?? throw Error(row.Key, "missing MaxCharacterLevel");
            if (maximum <= 0) throw Error(row.Key, "invalid maximum level");
            return new Breakthrough(maximum, Text(row.Value, "ModifyPackID", row.Key));
        }, StringComparer.OrdinalIgnoreCase);
        Available = true;
    }

    public CharacterAttributes Calculate(CharacterDefinition character, uint level, uint breakthroughLevel,
        IReadOnlyList<EffectModifier>? permanentModifiers = null)
    {
        if (level is 0 or > int.MaxValue || breakthroughLevel > int.MaxValue)
            throw Error(character.Key, "invalid level or breakthrough stage");
        if (!Available)
        {
            if (permanentModifiers is { Count: > 0 }) throw Error(character.Key, "awaken calculation requires native base tables");
            return CharacterAttributes.ServerDefaults;
        }
        var growth = character.Growth ?? throw Error(character.Key, "missing native character pack references");
        if (!_bases.TryGetValue(growth.BasePack, out var basePack)) throw Error(character.Key, $"missing base pack {growth.BasePack}");
        var stageName = growth.BreakthroughPack + "_" + breakthroughLevel.ToString(CultureInfo.InvariantCulture);
        if (!_breakthroughs.TryGetValue(stageName, out var stage)) throw Error(character.Key, $"missing breakthrough row {stageName}");
        if (level > stage.MaximumLevel) throw Error(character.Key, $"level {level} exceeds saved stage {breakthroughLevel} cap {stage.MaximumLevel}");
        var values = basePack.ToDictionary(StringComparer.Ordinal);
        foreach (var required in new[] { "HPMaxBase", "AtkBase", "DefBase" })
            if (!values.ContainsKey(required)) throw Error(growth.BasePack, $"missing {required}");
        var levelName = growth.LevelPack + "_" + level.ToString(CultureInfo.InvariantCulture);
        Apply(values, levelName, required: true);
        // The reference has no stage-zero delta row; later saved stages must resolve their delta.
        if (stage.ModifyPack != "None" && stage.ModifyPack.Length != 0)
            Apply(values, stage.ModifyPack, required: breakthroughLevel != 0);
        foreach (var group in (permanentModifiers ?? []).GroupBy(modifier => modifier.Attribute, StringComparer.Ordinal))
        {
            if (!values.TryGetValue(group.Key, out var value)) throw Error(character.Key, "unsupported awaken attribute " + group.Key);
            var modifiers = group.ToArray();
            var replace = modifiers.LastOrDefault(modifier => modifier.Operation == EffectModifierOperation.Override);
            if (replace != null) value = checked((float)replace.Magnitude);
            else
            {
                var add = modifiers.Where(modifier => modifier.Operation == EffectModifierOperation.AddBase).Sum(modifier => modifier.Magnitude);
                var multiply = 1 + modifiers.Where(modifier => modifier.Operation == EffectModifierOperation.MultiplyAdditive).Sum(modifier => modifier.Magnitude - 1);
                var divide = 1 + modifiers.Where(modifier => modifier.Operation == EffectModifierOperation.DivideAdditive).Sum(modifier => modifier.Magnitude - 1);
                if (Math.Abs(divide) < 1e-12) throw Error(character.Key, "awaken division by zero");
                var resultValue = (value + add) * multiply / divide;
                foreach (var modifier in modifiers.Where(modifier => modifier.Operation == EffectModifierOperation.MultiplyCompound)) resultValue *= modifier.Magnitude;
                resultValue += modifiers.Where(modifier => modifier.Operation == EffectModifierOperation.AddFinal).Sum(modifier => modifier.Magnitude);
                value = (float)resultValue;
            }
            if (!float.IsFinite(value)) throw Error(character.Key, "nonfinite awaken modifier result");
            values[group.Key] = value;
        }
        float Value(string name) => values.GetValueOrDefault(name);
        float Total(string name) => Value(name + "Base") * (1 + Value(name + "Up")) + Value(name + "Add");
        var result = new CharacterAttributes
        {
            MaxHealth = Total("HPMax"), Attack = Total("Atk"), Defense = Total("Def"),
            CritChance = Value("CritBase") + Value("CritAdd"), CritDamage = Value("CritDamageBase") + Value("CritDamageAdd"),
            ChargeMax = Value("ChargeMax"), SatietyMax = Value("SatietyMax"), ChargeEfficiency = Value("ChargeGetEfficiencyBase"),
            UnbalanceAccrueEfficiency = Value("UnbalAccrueEfficiencyBase"), UnbalanceReduceNatur = Value("UnbalReduceNatur"),
            UnbalanceReset = Value("UnbalReduceReset"), TenacityRecoverSpeed = Value("TenacityRecoverSpeed"),
            TenacityResetTime = Value("TenacityResetTime"), Source = $"native-tables:{growth.BasePack}/{levelName}/{stageName}"
        };
        var totals = new[] { result.MaxHealth, result.Attack, result.Defense, result.CritChance, result.CritDamage,
            result.ChargeMax, result.SatietyMax, result.ChargeEfficiency, result.UnbalanceAccrueEfficiency,
            result.UnbalanceReduceNatur, result.UnbalanceReset, result.TenacityRecoverSpeed, result.TenacityResetTime };
        if (totals.Any(value => !float.IsFinite(value) || value < 0) || result.MaxHealth <= 0)
            throw Error(character.Key, "invalid calculated attribute totals");
        return result;
    }

    private void Apply(Dictionary<string, float> values, string name, bool required)
    {
        if (!_modifiers.TryGetValue(name, out var pack))
        {
            if (required) throw Error(name, "missing modification pack");
            return;
        }
        foreach (var modifier in pack)
        {
            var previous = values.GetValueOrDefault(modifier.Property);
            var next = modifier.Operation switch
            {
                "MODIFY_MODOP_ADDITIVE" => previous + modifier.Value,
                "MODIFY_MODOP_DECREMENT" => previous - modifier.Value,
                "MODIFY_MODOP_OVERRIDE" => modifier.Value,
                "MODIFY_MODOP_MAX" => Math.Max(previous, modifier.Value),
                _ => throw Error(name, "unsupported modification operation")
            };
            if (!float.IsFinite(next)) throw Error(name, "nonfinite modification result");
            values[modifier.Property] = next;
        }
    }

    private static FrozenDictionary<string, float> ReadBase(string name, JsonNode? row)
    {
        if (row is not JsonObject fields) throw Error(name, "invalid base pack");
        var values = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field.Value is JsonValue value && value.TryGetValue<float>(out var number))
            {
                if (!float.IsFinite(number)) throw Error(name, $"nonfinite {field.Key}");
                values.Add(field.Key, number);
            }
        }
        return values.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static Modifier[] ReadModifiers(string name, JsonNode? row)
    {
        if (row?["ConditionArray"] is { } conditions && conditions is not JsonArray { Count: 0 })
            throw Error(name, "conditional attribute packs are not implemented");
        var list = row?["ModifyData"] as JsonArray ?? throw Error(name, "missing ModifyData");
        return list.Select(entry =>
        {
            var property = Text(entry, "PropName", name);
            var value = entry?["PropValue"]?.GetValue<float>() ?? throw Error(name, "missing PropValue");
            var operation = entry?["ModifierOp"] is JsonObject captured
                ? captured["name"]?.GetValue<string>() : entry?["ModifierOp"]?.GetValue<string>();
            operation = operation?.Split("::")[^1];
            if (property.Length == 0 || !float.IsFinite(value) || operation is not ("MODIFY_MODOP_ADDITIVE"
                or "MODIFY_MODOP_DECREMENT" or "MODIFY_MODOP_OVERRIDE" or "MODIFY_MODOP_MAX"))
                throw Error(name, "invalid attribute or unknown modification operation");
            return new Modifier(property, value, operation, entry?["SortKey"]?.GetValue<int>() ?? 0);
        }).OrderBy(modifier => modifier.SortKey).ToArray();
    }

    internal static string Text(JsonNode? row, string field, string source) => row?[field]?.GetValue<string>()
        ?? throw Error(source, $"missing {field}");
    private static InvalidDataException Error(string source, string reason) => new($"Character attributes {source}: {reason}.");
}
