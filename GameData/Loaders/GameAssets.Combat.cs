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
        var monsterSkillDamageRows = tables.Where(pair => pair.Key.EndsWith(".DT_MonsterSkillDamageData", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Rows).FirstOrDefault();
        var propLimits = ReadFightPropLimits(tables);
        var ftModifiers = ReadDamageGameplayModifiers(tables);
        var reactionDamages = ReadReactionDamages(tables);
        var effects = new Dictionary<string, EffectDefinition>(StringComparer.OrdinalIgnoreCase);
        var abilities = new Dictionary<string, AbilityCombatDefinition>(StringComparer.OrdinalIgnoreCase);
        var diagnostics = new List<string>();
        var calculationConfig = ReadCombatCalculationConfig(bodies, propLimits, curves, diagnostics);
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
                executions.Add(BuildExecutionDefinition(calcClass, effectId, skillParams, exObj,
                    skillDamageRows, monsterSkillDamageRows, ftModifiers, reactionDamages, curves));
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
        return new(effects.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), abilities.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), diagnostics)
        {
            Calculation = calculationConfig,
            ReactionDamages = reactionDamages.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
        };
    }

    private static Dictionary<string, CombatPropLimit> ReadFightPropLimits(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables)
    {
        var result = new Dictionary<string, CombatPropLimit>(StringComparer.OrdinalIgnoreCase);
        var rows = tables.Where(pair => pair.Key.EndsWith(".DT_SkillFightPropLimit", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Rows).FirstOrDefault();
        if (rows == null) return result;
        foreach (var (name, node) in rows)
        {
            if (node is not JsonObject values) continue;
            if (values["LimitMin"] is JsonValue minNode && minNode.TryGetValue<double>(out var min) && double.IsFinite(min)
                && values["LimitMax"] is JsonValue maxNode && maxNode.TryGetValue<double>(out var max) && double.IsFinite(max)
                && min <= max)
            {
                result[name] = new(min, max);
            }
        }
        return result;
    }

    private static Dictionary<string, double> ReadDamageGameplayModifiers(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var rows = tables.Where(pair => pair.Key.EndsWith(".DT_SkillDamageGameplayModifyData", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Rows).FirstOrDefault();
        if (rows == null) return result;
        foreach (var (name, node) in rows)
        {
            if (node is JsonObject values && values["FTAtkRateBaseCoefficient"] is JsonValue val
                && val.TryGetValue<double>(out var coeff) && double.IsFinite(coeff))
            {
                result[name] = coeff;
            }
        }
        return result;
    }

    private static Dictionary<string, ReactionDamageConfig> ReadReactionDamages(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables)
    {
        var result = new Dictionary<string, ReactionDamageConfig>(StringComparer.OrdinalIgnoreCase);
        var rows = tables.Where(pair => pair.Key.EndsWith(".DT_ReactionDamageData", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Rows).FirstOrDefault();
        if (rows == null) return result;
        foreach (var (name, node) in rows)
        {
            if (node is not JsonObject values) continue;
            var reactionType = EnumValue(values["ProduceReactionType"]);
            var damageArray = ReadDoubleArray(values["ReactionDamageArray"]);
            if (damageArray.Length > 0 && damageArray.All(double.IsFinite))
                result[name] = new(name, reactionType, damageArray);
        }
        return result;
    }

    private static CombatCalculationConfig ReadCombatCalculationConfig(
        IReadOnlyList<DumpBody> bodies,
        Dictionary<string, CombatPropLimit> propLimits,
        CurveTableCatalog curves,
        List<string> diagnostics)
    {
        static double ReadDouble(JsonObject? obj, string key, double fallback) =>
            obj?[key] is JsonValue jv && jv.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : fallback;
        static int ReadInt(JsonObject? obj, string key, int fallback) =>
            obj?[key] is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : fallback;

        var dataAsset = bodies.FirstOrDefault(body =>
            !body.Default && string.Equals(body.Class, "/Script/HTGame.HTAbilityDataAsset", StringComparison.OrdinalIgnoreCase)
            && Field(body.Values, "FightCalculationStaticData") != null);
        if (dataAsset == null)
        {
            if (propLimits.Count == 0 && !curves.Available)
                return CombatCalculationConfig.Default;
            diagnostics.Add("BP_HTAbilityDataAssetSet was not captured; using native calculation defaults from 6417e7c8.");
            return CombatCalculationConfig.Default with
            {
                PropLimits = propLimits.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                UnbalLevelCurve = curves.Available
                    ? level => curves.Evaluate("DT_GlobalCommonData", CombatCalculationConfig.Default.UnbalLevelCurveName, level)
                    : null
            };
        }

        var calc = Field(dataAsset.Values, "FightCalculationStaticData") as JsonObject;
        var superCrit = Field(dataAsset.Values, "SuperCritDamageConfig") as JsonObject;
        var unbal = Field(dataAsset.Values, "UnbalBreakStaticData") as JsonObject;
        var fallAtk = Field(dataAsset.Values, "FallAttackDamageStaticData") as JsonObject;
        var suppress = Field(dataAsset.Values, "LevelSuppressData") as JsonObject;
        var high = ReadDoubleArray(suppress?["HighLevelCoefficients"]);
        var low = ReadDoubleArray(suppress?["LowLevelCoefficients"]);
        var levelSuppress = suppress != null && high.Length > 0 && low.Length > 0
            && high.All(double.IsFinite) && low.All(double.IsFinite)
            ? new LevelSuppressConfig(ReadInt(suppress, "LevelDiffThreshold", 5), high, low)
            : LevelSuppressConfig.Default;
        var curveName = unbal?["UnbalLevelCurveName"] is JsonValue cn && cn.TryGetValue<string>(out var curveStr)
            && !string.IsNullOrWhiteSpace(curveStr) ? curveStr : "UnbaldamagePara";

        var defaults = CombatCalculationConfig.Default;
        return new CombatCalculationConfig
        {
            DefCoeff1 = ReadDouble(calc, "DefCoeff_1", defaults.DefCoeff1),
            DefCoeff2 = ReadDouble(calc, "DefCoeff_2", defaults.DefCoeff2),
            ResistCoeff1 = ReadDouble(calc, "ResistCoeff_1", defaults.ResistCoeff1),
            ResistCoeff2 = ReadDouble(calc, "ResistCoeff_2", defaults.ResistCoeff2),
            ResistCoeff3 = ReadDouble(calc, "ResistCoeff_3", defaults.ResistCoeff3),
            ResistCoeff4 = ReadDouble(calc, "ResistCoeff_4", defaults.ResistCoeff4),
            ResistCoeff5 = ReadDouble(calc, "ResistCoeff_5", defaults.ResistCoeff5),
            ResistCoeff6 = ReadDouble(calc, "ResistCoeff_6", defaults.ResistCoeff6),
            ResistCoeff7 = ReadDouble(calc, "ResistCoeff_7", defaults.ResistCoeff7),
            ResistCoeff8 = ReadDouble(calc, "ResistCoeff_8", defaults.ResistCoeff8),
            FloatCoeff1 = ReadDouble(calc, "FloatCoeff_1", defaults.FloatCoeff1),
            DamageLimit = ReadDouble(calc, "DamageLimit", defaults.DamageLimit),
            SuperCritCoeff1 = ReadDouble(superCrit, "Coeff1", defaults.SuperCritCoeff1),
            SuperCritCoeff2 = ReadDouble(superCrit, "Coeff2", defaults.SuperCritCoeff2),
            UnbalLevelCurveName = curveName,
            UnbalMaxCoef = ReadDouble(unbal, "UnbalMaxCoef", defaults.UnbalMaxCoef),
            UnbalIntensityCoef1 = ReadDouble(unbal, "UnbalIntensityCoef1", defaults.UnbalIntensityCoef1),
            UnbalIntensityCoef2 = ReadDouble(unbal, "UnbalIntensityCoef2", defaults.UnbalIntensityCoef2),
            UnbalIntensityCoef3 = ReadDouble(unbal, "UnbalIntensityCoef3", defaults.UnbalIntensityCoef3),
            FallAtkHeightThreshold = ReadDouble(fallAtk, "FallAtkHeightThreshold", defaults.FallAtkHeightThreshold),
            FallAtkAdvRateValue = ReadDouble(fallAtk, "FallAtkAdvRateValue", defaults.FallAtkAdvRateValue),
            FallAtkRateLimit = ReadDouble(fallAtk, "FallAtkRateLimit", defaults.FallAtkRateLimit),
            LevelSuppress = levelSuppress,
            PropLimits = propLimits.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            UnbalLevelCurve = curves.Available ? level => curves.Evaluate("DT_GlobalCommonData", curveName, level) : null,
            Source = $"dumper-asset:{dataAsset.Object}"
        };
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
        JsonObject? monsterSkillDamageRows,
        IReadOnlyDictionary<string, double> ftModifiers,
        IReadOnlyDictionary<string, ReactionDamageConfig> reactionDamages,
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
            // EGameplayModOp: 0=AddBase, 1=MultiplyAdditive, 2=DivideAdditive, 3=Override, 4=MultiplyCompound, 5=AddFinal
            named[attrName] = op == 3 ? mag.Value : named.GetValueOrDefault(attrName) + mag.Value;
        }

        double atkRate = 0, defRate = 0, hpRate = 0, chargeAdd = 0, unbal = 0, hetero = 0, fixedCrit = 0;
        double fixedSuperCrit = 0, storyBalanceRate = 0, ftCoeff = 1.0;
        int elem = (int)Math.Round(named.GetValueOrDefault("ExecutionDamageType"));
        int damageSourceCategory = 0;
        int produceReactionType = 0;
        bool fromMonsterTable = false;
        double[] atkByLvl = [], defByLvl = [], hpByLvl = [], reactionByLvl = [];
        string? abilityId = null;

        var shortName = effectId[(effectId.LastIndexOf('.') + 1)..];
        if (shortName.StartsWith("Default__", StringComparison.Ordinal)) shortName = shortName[9..];
        if (shortName.EndsWith("_C", StringComparison.Ordinal)) shortName = shortName[..^2];

        static JsonObject? FindRow(JsonObject? table, string rowName)
        {
            if (table == null) return null;
            if (table[rowName] is JsonObject exactRow) return exactRow;
            foreach (var kv in table)
            {
                if (string.Equals(kv.Key, rowName, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonObject ciRow)
                    return ciRow;
            }
            return null;
        }

        var dmgRow = FindRow(skillDamageRows, shortName);
        if (dmgRow != null)
        {
            abilityId = dmgRow["GAName"]?.GetValue<string>();
            if (dmgRow["DamageTypeEX"] is { } dtNode) elem = EnumValue(dtNode);
            if (dmgRow["DamageSourceCategory"] is { } catNode) damageSourceCategory = EnumValue(catNode);
            if (dmgRow["ChargeAdd"] is JsonValue cv && cv.TryGetValue<double>(out var ca)) chargeAdd = ca;
            if (dmgRow["UnbalValue"] is JsonValue uv && uv.TryGetValue<double>(out var ua)) unbal = ua;
            if (dmgRow["HeterochromeAdd"] is JsonValue hv && hv.TryGetValue<double>(out var ha)) hetero = ha;
            if (dmgRow["FixedCritRate"] is JsonValue fcv && fcv.TryGetValue<double>(out var fc)) fixedCrit = fc;
            if (dmgRow["FixedSuperCritRate"] is JsonValue fscv && fscv.TryGetValue<double>(out var fsc)) fixedSuperCrit = fsc;
            if (dmgRow["StroyBlanceGERate"] is JsonValue sbv && sbv.TryGetValue<double>(out var sbg)) storyBalanceRate = sbg;
            atkByLvl = ReadDoubleArray(dmgRow["AtkRateBaseArray"]);
            defByLvl = ReadDoubleArray(dmgRow["DefRateBaseArray"]);
            hpByLvl = ReadDoubleArray(dmgRow["HPRateBaseArray"]);
            if (atkByLvl.Length > 0) atkRate = atkByLvl[0];
            if (defByLvl.Length > 0) defRate = defByLvl[0];
            if (hpByLvl.Length > 0) hpRate = hpByLvl[0];
        }
        else if (FindRow(monsterSkillDamageRows, shortName) is { } monsterRow)
        {
            fromMonsterTable = true;
            if (monsterRow["DamageTypeEX"] is { } dtNode) elem = EnumValue(dtNode);
            if (monsterRow["StroyBlanceGERate"] is JsonValue sbv && sbv.TryGetValue<double>(out var sbg)) storyBalanceRate = sbg;
            atkByLvl = ReadDoubleArray(monsterRow["AtkRateBaseArray"]);
            if (atkByLvl.Length > 0) atkRate = atkByLvl[0];
            else if (monsterRow["AtkRateBase"] is JsonValue av && av.TryGetValue<double>(out var ar)) atkRate = ar;
        }

        if (ftModifiers.TryGetValue(shortName, out var ft)) ftCoeff = ft;
        if (reactionDamages.TryGetValue(shortName, out var reaction))
        {
            produceReactionType = reaction.ProduceReactionType;
            reactionByLvl = reaction.DamageByLevel;
        }

        return new EffectExecutionDefinition(calcClass, skillParams)
        {
            NamedParams = named,
            AtkRate = atkRate,
            DefRate = defRate,
            HpRate = hpRate,
            ElementType = elem,
            DamageSourceCategory = damageSourceCategory,
            ChargeAdd = chargeAdd,
            UnbalValue = unbal,
            HeterochromeAdd = hetero,
            FixedCritRate = fixedCrit,
            FixedSuperCritRate = fixedSuperCrit,
            StoryBalanceRate = storyBalanceRate,
            FtAtkRateBaseCoefficient = ftCoeff,
            ProduceReactionType = produceReactionType,
            ReactionDamageByLevel = reactionByLvl,
            FromMonsterTable = fromMonsterTable,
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
