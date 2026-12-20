using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameData.Loaders;

public sealed partial class GameAssets
{
    private static CharacterCultivationCatalog ReadCultivation(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables, CombatCatalog combat,
        IReadOnlyDictionary<string, CharacterDefinition> actorDefinitions,
        string directory, List<string> diagnostics, string? expectedClientSha256 = null)
    {
        JsonObject Table(string name)
        {
            var matches = tables.Where(pair => pair.Key.EndsWith("." + name, StringComparison.Ordinal)).ToArray();
            if (matches.Length > 1) throw Error(name, "ambiguous cultivation table");
            return matches.Length == 1 ? matches[0].Value.Rows : new();
        }
        var characters = Table("DT_Character");
        var breakthroughs = Table("DT_CharacterBreakthroughDataTable");
        var skills = Table("DT_CharacterAbilityConfig");
        var skillEffects = Table("DT_CharacterAbilityEffectConfig").ToFrozenDictionary(
            pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        var experience = Table("DT_CharacterUpgradeDataTable");
        var expRows = experience.ToFrozenDictionary(row => row.Key, row => Positive(row.Value, "NeedExp"), StringComparer.OrdinalIgnoreCase);
        var expItems = new Dictionary<string, long>(StringComparer.Ordinal);
        var expCosts = new Dictionary<string, IReadOnlyList<CultivationCost>>(StringComparer.Ordinal);
        foreach (var table in tables.Values)
        {
            foreach (var row in table.Rows)
            {
                // DT_ItemConfig also uses ConsumableItemData.EXP for equipment, forks and MovablePlayer.
                // Older curated supplements contain only the card payload, without ItemType.
                if (row.Value?["ItemType"] is { } itemType
                    && (itemType is not JsonObject type || type["name"]?.GetValue<string>() != "EItemType::ITEM_TYPE_CONSUMABLE"))
                    continue;
                if (row.Value?["ElementData"] is { } element
                    && element["_type"]?.GetValue<string>() == "/Script/HTGame.ConsumableItemData"
                    && element["value"]?["EXP"]?.GetValue<long>() is > 0)
                {
                    var values = element["value"];
                    if (!expItems.TryAdd(row.Key, Positive(values, "EXP"))) throw Error(row.Key, "ambiguous experience item");
                    var costs = ParseCosts(CharacterAttributeCatalog.Text(values, "CostGold", row.Key));
                    if (costs.Count == 0) throw Error(row.Key, "missing experience card currency cost");
                    expCosts.Add(row.Key, costs);
                    continue;
                }
                if (row.Value?["ToolDatas"] is not JsonArray tools) continue;
                var expTools = tools.Where(tool => tool?["_type"]?.GetValue<string>() == "/Script/HTGame.ItemToolData_Exp").ToArray();
                if (expTools.Length == 0) continue;
                if (expTools.Length != 1) throw Error(row.Key, "ambiguous experience item");
                var amount = Positive(expTools[0]?["value"], "EXP");
                if (!expItems.TryAdd(row.Key, amount) && expItems[row.Key] != amount)
                    throw Error(row.Key, "conflicting experience item");
            }
        }
        var awakenTables = tables.Where(table => table.Key.StartsWith("/Game/DataTable/Character/Awaken/", StringComparison.Ordinal))
            .SelectMany(table => table.Value.Rows)
            .Where(row => row.Value?["AwakenEffectStructList"] is JsonArray)
            .GroupBy(row => row.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray());
        var definitions = new Dictionary<string, CharacterCultivationDefinition>(StringComparer.Ordinal);
        foreach (var row in characters)
        {
            var element = row.Value?["ElementData"];
            if (element?["_type"]?.GetValue<string>() != "/Script/HTGame.CharacterItemData") continue;
            var values = element["value"];
            if (values?["UpgradePackId"] == null) continue;
            var prefix = CharacterAttributeCatalog.Text(values, "BreakthroughPackId", row.Key) + "_";
            var stages = new Dictionary<uint, CharacterBreakthroughStep>();
            foreach (var stage in breakthroughs.Where(stage => stage.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (!uint.TryParse(stage.Key[prefix.Length..], out var index)) throw Error(stage.Key, "invalid breakthrough stage");
                var rewards = new List<CultivationCost>();
                foreach (var reward in stage.Value?["RewardItems"] as JsonArray ?? [])
                {
                    if (reward?["bIsReplaceItem"]?.GetValue<bool>() == true || reward?["AwardItemType"]?["value"]?.GetValue<int>() is > 0)
                        throw Error(stage.Key, "nonstack breakthrough reward needs a native item adapter");
                    rewards.Add(new(CharacterAttributeCatalog.Text(reward, "ItemID", stage.Key), Positive(reward, "Amount")));
                }
                stages.Add(index, new(checked((uint)Positive(stage.Value, "MaxCharacterLevel")),
                    Nonnegative(stage.Value, "NeedMaxWorldLevel"),
                    ParseCosts(CharacterAttributeCatalog.Text(stage.Value, "NeedItems", stage.Key))
                        .Concat(ParseCosts(CharacterAttributeCatalog.Text(stage.Value, "NeedGolds", stage.Key))).ToArray(), rewards));
            }
            var actor = actorDefinitions.Values.SingleOrDefault(definition => definition.CharacterId == row.Key);
            skills.TryGetPropertyValue(row.Key, out var skillRow);
            var skillDefs = ReadCultivationSkills(row.Key, skillRow, skillEffects, combat, actor, diagnostics);
            var awaken = new Dictionary<string, CharacterAwakenDefinition>(StringComparer.Ordinal);
            if (awakenTables.TryGetValue(row.Key, out var awakenRows))
            {
                if (awakenRows.Length != 1)
                    diagnostics.Add($"Character {row.Key} has ambiguous awaken tables; awaken requests are disabled.");
                else
                    foreach (var effect in awakenRows[0].Value?["AwakenEffectStructList"] as JsonArray ?? [])
                    {
                        var id = CharacterAttributeCatalog.Text(effect, "EffectID", row.Key);
                        var bonuses = new Dictionary<string, uint>(StringComparer.Ordinal);
                        var modifiers = new List<EffectModifier>();
                        var buffEffects = new List<string>();
                        var gaps = new List<string>();
                        var quest = effect?["AwakenUnlockQuest"]?.GetValue<string>();
                        var awakenType = effect?["AwakenType"]?["value"]?.GetValue<int>() ?? 0;
                        if ((effect?["GEIdArray"] as JsonArray)?.Count > 0) gaps.Add("GEIdArray mapping");
                        foreach (var modify in effect?["ModifyDataList"] as JsonArray ?? [])
                        {
                            var type = modify?["_type"]?.GetValue<string>();
                            var data = modify?["value"];
                            if (type == "/Script/HTGame.AwakenModifyStructSkill")
                            {
                                var skillId = CharacterAttributeCatalog.Text(data, "SkillName", id);
                                if (!skillDefs.ContainsKey(skillId)) gaps.Add("missing skill definition " + skillId);
                                bonuses.Add(skillId, checked((uint)Positive(data, "SkillLevel")));
                            }
                            else if (type == "/Script/HTGame.AwakenModifyStructBuff")
                            {
                                var reference = Reference(data?["Buff"]);
                                if (reference == null || !combat.Effects.TryGetValue(reference, out var buff)) gaps.Add("missing awaken buff " + reference);
                                else if (buff.UnsupportedReason != null || buff.DurationType != EffectDuration.Infinite || buff.Period != 0)
                                    gaps.Add("unsupported persistent awaken buff " + reference + (buff.UnsupportedReason is { } reason ? ": " + reason : ""));
                                else
                                {
                                    // CombatService is the authoritative executor for tags, modifiers and
                                    // executions. Keep the reference so a saved awakening is replayed on
                                    // spawn, while direct static modifiers still participate in the
                                    // persisted character attribute snapshot.
                                    // Static attribute modifiers are already folded into the
                                    // character snapshot. Replaying those same modifiers in
                                    // GAS would double the value and alter the saved HP ratio.
                                    // Keep runtime references for execution-only effects.
                                    if (buff.Modifiers.Count == 0 && buff.Executions.Count > 0)
                                        buffEffects.Add(reference);
                                    modifiers.AddRange(buff.Modifiers);
                                }
                            }
                            else gaps.Add("unknown awaken modifier " + type);
                        }
                        var selectionStage = id.StartsWith("resonance_", StringComparison.OrdinalIgnoreCase)
                            ? id["resonance_".Length..]
                            : id.StartsWith("Effect", StringComparison.OrdinalIgnoreCase) ? id["Effect".Length..] : "0";
                        if (!uint.TryParse(selectionStage, out var stage)) stage = 0;
                        awaken.Add(id, new(id, bonuses.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), modifiers.ToArray(),
                            gaps.Count == 0 ? null : string.Join(", ", gaps))
                        {
                            BuffEffects = buffEffects.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                            SelectionStage = stage,
                            IsResonance = awakenType != 0,
                            RequiredQuest = quest is null or "None" ? null : quest
                        });
                    }
            }
            var maximumAwaken = values["MaxAwakenLevel"] is JsonValue ? Nonnegative(values, "MaxAwakenLevel") : 0;
            var awakenCost = values["AwakenCostItem"] is JsonValue cost && cost.TryGetValue<string>(out var costText)
                ? ParseCosts(costText) : [];
            var awardStages = new HashSet<uint>();
            var unknownAwards = values?["AwakenAwards"] is JsonObject;
            var awakenRewards = new Dictionary<uint, IReadOnlyList<CultivationCost>>();
            foreach (var award in values?["AwakenAwards"] as JsonArray ?? [])
            {
                if (award?["value"]?.GetValue<string>() is { } rewardDrop && rewardDrop != "None")
                {
                    var stage = Nonnegative(award, "key");
                    awardStages.Add(stage);
                    if (AwakenDropItem(rewardDrop) is not { } item)
                        unknownAwards = true;
                    else awakenRewards[stage] = [new(item, 1)];
                }
            }
            if (values?["MaxAwakenAwardDropId"]?.GetValue<string>() is { } drop && drop != "None")
            {
                awardStages.Add(maximumAwaken);
                if (AwakenDropItem(drop) is not { } item) unknownAwards = true;
                else awakenRewards[maximumAwaken] = [new(item, 1)];
            }
            var awardGap = unknownAwards ? "native awaken award drop rules are not captured" : null;
            definitions.Add(row.Key, new(CharacterAttributeCatalog.Text(values, "UpgradePackId", row.Key), stages.ToFrozenDictionary(),
                maximumAwaken, awakenCost,
                awaken.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), skillDefs, awardGap)
                {
                    AwakenAwardStages = awardStages.ToFrozenSet(), UnknownAwakenAwardSchedule = unknownAwards,
                    AwakenRewards = awakenRewards.ToFrozenDictionary()
                });
        }
        CharacterExperienceRules? rules = null;
        var path = Path.Combine(directory, "CharacterExperienceRules.json");
        if (File.Exists(path))
        {
            var data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw Error(path, "invalid experience rules object");
            var actualSha = data["ModuleSha256"]?.GetValue<string>();
            bool hashOk = expectedClientSha256 != null
                ? actualSha == expectedClientSha256
                : MintServerProtocolProfiles.IsKnownClientSha256(actualSha);
            if (!hashOk
                || string.IsNullOrWhiteSpace(data["Source"]?.GetValue<string>())) throw Error(path, "unverified experience rule provenance");
            if (data["UsesTargetLevelRow"] is not JsonValue indexRule || !indexRule.TryGetValue<bool>(out var usesTargetRow)
                || data["RetainOverflow"] is not JsonValue overflowRule || !overflowRule.TryGetValue<bool>(out var retainOverflow))
                throw Error(path, "missing or invalid experience indexing/overflow rule");
            var returnCards = data["ReturnOverflowCards"] is JsonValue roc && roc.TryGetValue<bool>(out var rc) && rc;
            rules = new(usesTargetRow, CharacterAttributeCatalog.Text(data, "CurrencyId", path),
                Positive(data, "CurrencyNumerator"), Positive(data, "CurrencyDenominator"), retainOverflow,
                CharacterAttributeCatalog.Text(data, "Source", path), returnCards);
        }
        diagnostics.Add($"Cultivation catalog: {definitions.Count} characters, {expRows.Count} experience rows, {expItems.Count} experience materials; " +
            $"{definitions.Values.Sum(definition => definition.Skills.Count)} decoded skills. Experience policy {(rules == null ? "missing" : "configured with source")}; no invented costs.");
        return new(definitions.ToFrozenDictionary(StringComparer.Ordinal), expRows, expItems.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), rules)
        {
            ExperienceMaterialCosts = expCosts.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
        };
    }

    private static FrozenDictionary<string, CharacterSkillDefinition> ReadCultivationSkills(string character, JsonNode? row,
        FrozenDictionary<string, JsonNode?> effectRows, CombatCatalog combat, CharacterDefinition? actor, List<string> diagnostics)
    {
        var result = new Dictionary<string, CharacterSkillDefinition>(StringComparer.Ordinal);
        foreach (var (field, type) in new[] { ("CharacterAbilityList", (byte)2), ("PassiveAbilityList", (byte)1), ("CityList", (byte)4) })
        {
            if (row?[field] is not JsonArray entries)
            {
                diagnostics.Add($"Character {character}: {field} is missing or unresolved; its skill upgrades are disabled.");
                continue;
            }
            foreach (var entry in entries)
            {
                var id = CharacterAttributeCatalog.Text(entry, "key", character);
                var value = entry?["value"];
                if (value?["AbilityType"]?["value"]?.GetValue<int>() != type) throw Error(id, "mismatched skill type");
                var steps = new Dictionary<uint, CharacterSkillStep>();
                foreach (var cost in value["LevelsCostItems"] as JsonArray ?? [])
                {
                    var costs = (cost?["CostItems"] as JsonArray ?? []).Select(item => new CultivationCost(
                        CharacterAttributeCatalog.Text(item, "ID", id), Positive(item, "Number"))).ToArray();
                    // The native helper charges rows whose Level is current <= Level < target.
                    if (costs.Length == 0) throw Error(id, "empty skill cost row");
                    steps.Add(Nonnegative(cost, "Level"), new(Nonnegative(cost, "RequireTupoLevel"), Nonnegative(cost, "RequireAwakenLevel"), costs));
                }
                var effectRow = effectRows.GetValueOrDefault(id);
                var tag = effectRow?["AbilityGameplayTag"]?["TagName"]?.GetValue<string>() ?? "None";
                var modifiers = new List<EffectModifier>();
                string? gap = null;
                if (type == 1 && Reference(effectRow?["GameplayEffectToActivate"]) is { } reference)
                {
                    if (!combat.Effects.TryGetValue(reference, out var effect)) gap = "missing passive effect " + reference;
                    else if (effect.UnsupportedReason != null || effect.DurationType != EffectDuration.Infinite || effect.Period != 0
                        || effect.RequiredTags.Count > 0 || effect.IgnoredTags.Count > 0 || effect.Tags.Count > 0
                        || effect.BlockedAbilities.Count > 0 || effect.RemoveTags.Count > 0) gap = "conditional or scripted passive effect " + reference;
                    else modifiers.AddRange(effect.Modifiers);
                }
                result.Add(id, new(id, tag, type, steps.ToFrozenDictionary())
                {
                    UpgradeRulesCaptured = value["LevelsCostItems"] is JsonArray,
                    Modifiers = modifiers.ToArray(), MissingEffectEvidence = gap
                });
            }
        }
        // A missing cost Map does not erase separately captured active ability
        // identities. Input abilities and their effect-table tags are enough
        // for display; they provide no upgrade costs or prerequisites.
        if (row?["CharacterAbilityList"] is not JsonArray && actor?.AbilitiesCaptured == true)
        {
            foreach (var ability in actor.Abilities.Where(ability => ability.InputId <= 3))
            {
                var id = ability.Name.StartsWith("Default__", StringComparison.Ordinal) ? ability.Name[9..] : ability.Name;
                if (id.EndsWith("_C", StringComparison.Ordinal)) id = id[..^2];
                var tag = effectRows.GetValueOrDefault(id)?["AbilityGameplayTag"]?["TagName"]?.GetValue<string>();
                if (tag is not ("Ability.Melee" or "Ability.Evade" or "Ability.Skill" or "Ability.UltraSkill")) continue;
                result.TryAdd(id, new(id, tag, 2, FrozenDictionary<uint, CharacterSkillStep>.Empty) { UpgradeRulesCaptured = false });
            }
            diagnostics.Add($"Character {character}: {result.Values.Count(skill => !skill.UpgradeRulesCaptured)} active skill identities from captured actor grants and effect tags; upgrade rules remain unavailable.");
        }
        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<CultivationCost> ParseCosts(string text)
    {
        if (text.Length == 0 || text is "None" or "0") return [];
        return text.Split(',').Select(entry =>
        {
            var parts = entry.Split(':');
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || parts[0] == "None"
                || !long.TryParse(parts[1], out var number) || number <= 0) throw Error(text, "invalid cultivation cost");
            return new CultivationCost(parts[0], number);
        }).ToArray();
    }

    private static string? AwakenDropItem(string drop)
    {
        const string prefix = "drop_";
        if (!drop.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || drop.Length <= prefix.Length)
            return null;
        var item = drop[prefix.Length..];
        return item.StartsWith("BusinessCard_Characterawaken_", StringComparison.OrdinalIgnoreCase)
            ? item : null;
    }
    private static long Positive(JsonNode? row, string field)
    {
        var value = row?[field]?.GetValue<long>() ?? throw Error(field, "missing positive value");
        return value > 0 ? value : throw Error(field, "value must be positive");
    }
    private static uint Nonnegative(JsonNode? row, string field)
    {
        var value = row?[field]?.GetValue<long>() ?? throw Error(field, "missing nonnegative value");
        return value is >= 0 and <= int.MaxValue ? (uint)value : throw Error(field, "value is outside int32 range");
    }
}
