using System.Collections.Frozen;
using System.Text.Json.Nodes;

namespace MintServer.GameData.Loaders;

public sealed partial class GameAssets
{
    private static readonly HashSet<string> SupportedExecutions = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Script/HTGame.DamageExecutionCalculation",
        "/Script/HTGame.CurrentHPDamageExecution",
        "/Script/HTGame.FixedDamageExecution",
        "/Script/HTGame.MaxHPDamageExecution",
        "/Script/HTGame.ChargeExecution",
        "/Script/HTGame.UnbalExecution",
        "/Script/HTGame.HeterochromeExecution",
        "/Script/HTGame.StrengthExecution",
        "/Script/HTGame.CustomReplyHealthExecution",
        "/Script/HTGame.DamageRecoverHPExecution",
        "/Script/HTGame.FoodReplyHealthExecution",
        "/Script/HTGame.MaxHPRecoverHPExecution",
        "/Script/HTGame.ReliveExecution",
        "/Script/HTGame.SkillEffectExecution",
        "/Script/HTGame.FadiaTransferDamageExecution",
        "/Script/HTGame.StowageTussleDirectHealExecution",
        "/Script/HTGame.VehicleCollisionDamageExecution",
        "/Script/HTGame.DrivingCollisionDamageExecution",
        "/Script/HTGame.VehicleSkillDamageExecution",
        "/Game/Blueprints/Abilities/Calculation/ChiiChan/BP_ChiiChanCostCoinDamExecution.BP_ChiiChanCostCoinDamExecution_C",
        "/Game/Blueprints/Abilities/Calculation/ChiiChan/BP_ChiiChanExtraDamExecution.BP_ChiiChanExtraDamExecution_C",
        "/Game/Blueprints/Abilities/Player/Ability_004_Lacrimosa/Upgrade/Level5/BP_LacrimosaCureLevel5Execution.BP_LacrimosaCureLevel5Execution_C",
        "/Game/Blueprints/Abilities/Buff/Level/WXM/Ginger/GA/GE/BP_GingerbreadDuelDamageExecution.BP_GingerbreadDuelDamageExecution_C",
    };

    private static CombatCatalog LoadCombat(IReadOnlyList<DumpBody> bodies,
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables,
        CurveTableCatalog curves, IReadOnlyDictionary<string, DumpBody> byObject)
    {
        var skillDamageRows = tables.Where(pair => pair.Key.EndsWith(".DT_SkillDamageData", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Rows).FirstOrDefault();
        var effects = new Dictionary<string, EffectDefinition>(StringComparer.OrdinalIgnoreCase);
        var abilities = new Dictionary<string, AbilityCombatDefinition>(StringComparer.OrdinalIgnoreCase);
        var diagnostics = new List<string>();
        var abilityCosts = ReadAbilityCostRows(tables);

        foreach (var body in bodies.Where(body => body.Default))
        {
            var values = body.Values;
            if (Field(values, "DurationPolicy") is not { } durationPolicy) continue;
            var reasons = new List<string>();
            var duration = (EffectDuration)EnumValue(durationPolicy);
            double? seconds = duration == EffectDuration.Timed ? DurationMagnitude(Field(values, "DurationMagnitude"), curves) : 0;
            var period = Scalar(Field(values, "Period"), curves);
            if (seconds == null) reasons.Add("unresolved duration magnitude");
            if (period == null) reasons.Add("unresolved period curve");

            var executions = new List<EffectExecutionDefinition>();
            var skillParams = (Field(values, "SkillEffectParam") as JsonArray ?? [])
                .Select(n => n is JsonValue pv && pv.TryGetValue<double>(out var f) ? f : 0.0)
                .ToArray();
            var effectId = DefaultClass(body.Object);
            foreach (var ex in Field(values, "Executions") as JsonArray ?? [])
            {
                if (ex is not JsonObject exObj) continue;
                var calcClass = Reference(exObj["CalculationClass"]);
                if (calcClass == null) continue;
                executions.Add(BuildExecutionDefinition(calcClass, effectId, skillParams, exObj, skillDamageRows, curves));
                if (!SupportedExecutions.Contains(calcClass))
                    reasons.Add("native damage execution formula");
            }

            if ((Field(values, "ApplicationRequirements") as JsonArray)?.Count > 0) reasons.Add("native application requirement");
            if (Scalar(Field(values, "ChanceToApplyToTarget"), curves) is { } chance && chance != 1) reasons.Add("probabilistic application");
            var modifiers = new List<EffectModifier>();
            foreach (var modifier in Field(values, "Modifiers") as JsonArray ?? [])
            {
                var amount = Magnitude(modifier?["ModifierMagnitude"], curves);
                var attribute = modifier?["Attribute"]?["AttributeName"]?.GetValue<string>();
                var operation = EnumValue(modifier?["ModifierOp"]);
                if (amount == null || string.IsNullOrEmpty(attribute) || operation is < 0 or > 5)
                    reasons.Add("unresolved attribute modifier");
                else modifiers.Add(new(attribute, (EffectModifierOperation)operation, amount.Value));
            }
            var id = DefaultClass(body.Object);
            effects[id] = new(id, duration, seconds ?? 0, period ?? 0,
                Field(values, "bExecutePeriodicEffectOnApplication")?.GetValue<bool>() ?? true,
                EnumValue(Field(values, "StackingType")), Field(values, "StackLimitCount")?.GetValue<int>() ?? 0,
                EnumValue(Field(values, "StackDurationRefreshPolicy")) == 0,
                EnumValue(Field(values, "StackPeriodResetPolicy")) == 0,
                EnumValue(Field(values, "StackExpirationPolicy")), modifiers,
                Tags(Field(values, "InheritableOwnedTagsContainer")?["CombinedTags"]),
                Tags(Field(values, "InheritableBlockedAbilityTagsContainer")?["CombinedTags"]),
                Tags(Field(values, "ApplicationTagRequirements")?["RequireTags"]),
                Tags(Field(values, "ApplicationTagRequirements")?["IgnoreTags"]),
                Tags(Field(values, "RemoveGameplayEffectsWithTags")?["CombinedTags"]),
                reasons.Count == 0 ? null : string.Join(", ", reasons.Distinct()))
            {
                Executions = executions.AsReadOnly(),
            };
        }
        // Filter once instead of scanning every world object and allocating a prefix per match attempt.
        var effectComponents = bodies.Where(child => string.Equals(child.Class,
            "/Script/HTGame.HTGAComponent_AddOrRemoveGE", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var body in bodies.Where(body => body.Default && Field(body.Values, "MontageToPlays") != null))
        {
            var id = DefaultClass(body.Object);
            var tags = Tags(Field(body.Values, "CooldownTags"));
            var duration = Field(body.Values, "CooldownDuration");
            var cooldown = tags.Count == 0 ? 0 : Scalar(duration, curves);
            var costs = new List<EffectModifier>();
            var unknownCosts = new List<string>();
            foreach (var node in Field(body.Values, "AdditionalCosts") as JsonArray ?? [])
            {
                var reference = Reference(node);
                if (reference == null) continue;
                if (!byObject.TryGetValue(reference, out var costBody))
                {
                    unknownCosts.Add(reference);
                    continue;
                }
                if (Field(costBody.Values, "Amount") is JsonValue amount && amount.TryGetValue<double>(out var number))
                {
                    var attribute = Field(costBody.Values, "AttributeName")?.GetValue<string>();
                    if (attribute == null) unknownCosts.Add(reference);
                    else costs.Add(new(attribute, EffectModifierOperation.AddBase, -number));
                    continue;
                }
                if (TryResolveTableCost(id, costBody.Class, costBody.Values, abilityCosts, out var tableModifier, out var resolvedZero))
                {
                    if (!resolvedZero && tableModifier != null) costs.Add(tableModifier);
                    continue;
                }
                // Uncaptured or unsupported native cost classes never fall back to guessed amounts.
                unknownCosts.Add(reference);
            }
            var start = new List<string>();
            var end = new List<string>();
            var prefix = body.Object + ".";
            foreach (var child in effectComponents.Where(child => child.Object.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                start.AddRange(References(Field(child.Values, "ActivatedAddGEs")));
                end.AddRange(References(Field(child.Values, "EndAbilityRemoveGEs")));
            }
            var events = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var ownerEvents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in Field(body.Values, "EffectContainerMap") as JsonArray ?? [])
            {
                var name = node?["key"]?["TagName"]?.GetValue<string>();
                if (name != null)
                {
                    events[name] = References(node?["value"]?["TargetGameplayEffectClasses"]);
                    if (Reference(node?["value"]?["TargetType"]) == "/Script/HTGame.HTGATargetType_UseOwner") ownerEvents.Add(name);
                }
            }
            if (cooldown == null) diagnostics.Add($"{id}: cooldown curve is not captured.");
            if (unknownCosts.Count > 0) diagnostics.Add($"{id}: native cost amount is not captured.");
            abilities[id] = new(id, cooldown, tags, costs, start, end, events,
                unknownCosts.Count == 0 ? null : string.Join(", ", unknownCosts))
            {
                OwnerEvents = ownerEvents,
                CooldownCurve = tags.Count != 0 && cooldown != null ? ReadCooldownCurve(duration, curves) : null
            };
        }
        return new(effects.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), abilities.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), diagnostics);
    }

    private static Dictionary<string, (double Charge, double Strength)> ReadAbilityCostRows(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)>? tables)
    {
        var result = new Dictionary<string, (double Charge, double Strength)>(StringComparer.OrdinalIgnoreCase);
        if (tables == null) return result;
        var matches = tables.Where(pair => pair.Key.EndsWith(".DT_GameplayAbilityCostData", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1) throw Error(matches[0].Value.File, "Expected at most one DT_GameplayAbilityCostData table");
        if (matches.Length == 0) return result;
        var (rows, file) = matches[0].Value;
        foreach (var row in rows)
        {
            if (row.Value is not JsonObject values) throw Error(file, $"Ability cost row {row.Key} has no values");
            if (values["GACost"] is not JsonValue chargeNode || !chargeNode.TryGetValue<double>(out var charge) || !double.IsFinite(charge) || charge < 0
                || values["GAStrengthCost"] is not JsonValue strengthNode || !strengthNode.TryGetValue<double>(out var strength) || !double.IsFinite(strength) || strength < 0)
                throw Error(file, $"Ability cost row {row.Key} has invalid cost values");
            if (!result.TryAdd(row.Key, (charge, strength)))
                throw Error(file, $"Duplicate ability cost row {row.Key}");
        }
        return result;
    }

    private static bool TryResolveTableCost(string abilityId, string costClass, JsonObject? costValues,
        IReadOnlyDictionary<string, (double Charge, double Strength)> abilityCosts,
        out EffectModifier? modifier, out bool resolvedZero)
    {
        modifier = null;
        resolvedZero = false;
        // Only a captured zero is free. Other native cost classes remain unsupported.
        if (costClass == "/Script/HTGame.HTAbilityDefendAthenaEnergyCost")
        {
            if (Field(costValues, "SkillCostValue") is not JsonValue value || !value.TryGetValue<double>(out var val)
                || !double.IsFinite(val) || val < 0) return false;
            if (val == 0) resolvedZero = true;
            else modifier = new("Charge", EffectModifierOperation.AddBase, -val);
            return true;
        }
        var attribute = costClass switch
        {
            "/Script/HTGame.HTAbilityChargeCost" => "Charge",
            "/Script/HTGame.HTAbilityStrengthCost" => "Strength",
            _ => null
        };
        if (attribute == null) return false;
        var rowKey = abilityId[(abilityId.LastIndexOf('.') + 1)..];
        if (rowKey.EndsWith("_C", StringComparison.Ordinal)) rowKey = rowKey[..^2];
        if (!abilityCosts.TryGetValue(rowKey, out var row)) return false;
        var amount = attribute == "Charge" ? row.Charge : row.Strength;
        if (amount == 0)
        {
            resolvedZero = true;
            return true;
        }
        modifier = new(attribute, EffectModifierOperation.AddBase, -amount);
        return true;
    }

    private static string DefaultClass(string value)
    {
        var separator = value.LastIndexOf('.');
        return separator >= 0 && value[(separator + 1)..].StartsWith("Default__", StringComparison.Ordinal)
            ? value[..(separator + 1)] + value[(separator + 10)..] : value;
    }

    private static int EnumValue(JsonNode? value) => value switch
    {
        JsonObject obj when obj["value"] is JsonValue jv && jv.TryGetValue<int>(out var iv) => iv,
        JsonValue jv when jv.TryGetValue<int>(out var iv) => iv,
        _ => 0,
    };

    private static Func<uint, double?>? ReadCooldownCurve(JsonNode? value, CurveTableCatalog curves)
    {
        if (value is not JsonObject obj || obj["curve"] is not JsonObject curve
            || Reference(curve["CurveTable"]) is not { } path || curve["RowName"]?.GetValue<string>() is not { } row)
            return null;
        // Capture the catalog and scalar inputs only, not the dump's JSON tree.
        var scale = obj["Value"]?.GetValue<double>() ?? 1.0;
        return level => scale * curves.Evaluate(path, row, level);
    }

    private static double? Scalar(JsonNode? value, CurveTableCatalog? curves = null)
    {
        if (value is JsonValue rawVal && rawVal.TryGetValue<double>(out var rawD)) return rawD;
        if (value is not JsonObject obj) return null;
        if (obj["RegistryType"] is JsonObject reg && reg["Name"] is JsonValue rnv && rnv.TryGetValue<string>(out var registry) && registry != "None")
            return null;
        if (obj["curve"] is JsonObject curveNode && Reference(curveNode["CurveTable"]) is { } tablePath)
        {
            var rowName = curveNode["RowName"] is JsonValue rowVal && rowVal.TryGetValue<string>(out var rn) ? rn : null;
            if (curves == null) return null;
            var evaluated = curves.Evaluate(tablePath, rowName, 1.0);
            if (!evaluated.HasValue) return null;
            var scale = obj["Value"] is JsonValue sv && sv.TryGetValue<double>(out var s) ? s : 1.0;
            return scale * evaluated.Value;
        }
        return obj["Value"] is JsonValue vv && vv.TryGetValue<double>(out var vd) ? vd : null;
    }

    private static double? DurationMagnitude(JsonNode? value, CurveTableCatalog? curves)
    {
        if (value is not JsonObject obj) return null;
        var calcType = EnumValue(obj["MagnitudeCalculationType"]);
        if (calcType == 0)
            return Scalar(obj["ScalableFloatMagnitude"], curves);
        if (calcType == 2 && obj["CustomMagnitude"] is JsonObject cm
            && Reference(cm["CalculationClassMagnitude"]) == "/Script/HTGame.CooldownModMagnitudeCalculation")
            return 0;
        return null;
    }

    private static double? Magnitude(JsonNode? value, CurveTableCatalog? curves = null) =>
        value is JsonObject obj && EnumValue(obj["MagnitudeCalculationType"]) == 0
            ? Scalar(obj["ScalableFloatMagnitude"], curves)
            : null;

    private static HashSet<string> Tags(JsonNode? value)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        static void Collect(JsonArray? arr, HashSet<string> dest)
        {
            if (arr == null) return;
            foreach (var node in arr)
            {
                string? tag = node switch
                {
                    JsonObject obj when obj["TagName"] is JsonValue tv && tv.TryGetValue<string>(out var ts) => ts,
                    JsonValue jv when jv.TryGetValue<string>(out var js) => js,
                    _ => null,
                };
                if (!string.IsNullOrEmpty(tag) && tag != "None")
                    dest.Add(tag);
            }
        }
        if (value is JsonObject vo)
            Collect(vo["GameplayTags"] as JsonArray, tags);
        else if (value is JsonArray va)
            Collect(va, tags);
        return tags;
    }
    private static EffectExecutionDefinition BuildExecutionDefinition(
        string calcClass,
        string effectId,
        double[] skillParams,
        JsonObject exObj,
        JsonObject? skillDamageRows,
        CurveTableCatalog? curves)
    {
        var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmNode in exObj["CalculationModifiers"] as JsonArray ?? [])
        {
            if (cmNode is not JsonObject cmObj) continue;
            var attrName = cmObj["CapturedAttribute"]?["AttributeToCapture"]?["AttributeName"] is JsonValue av && av.TryGetValue<string>(out var an)
                ? an : null;
            if (string.IsNullOrWhiteSpace(attrName)) continue;
            var mag = Magnitude(cmObj["ModifierMagnitude"], curves);
            if (!mag.HasValue) continue;
            var op = EnumValue(cmObj["ModifierOp"]);
            // EGameplayModOp: 0=Additive/AddBase, 1=Multiply, 3=Override
            named[attrName] = op == 3 ? mag.Value : named.GetValueOrDefault(attrName) + mag.Value;
        }

        double atkRate = 0, defRate = 0, hpRate = 0, chargeAdd = 0, unbal = 0, hetero = 0, fixedCrit = 0;
        int elem = (int)Math.Round(named.GetValueOrDefault("ExecutionDamageType"));
        double[] atkByLvl = [], defByLvl = [], hpByLvl = [];
        string? abilityId = null;

        if (skillDamageRows != null)
        {
            var shortName = effectId[(effectId.LastIndexOf('.') + 1)..];
            if (shortName.StartsWith("Default__", StringComparison.Ordinal)) shortName = shortName[9..];
            if (shortName.EndsWith("_C", StringComparison.Ordinal)) shortName = shortName[..^2];
            JsonObject? dmgRow = null;
            if (skillDamageRows[shortName] is JsonObject exactRow) dmgRow = exactRow;
            else
            {
                foreach (var kv in skillDamageRows)
                {
                    if (string.Equals(kv.Key, shortName, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonObject ciRow)
                    {
                        dmgRow = ciRow;
                        break;
                    }
                }
            }
            if (dmgRow != null)
            {
                abilityId = dmgRow["GAName"]?.GetValue<string>();
                if (dmgRow["DamageTypeEX"] is { } dtNode) elem = EnumValue(dtNode);
                if (dmgRow["ChargeAdd"] is JsonValue cv && cv.TryGetValue<double>(out var ca)) chargeAdd = ca;
                if (dmgRow["UnbalValue"] is JsonValue uv && uv.TryGetValue<double>(out var ua)) unbal = ua;
                if (dmgRow["HeterochromeAdd"] is JsonValue hv && hv.TryGetValue<double>(out var ha)) hetero = ha;
                if (dmgRow["FixedCritRate"] is JsonValue fcv && fcv.TryGetValue<double>(out var fc)) fixedCrit = fc;
                atkByLvl = ReadDoubleArray(dmgRow["AtkRateBaseArray"]);
                defByLvl = ReadDoubleArray(dmgRow["DefRateBaseArray"]);
                hpByLvl = ReadDoubleArray(dmgRow["HPRateBaseArray"]);
                if (atkByLvl.Length > 0) atkRate = atkByLvl[0];
                if (defByLvl.Length > 0) defRate = defByLvl[0];
                if (hpByLvl.Length > 0) hpRate = hpByLvl[0];
            }
        }

        return new EffectExecutionDefinition(calcClass, skillParams)
        {
            NamedParams = named,
            AtkRate = atkRate,
            DefRate = defRate,
            HpRate = hpRate,
            ElementType = elem,
            ChargeAdd = chargeAdd,
            UnbalValue = unbal,
            HeterochromeAdd = hetero,
            FixedCritRate = fixedCrit,
            AbilityId = abilityId,
            AtkRateByLevel = atkByLvl,
            DefRateByLevel = defByLvl,
            HpRateByLevel = hpByLvl,
        };
    }

    private static double[] ReadDoubleArray(JsonNode? node)
    {
        if (node is not JsonArray arr || arr.Count == 0) return [];
        var list = new double[arr.Count];
        for (int i = 0; i < arr.Count; i++)
            list[i] = arr[i] is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : double.NaN;
        return list;
    }

    private static string[] References(JsonNode? value) => (value as JsonArray ?? [])
        .Select(Reference).Where(reference => reference != null).Select(reference => reference!).ToArray();
}
