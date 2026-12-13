using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed partial class GameAssets
{
    private static void LoadOfflineCombatSupplement(
        string directory,
        List<DumpBody> bodies,
        Dictionary<string, (JsonObject Rows, string File)> tables,
        out Dictionary<string, string[]> offlineWeapons,
        List<string> diagnostics)
    {
        offlineWeapons = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var path = Path.Combine(directory, "OfflineCombatSupplement.json");
        if (!File.Exists(path)) return;

        var root = GameAssets.ReadCatalog(path) as JsonObject
            ?? throw Error(path, "invalid OfflineCombatSupplement.json");
        if (root["Format"]?.GetValue<string>() != "MintServerOfflineCombat-v1"
            || (root["BuildSha256"]?.GetValue<string>() is { } sha && !MintServerProtocolProfiles.IsKnownClientSha256(sha)))
            throw Error(path, "invalid or unrecognized OfflineCombatSupplement header");

        var existingObjects = new HashSet<string>(bodies.Select(b => b.Object), StringComparer.OrdinalIgnoreCase);
        var existingDefaultClasses = new HashSet<string>(
            bodies.Where(b => b.Default).Select(b => b.Class), StringComparer.OrdinalIgnoreCase);

        if (root["GameplayAbilityCostData"] is JsonObject costRows && costRows.Count > 0
            && !tables.Keys.Any(k => k.EndsWith(".DT_GameplayAbilityCostData", StringComparison.OrdinalIgnoreCase)))
        {
            tables["/Game/DataTable/Skill/DT_GameplayAbilityCostData.DT_GameplayAbilityCostData"] =
                ((JsonObject)costRows.DeepClone(), path);
        }

        int addedPlayers = 0, addedWeapons = 0, addedAbilities = 0, addedEffects = 0;

        if (root["Players"] is JsonObject playersObj)
        {
            var dtCharacters = tables.Where(kv => kv.Key.EndsWith(".DT_Character", StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Value.Rows).FirstOrDefault();
            foreach (var (charId, pNode) in playersObj)
            {
                if (pNode is not JsonObject pObj) continue;
                var fullClass = pObj["Class"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(fullClass)) continue;
                var weaponArr = (pObj["DefaultWeaponList"] as JsonArray ?? [])
                    .Select(w => w?.GetValue<string>())
                    .Where(w => !string.IsNullOrWhiteSpace(w) && w != "None")
                    .Select(w => w!)
                    .ToArray();
                if (weaponArr.Length > 0)
                    offlineWeapons[charId] = weaponArr;

                if (dtCharacters != null && !dtCharacters.ContainsKey(charId)) continue;
                if (existingDefaultClasses.Contains(fullClass)) continue;
                var cdoObj = MakeCdoObjectPath(fullClass);
                if (!existingObjects.Add(cdoObj)) continue;
                existingDefaultClasses.Add(fullClass);

                var values = new JsonObject
                {
                    ["DefaultCharacterID"] = charId,
                    ["DefaultWeaponList"] = new JsonArray(weaponArr.Select(w => (JsonNode)MakeRefNode(w)).ToArray()),
                    ["GrantedAbilities"] = ConvertGrantedAbilities(pObj["GrantedAbilities"] as JsonArray),
                    ["PassiveAbilities"] = ConvertGrantedAbilities(pObj["PassiveAbilities"] as JsonArray),
                };
                bodies.Add(new(cdoObj, fullClass, "ClassDefaults", path, values, true));
                addedPlayers++;
            }
        }

        if (root["Weapons"] is JsonObject weaponsObj)
        {
            foreach (var (fullClass, wNode) in weaponsObj)
            {
                if (wNode is not JsonObject wObj || existingDefaultClasses.Contains(fullClass)) continue;
                var cdoObj = MakeCdoObjectPath(fullClass);
                if (!existingObjects.Add(cdoObj)) continue;
                existingDefaultClasses.Add(fullClass);
                var values = ConvertCueProps(wObj["Properties"] as JsonObject);
                bodies.Add(new(cdoObj, fullClass, "ClassDefaults", path, values, true));
                addedWeapons++;
            }
        }

        if (root["Abilities"] is JsonObject abilitiesObj)
        {
            foreach (var (fullClass, aNode) in abilitiesObj)
            {
                if (aNode is not JsonObject aObj || existingDefaultClasses.Contains(fullClass)) continue;
                var cdoObj = MakeCdoObjectPath(fullClass);
                if (!existingObjects.Add(cdoObj)) continue;
                existingDefaultClasses.Add(fullClass);

                var props = aObj["Properties"] as JsonObject;
                var values = ConvertAbilityProps(props, cdoObj);
                bodies.Add(new(cdoObj, fullClass, "ClassDefaults", path, values, true));
                addedAbilities++;

                foreach (var sec in aObj["MontageSelectDefaults"] as JsonArray ?? [])
                {
                    if (sec?.GetValue<string>() is not { Length: > 0 } secName) continue;
                    var subObj = $"{cdoObj}.HTMontageSelect_Default_0";
                    if (existingObjects.Add(subObj))
                    {
                        bodies.Add(new(subObj, "/Script/HTGame.HTMontageSelect_Default", "GameplayObject", path,
                            new JsonObject { ["PlayMontageName"] = secName }, false));
                    }
                    break;
                }

                int geIdx = 0;
                foreach (var gNode in aObj["AddOrRemoveGEs"] as JsonArray ?? [])
                {
                    if (gNode is not JsonObject gProps) continue;
                    var subObj = $"{cdoObj}.HTGAComponent_AddOrRemoveGE_{geIdx++}";
                    if (existingObjects.Add(subObj))
                    {
                        var conv = new JsonObject
                        {
                            ["ActivatedAddGEs"] = ConvertRefArray(gProps["ActivatedAddGEs"] as JsonArray),
                            ["EndAbilityRemoveGEs"] = ConvertRefArray(gProps["EndAbilityRemoveGEs"] as JsonArray),
                        };
                        bodies.Add(new(subObj, "/Script/HTGame.HTGAComponent_AddOrRemoveGE", "GameplayObject", path, conv, false));
                    }
                }

                foreach (var scNode in aObj["SubCosts"] as JsonArray ?? [])
                {
                    if (scNode is not JsonObject sc) continue;
                    var scType = sc["Type"]?.GetValue<string>() ?? "";
                    var scName = sc["Name"]?.GetValue<string>() ?? "Cost_0";
                    var subObj = $"{cdoObj}.{scName}";
                    if (existingObjects.Add(subObj))
                    {
                        var scProps = ConvertCueProps(sc["Properties"] as JsonObject);
                        var scriptCls = scType.StartsWith("/Script/", StringComparison.Ordinal) ? scType : "/Script/HTGame." + scType;
                        bodies.Add(new(subObj, scriptCls, "GameplayObject", path, scProps, false));
                    }
                }
            }
        }

        if (root["Effects"] is JsonObject effectsObj)
        {
            foreach (var (fullClass, eNode) in effectsObj)
            {
                if (eNode is not JsonObject eObj || existingDefaultClasses.Contains(fullClass)) continue;
                var cdoObj = MakeCdoObjectPath(fullClass);
                if (!existingObjects.Add(cdoObj)) continue;
                existingDefaultClasses.Add(fullClass);
                var values = ConvertEffectProps(eObj["Properties"] as JsonObject, eObj["Components"] as JsonArray);
                bodies.Add(new(cdoObj, fullClass, "ClassDefaults", path, values, true));
                addedEffects++;
            }
        }

        diagnostics.Add($"Offline combat supplement loaded: +{addedPlayers} players, +{addedWeapons} weapons, +{addedAbilities} abilities, +{addedEffects} effects.");
    }

    private static string MakeCdoObjectPath(string fullClass)
    {
        var sep = fullClass.LastIndexOf('.');
        if (sep < 0) return fullClass;
        var clsName = fullClass[(sep + 1)..];
        return fullClass[..(sep + 1)] + (clsName.StartsWith("Default__", StringComparison.Ordinal) ? clsName : "Default__" + clsName);
    }

    private static JsonObject MakeRefNode(string? path) =>
        new() { ["asset_path"] = string.IsNullOrWhiteSpace(path) ? "None" : path };

    private static string? ExtractCueObjectRef(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
            return string.IsNullOrWhiteSpace(s) || s == "None" ? null : s;
        if (node is not JsonObject obj) return null;
        if (obj["asset_path"]?.GetValue<string>() is { } ap && ap != "None" && ap.Length > 0) return ap;
        if (obj["AssetPathName"]?.GetValue<string>() is { } apn && apn != "None" && apn.Length > 0) return apn;
        var objPath = obj["ObjectPath"]?.GetValue<string>();
        var objName = obj["ObjectName"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(objPath) && !string.IsNullOrWhiteSpace(objName))
        {
            var q1 = objName.IndexOf('\'');
            var inner = q1 >= 0 && objName.EndsWith('\'') ? objName[(q1 + 1)..^1] : objName;
            if (objPath.StartsWith("/Script/", StringComparison.Ordinal))
                return $"{objPath}.{inner}";
            var dot = objPath.LastIndexOf('.');
            var pkg = dot > 0 ? objPath[..dot] : objPath;
            if (inner.Contains(':'))
            {
                var parts = inner.Split(':', 2);
                return $"{pkg}.{parts[0]}.{parts[1]}";
            }
            return $"{pkg}.{inner}";
        }
        return null;
    }

    private static JsonArray ConvertRefArray(JsonArray? arr)
    {
        var outArr = new JsonArray();
        foreach (var item in arr ?? [])
        {
            var target = ExtractCueObjectRef(item);
            if (target != null) outArr.Add(MakeRefNode(target));
        }
        return outArr;
    }

    private static JsonArray ConvertGrantedAbilities(JsonArray? arr)
    {
        var outArr = new JsonArray();
        foreach (var item in arr ?? [])
        {
            if (item is not JsonObject obj) continue;
            var abRef = ExtractCueObjectRef(obj["AbilityClass"]);
            if (abRef == null) continue;
            var inputVal = ParseInputId(obj["InputID"]);
            outArr.Add(new JsonObject
            {
                ["AbilityClass"] = MakeRefNode(abRef),
                ["InputID"] = new JsonObject { ["value"] = inputVal },
            });
        }
        return outArr;
    }

    private static int ParseInputId(JsonNode? node)
    {
        if (node is JsonObject obj && obj["value"]?.GetValue<int>() is { } v) return v;
        var s = node?.ToString() ?? "";
        var tail = s.Contains("::", StringComparison.Ordinal) ? s.Split("::")[^1] : s;
        return tail switch
        {
            "InputID_Melee" or "0" => 0,
            "InputID_Evade" or "1" => 1,
            "InputID_Skill" or "2" => 2,
            "InputID_UltSkill" or "3" => 3,
            "InputID_AdditionalSkill" or "18" => 18,
            "InputID_UltSubSkill" or "20" => 20,
            "InputID_GSkill" or "35" => 35,
            "InputID_JumpSkill" or "41" => 41,
            "InputID_ExtraUltSkill" or "43" => 43,
            "InputID_Max" or "InputID_None" or "255" or "MAX" => 255,
            _ when int.TryParse(tail, out var n) => n,
            _ => 255,
        };
    }

    private static JsonObject ConvertCueProps(JsonObject? src)
    {
        if (src == null) return new JsonObject();
        return (JsonObject)ConvertCueNode(src)!;
    }

    private static JsonNode? ConvertCueNode(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonArray arr)
        {
            var res = new JsonArray();
            foreach (var el in arr) res.Add(ConvertCueNode(el));
            return res;
        }
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("AssetPathName") || (obj.ContainsKey("ObjectName") && obj.ContainsKey("ObjectPath")))
            {
                var r = ExtractCueObjectRef(obj);
                return MakeRefNode(r);
            }
            var copy = new JsonObject();
            foreach (var (k, v) in obj)
            {
                copy[k] = ConvertCueNode(v);
            }
            return copy;
        }
        return node.DeepClone();
    }

    private static JsonObject ConvertTagContainer(JsonNode? node)
    {
        var tags = new JsonArray();
        void AddTag(string? t)
        {
            if (!string.IsNullOrWhiteSpace(t) && t != "None")
                tags.Add(new JsonObject { ["TagName"] = t });
        }
        if (node is JsonArray arr)
        {
            foreach (var el in arr)
            {
                if (el is JsonValue val && val.TryGetValue<string>(out var ts)) AddTag(ts);
                else if (el is JsonObject to && to["TagName"]?.GetValue<string>() is { } tn) AddTag(tn);
            }
        }
        else if (node is JsonObject obj)
        {
            if (obj["CombinedTags"] is JsonArray ca)
                foreach (var el in ca) AddTag(el is JsonObject o ? o["TagName"]?.GetValue<string>() : el?.GetValue<string>());
            if (obj["GameplayTags"] is JsonArray ga)
                foreach (var el in ga) AddTag(el is JsonObject o ? o["TagName"]?.GetValue<string>() : el?.GetValue<string>());
        }
        return new JsonObject
        {
            ["GameplayTags"] = tags,
            ["CombinedTags"] = new JsonObject { ["GameplayTags"] = tags.DeepClone() },
        };
    }

    private static JsonObject ConvertAbilityProps(JsonObject? props, string cdoObj)
    {
        var res = new JsonObject();
        if (props == null) return res;

        if (props["AbilityTags"] is { } at)
            res["AbilityTags"] = ConvertTagContainer(at)["CombinedTags"]?.DeepClone() ?? new JsonObject();
        if (props["CooldownTags"] is { } ct)
            res["CooldownTags"] = ConvertTagContainer(ct)["CombinedTags"]?.DeepClone() ?? new JsonObject();
        if (props["CooldownDuration"] is { } cd)
            res["CooldownDuration"] = ConvertScalableFloat(cd);
        if (props["CooldownGameplayEffectClass"] is { } cg)
            res["CooldownGameplayEffectClass"] = MakeRefNode(ExtractCueObjectRef(cg));
        if (props["CostGameplayEffectClass"] is { } costGe)
            res["CostGameplayEffectClass"] = MakeRefNode(ExtractCueObjectRef(costGe));

        var mtp = new JsonArray();
        foreach (var entry in props["MontageToPlays"] as JsonArray ?? [])
        {
            if (entry is not JsonObject mo) continue;
            var k = mo["Key"]?.GetValue<string>() ?? mo["key"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(k))
                mtp.Add(new JsonObject { ["key"] = k });
        }
        res["MontageToPlays"] = mtp;

        var ac = new JsonArray();
        foreach (var item in props["AdditionalCosts"] as JsonArray ?? [])
        {
            if (item == null) continue;
            var r = ExtractCueObjectRef(item);
            if (r == null) continue;
            // For inline subobjects CUE4Parse stores Default__GA_...:SubObj in ObjectName; map to cdoObj.SubObj
            var colon = r.IndexOf(':');
            if (colon > 0)
            {
                var subName = r[(colon + 1)..];
                ac.Add(MakeRefNode($"{cdoObj}.{subName}"));
            }
            else if (item is JsonObject io && io["ObjectName"]?.GetValue<string>() is { } on && on.Contains(':'))
            {
                var q = on.LastIndexOf(':');
                var subName = on[(q + 1)..].TrimEnd('\'');
                ac.Add(MakeRefNode($"{cdoObj}.{subName}"));
            }
            else ac.Add(MakeRefNode(r));
        }
        res["AdditionalCosts"] = ac;

        var ecm = new JsonArray();
        foreach (var entry in props["EffectContainerMap"] as JsonArray ?? [])
        {
            if (entry is not JsonObject eo) continue;
            var keyNode = eo["Key"] ?? eo["key"];
            var tagName = keyNode?["TagName"]?.GetValue<string>();
            var valNode = eo["Value"] ?? eo["value"];
            if (string.IsNullOrWhiteSpace(tagName) || valNode == null) continue;
            ecm.Add(new JsonObject
            {
                ["key"] = new JsonObject { ["TagName"] = tagName },
                ["value"] = new JsonObject
                {
                    ["TargetType"] = MakeRefNode(ExtractCueObjectRef(valNode["TargetType"])),
                    ["TargetGameplayEffectClasses"] = ConvertRefArray(valNode["TargetGameplayEffectClasses"] as JsonArray),
                },
            });
        }
        res["EffectContainerMap"] = ecm;
        return res;
    }

    private static JsonObject ConvertScalableFloat(JsonNode? node)
    {
        var copy = ConvertCueNode(node) as JsonObject ?? new JsonObject();
        if (!copy.ContainsKey("Value") && copy.ContainsKey("curve"))
            copy["Value"] = 1.0;
        return copy;
    }

    private static int MapEnumInt(JsonNode? node, params (string Suffix, int Value)[] map)
    {
        if (node is JsonObject obj && obj["value"]?.GetValue<int>() is { } v) return v;
        var s = node?.ToString() ?? "";
        var tail = s.Contains("::", StringComparison.Ordinal) ? s.Split("::")[^1] : s;
        foreach (var (suffix, val) in map)
            if (string.Equals(tail, suffix, StringComparison.OrdinalIgnoreCase)) return val;
        return 0;
    }

    private static JsonObject ConvertEffectProps(JsonObject? props, JsonArray? components)
    {
        var res = new JsonObject();
        props ??= new JsonObject();

        var durPolicy = MapEnumInt(props["DurationPolicy"],
            ("Instant", 0), ("Infinite", 1), ("HasDuration", 2));
        res["DurationPolicy"] = new JsonObject { ["value"] = durPolicy };

        if (props["DurationMagnitude"] is JsonObject dm)
        {
            var calcType = MapEnumInt(dm["MagnitudeCalculationType"],
                ("ScalableFloat", 0), ("AttributeBased", 1), ("CustomCalculationClass", 2), ("SetByCaller", 3));
            var dmOut = new JsonObject { ["MagnitudeCalculationType"] = new JsonObject { ["value"] = calcType } };
            if (dm["ScalableFloatMagnitude"] != null)
                dmOut["ScalableFloatMagnitude"] = ConvertScalableFloat(dm["ScalableFloatMagnitude"]);
            if (dm["CustomMagnitude"] is JsonObject cm)
                dmOut["CustomMagnitude"] = new JsonObject
                {
                    ["CalculationClassMagnitude"] = MakeRefNode(ExtractCueObjectRef(cm["CalculationClassMagnitude"]))
                };
            res["DurationMagnitude"] = dmOut;
        }

        if (durPolicy == 2 && props["DurationMagnitude"] == null)
        {
            res["DurationMagnitude"] = new JsonObject
            {
                ["MagnitudeCalculationType"] = new JsonObject { ["value"] = 0 },
                ["ScalableFloatMagnitude"] = new JsonObject { ["Value"] = 0.0 },
            };
        }

        res["Period"] = props["Period"] != null
            ? ConvertScalableFloat(props["Period"])
            : new JsonObject { ["Value"] = 0.0 };
        if (props["bExecutePeriodicEffectOnApplication"] != null)
            res["bExecutePeriodicEffectOnApplication"] = props["bExecutePeriodicEffectOnApplication"]!.DeepClone();
        res["ChanceToApplyToTarget"] = props["ChanceToApplyToTarget"] != null
            ? ConvertScalableFloat(props["ChanceToApplyToTarget"])
            : new JsonObject { ["Value"] = 1.0 };

        res["StackingType"] = new JsonObject
        {
            ["value"] = MapEnumInt(props["StackingType"], ("None", 0), ("AggregateBySource", 1), ("AggregateByTarget", 2))
        };
        if (props["StackLimitCount"] != null) res["StackLimitCount"] = props["StackLimitCount"]!.DeepClone();
        res["StackDurationRefreshPolicy"] = new JsonObject
        {
            ["value"] = MapEnumInt(props["StackDurationRefreshPolicy"], ("RefreshOnSuccessfulApplication", 0), ("NeverRefresh", 1))
        };
        res["StackPeriodResetPolicy"] = new JsonObject
        {
            ["value"] = MapEnumInt(props["StackPeriodResetPolicy"], ("ResetOnSuccessfulApplication", 0), ("NeverReset", 1))
        };
        res["StackExpirationPolicy"] = new JsonObject
        {
            ["value"] = MapEnumInt(props["StackExpirationPolicy"], ("ClearEntireStack", 0), ("RemoveSingleStackAndRefreshDuration", 1), ("RefreshDuration", 2))
        };

        var mods = new JsonArray();
        foreach (var mNode in props["Modifiers"] as JsonArray ?? [])
        {
            if (mNode is not JsonObject m) continue;
            var op = MapEnumInt(m["ModifierOp"],
                ("Additive", 0), ("AddBase", 0), ("Multiplicitive", 1), ("MultiplyAdditive", 1),
                ("Division", 2), ("DivideAdditive", 2), ("Override", 3), ("MultiplyCompound", 4), ("AddFinal", 5));
            var magObj = m["ModifierMagnitude"] as JsonObject ?? new JsonObject();
            var mCalc = MapEnumInt(magObj["MagnitudeCalculationType"],
                ("ScalableFloat", 0), ("AttributeBased", 1), ("CustomCalculationClass", 2), ("SetByCaller", 3));
            mods.Add(new JsonObject
            {
                ["Attribute"] = m["Attribute"]?.DeepClone() ?? new JsonObject(),
                ["ModifierOp"] = new JsonObject { ["value"] = op },
                ["ModifierMagnitude"] = new JsonObject
                {
                    ["MagnitudeCalculationType"] = new JsonObject { ["value"] = mCalc },
                    ["ScalableFloatMagnitude"] = ConvertScalableFloat(magObj["ScalableFloatMagnitude"]),
                },
            });
        }
        res["Modifiers"] = mods;

        var execs = new JsonArray();
        foreach (var exNode in props["Executions"] as JsonArray ?? [])
        {
            if (exNode is not JsonObject ex) continue;
            var calcRef = ExtractCueObjectRef(ex["CalculationClass"]);
            if (calcRef != null)
            {
                var exCopy = (JsonObject)ConvertCueNode(ex)!;
                exCopy["CalculationClass"] = MakeRefNode(calcRef);
                if (exCopy["CalculationModifiers"] is JsonArray cmArr)
                {
                    foreach (var cmNode in cmArr)
                    {
                        if (cmNode is not JsonObject cmObj) continue;
                        if (cmObj["ModifierMagnitude"] is JsonObject mmObj && mmObj["ScalableFloatMagnitude"] != null)
                            mmObj["ScalableFloatMagnitude"] = ConvertScalableFloat(mmObj["ScalableFloatMagnitude"]);
                    }
                }
                execs.Add(exCopy);
            }
        }
        if (execs.Count > 0) res["Executions"] = execs;

        if (props["ApplicationRequirements"] is JsonArray reqs && reqs.Count > 0)
            res["ApplicationRequirements"] = ConvertCueNode(reqs);

        // Combine legacy Inheritable* containers AND UE5.4 GEComponents
        var ownedTags = ConvertTagContainer(props["InheritableOwnedTagsContainer"] ?? props["InheritableGameplayEffectTags"]);
        var blockedTags = ConvertTagContainer(props["InheritableBlockedAbilityTagsContainer"]);
        var removeTags = ConvertTagContainer(props["RemoveGameplayEffectsWithTags"]);
        var appReqTags = props["ApplicationTagRequirements"]?.DeepClone() as JsonObject;

        foreach (var compNode in components ?? [])
        {
            if (compNode is not JsonObject comp) continue;
            var cType = comp["Type"]?.GetValue<string>() ?? "";
            if (comp["Properties"] is not JsonObject cp) continue;
            if (cType is "AssetTagsGameplayEffectComponent" && cp["InheritableAssetTags"] != null)
                ownedTags = MergeTags(ownedTags, ConvertTagContainer(cp["InheritableAssetTags"]));
            else if (cType is "TargetTagsGameplayEffectComponent" && cp["InheritableGrantedTagsContainer"] != null)
                ownedTags = MergeTags(ownedTags, ConvertTagContainer(cp["InheritableGrantedTagsContainer"]));
            else if (cType is "BlockAbilityTagsGameplayEffectComponent" && cp["InheritableBlockedAbilityTagsContainer"] != null)
                blockedTags = MergeTags(blockedTags, ConvertTagContainer(cp["InheritableBlockedAbilityTagsContainer"]));
            else if (cType is "RemoveOtherGameplayEffectComponent" && cp["RemoveGameplayEffectsWithTags"] != null)
                removeTags = MergeTags(removeTags, ConvertTagContainer(cp["RemoveGameplayEffectsWithTags"]));
            else if (cType is "TargetTagRequirementsGameplayEffectComponent" && cp["ApplicationTagRequirements"] != null && appReqTags == null)
                appReqTags = new JsonObject
                {
                    ["RequireTags"] = ConvertTagContainer(cp["ApplicationTagRequirements"]?["RequireTags"])["CombinedTags"]?.DeepClone() ?? new JsonObject(),
                    ["IgnoreTags"] = ConvertTagContainer(cp["ApplicationTagRequirements"]?["IgnoreTags"])["CombinedTags"]?.DeepClone() ?? new JsonObject(),
                };
            else if (cType is "ChanceToApplyGameplayEffectComponent" && cp["ChanceToApplyToTarget"] != null)
                res["ChanceToApplyToTarget"] = ConvertScalableFloat(cp["ChanceToApplyToTarget"]);
        }

        res["InheritableOwnedTagsContainer"] = ownedTags;
        res["InheritableBlockedAbilityTagsContainer"] = blockedTags;
        res["RemoveGameplayEffectsWithTags"] = removeTags;
        if (appReqTags != null) res["ApplicationTagRequirements"] = appReqTags;

        // Copy SkillEffectParam if present (for DamageExecutionCalculation coefficients)
        if (props["SkillEffectParam"] != null)
            res["SkillEffectParam"] = props["SkillEffectParam"]!.DeepClone();

        return res;
    }

    private static JsonObject MergeTags(JsonObject a, JsonObject b)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var arr = new JsonArray();
        void Take(JsonObject src)
        {
            foreach (var n in src["GameplayTags"] as JsonArray ?? [])
            {
                var t = n?["TagName"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(t) && seen.Add(t))
                    arr.Add(new JsonObject { ["TagName"] = t });
            }
        }
        Take(a);
        Take(b);
        return new JsonObject
        {
            ["GameplayTags"] = arr,
            ["CombinedTags"] = new JsonObject { ["GameplayTags"] = arr.DeepClone() },
        };
    }
}
