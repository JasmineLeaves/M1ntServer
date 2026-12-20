using MintServer.GameData.Models;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record CharacterCultivationResult(bool Changed, MintServerRpc Operation,
    CharacterData Before, CharacterData After, CharacterAttributes Attributes,
    IReadOnlyList<CharacterExperienceMaterial>? ReturnedCards = null,
    IReadOnlyList<CultivationCost>? AwardedRewards = null);

/// <summary>Costs, progression and reward receipts commit together on the owning world thread.</summary>
public sealed class CharacterCultivationService(PlayerPersistence persistence, GameAssets assets)
{
    private readonly Dictionary<string, long> _recentRequests = new(StringComparer.Ordinal);

    public CharacterCultivationResult Execute(MintServerRpc operation, CharacterCultivationRequest request)
    {
        var saved = persistence.Snapshot;
        var before = saved.Characters.SingleOrDefault(character => character.Slot == request.Character.Slot && character.Serial == request.Character.Serial)
            ?? throw new InvalidDataException("Cultivation character item is not owned.");
        var characterDefinition = assets.Characters[before.Key];
        var definition = assets.Cultivation.For(characterDefinition.CharacterId);
        if (before.Level > int.MaxValue || before.Experience > int.MaxValue) throw new InvalidDataException("Saved cultivation values exceed native int32 fields.");
        if (!assets.CharacterAttributes.Available) throw new InvalidDataException("Cultivation requires complete native base/growth attribute tables.");
        if (operation == MintServerRpc.ServerCharacterBreakthroughRewardGet
            && request.TargetLevel is { } claimed && before.ClaimedBreakthroughRewards.Contains((uint)claimed)
            || operation == MintServerRpc.ServerUpgradeCharacterAbilityToLevel
            && request.AbilityOrEffect is { } skillId && definition.Skills.TryGetValue(skillId, out var skill)
            && request.TargetLevel == CharacterCultivationState.SavedLevel(skill, before))
            return new(false, operation, before, before, Attributes(before));

        var requestKey = RequestKey(operation, request);
        if (IsRecentRequest(requestKey))
            return new(false, operation, before, before, Attributes(before));

        CharacterData? after = null;
        CharacterAttributes? attributes = null;
        IReadOnlyList<CharacterExperienceMaterial> returnedCards = [];
        IReadOnlyList<CultivationCost> awardedRewards = [];
        persistence.Update(data =>
        {
            var character = data.Characters.Single(row => row.Key == before.Key);
            switch (operation)
            {
                case MintServerRpc.ServerCharacterUpgrade:
                    returnedCards = Upgrade(data, character, definition, request.Materials); break;
                case MintServerRpc.ServerCharacterUpgradeWithFullExps:
                    var returnCards = assets.Cultivation.ExperienceRules?.ReturnOverflowCards == true;
                    ApplyExperience(character, definition, allowOverflowReturn: returnCards);
                    if (character.Level == before.Level) throw new InvalidDataException("Saved experience cannot advance this character.");
                    if (returnCards) returnedCards = ReturnCards(data, PlanReturns(character, definition));
                    break;
                case MintServerRpc.ServerCharacterBreakthrough:
                    Breakthrough(data, character, definition); break;
                case MintServerRpc.ServerCharacterAwaken:
                    awardedRewards = Awaken(data, character, definition, request.AbilityOrEffect); break;
                case MintServerRpc.ServerUpgradeCharacterAbility:
                case MintServerRpc.ServerUpgradeCharacterAbilityToLevel:
                    UpgradeSkill(data, character, definition, request.AbilityOrEffect, request.TargetLevel); break;
                case MintServerRpc.ServerCharacterBreakthroughRewardGet:
                    ClaimBreakthrough(data, character, definition, request.TargetLevel); break;
                default: throw new InvalidDataException("Unknown cultivation operation.");
            }
            attributes = Attributes(character);
            after = character;
        });
        _recentRequests[requestKey] = System.Diagnostics.Stopwatch.GetTimestamp();
        return new(true, operation, before, after ?? throw new InvalidOperationException("Missing committed cultivation result."),
            attributes ?? throw new InvalidOperationException("Missing committed attributes."), returnedCards, awardedRewards);
    }

    private CharacterAttributes Attributes(CharacterData character) => assets.CharacterAttributes.Calculate(
        assets.Characters[character.Key], character.Level, character.BreakthroughLevel,
        CharacterCultivationState.AttributeModifiers(assets.Cultivation.For(assets.Characters[character.Key].CharacterId), character));

    private IReadOnlyList<CharacterExperienceMaterial> Upgrade(PlayerData data, CharacterData character, CharacterCultivationDefinition definition,
        IReadOnlyList<CharacterExperienceMaterial> materials)
    {
        var policy = assets.Cultivation.ExperienceRules ?? throw new InvalidDataException("Missing verified experience currency and overflow rules.");
        if (materials.Count is < 1 or > 128 || materials.Select(material => material.Id).Distinct().Count() != materials.Count)
            throw new InvalidDataException("Invalid experience material list.");
        var cap = Stage(definition, character.BreakthroughLevel).MaximumLevel;
        if (character.Level >= cap) throw new InvalidDataException("Character needs breakthrough before using experience materials.");
        var costs = new Dictionary<long, long>();
        var currencyTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long experience = 0;
        long legacyExperience = 0;
        foreach (var material in materials)
        {
            var item = data.Inventory.SingleOrDefault(item => InventoryIdentity(item.InstanceId) == material.Id && item.Container == "backpack")
                ?? throw new InvalidDataException("Experience material is not in the owned backpack.");
            if (item.Locked || material.Quantity <= 0 || item.Quantity < material.Quantity
                || !assets.Cultivation.ExperienceMaterials.TryGetValue(item.TemplateId, out var amount))
                throw new InvalidDataException("Invalid or insufficient experience material.");
            costs.Add(item.InstanceId, material.Quantity);
            experience = checked(experience + checked(amount * material.Quantity));
            if (assets.Cultivation.ExperienceMaterialCosts.TryGetValue(item.TemplateId, out var itemCosts))
            {
                foreach (var cost in itemCosts)
                    currencyTotals[cost.ItemId] = checked(currencyTotals.GetValueOrDefault(cost.ItemId) + checked(cost.Quantity * material.Quantity));
            }
            else
            {
                legacyExperience = checked(legacyExperience + checked(amount * material.Quantity));
            }
        }
        character.Experience = checked(character.Experience + experience);
        ApplyExperience(character, definition, allowOverflowReturn: policy.ReturnOverflowCards);
        if (legacyExperience > 0)
        {
            var numerator = checked((Int128)legacyExperience * policy.CurrencyNumerator);
            var gold = checked((long)((numerator + policy.CurrencyDenominator - 1) / policy.CurrencyDenominator));
            currencyTotals[policy.CurrencyId] = checked(currencyTotals.GetValueOrDefault(policy.CurrencyId) + gold);
        }

        var overflow = character.Experience;
        var plan = policy.ReturnOverflowCards ? PlanReturns(character, definition) : [];
        // Only returned EXP can reduce the current card bill. Previously saved EXP is already paid.
        var refunded = Math.Min(experience, overflow - character.Experience);
        if (refunded > 0 && currencyTotals.TryGetValue(policy.CurrencyId, out var totalGold))
            currencyTotals[policy.CurrencyId] -= checked((long)((Int128)refunded * totalGold / experience));
        var finalCosts = currencyTotals.Where(kv => kv.Value > 0)
            .Select(kv => new CultivationCost(kv.Key, kv.Value)).ToArray();
        AddTemplateCosts(data, finalCosts, costs);
        Spend(data, costs);
        return ReturnCards(data, plan);
    }

    private List<CultivationCost> PlanReturns(CharacterData character, CharacterCultivationDefinition definition)
    {
        var plan = new List<CultivationCost>();
        if (character.Level != Stage(definition, character.BreakthroughLevel).MaximumLevel || character.Experience == 0)
            return plan;
        var catalog = assets.Inventory;
        foreach (var (id, amount) in assets.Cultivation.ExperienceMaterials
            .Where(pair => pair.Value > 0 && (!catalog.Available || catalog.OrdinarySavedItemId(pair.Key) != null))
            .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var count = character.Experience / amount;
            if (count == 0) continue;
            plan.Add(new(catalog.OrdinarySavedItemId(id) ?? id, count));
            character.Experience %= amount; // Keep any sub-card remainder for the next breakthrough.
            if (character.Experience == 0) break;
        }
        return plan;
    }

    private IReadOnlyList<CharacterExperienceMaterial> ReturnCards(PlayerData data, List<CultivationCost> plan)
    {
        var returned = new List<CharacterExperienceMaterial>(plan.Count);
        foreach (var (id, count) in plan)
        {
            var instanceId = assets.Inventory.Available
                ? BackpackStacks.Add(data, assets.Inventory, id, InventoryCatalog.Backpack, count)
                : BackpackStacks.Credit(data, id, count, long.MaxValue);
            returned.Add(new(InventoryIdentity(instanceId), count));
        }
        return returned;
    }

    private void ApplyExperience(CharacterData character, CharacterCultivationDefinition definition, bool allowOverflowReturn = false)
    {
        var before = character.Level;
        var cap = Stage(definition, character.BreakthroughLevel).MaximumLevel;
        while (character.Level < cap)
        {
            var required = assets.Cultivation.ExperienceToNextLevel(definition, character.Level);
            if (character.Experience < required) break;
            character.Experience -= required;
            character.Level = checked(character.Level + 1);
        }
        if (character.Level == cap && character.Experience > 0
            && !allowOverflowReturn
            && assets.Cultivation.ExperienceRules is { RetainOverflow: false })
            throw new InvalidDataException("Overflow conversion requires the native returned experience-card rules.");
        if (character.Level == before && character.Experience == 0) throw new InvalidDataException("No experience to apply.");
        if (character.Experience > int.MaxValue) throw new InvalidDataException("Character experience exceeds the native int32 field.");
    }

    private static void Breakthrough(PlayerData data, CharacterData character, CharacterCultivationDefinition definition)
    {
        var current = Stage(definition, character.BreakthroughLevel);
        var next = Stage(definition, checked(character.BreakthroughLevel + 1));
        if (character.Level != current.MaximumLevel || data.MaximumWorldLevel < next.RequiredWorldLevel || next.MaximumLevel <= current.MaximumLevel)
            throw new InvalidDataException("Character level or maximum world level does not satisfy breakthrough.");
        SpendTemplates(data, next.Costs);
        character.BreakthroughLevel++;
    }

    private static IReadOnlyList<CultivationCost> Awaken(PlayerData data, CharacterData character,
        CharacterCultivationDefinition definition, string? id)
    {
        if (id == null || !definition.AwakenEffects.TryGetValue(id, out var effect) || character.AwakenEffects.Contains(id, StringComparer.OrdinalIgnoreCase)
            || character.AwakenLevel >= definition.MaximumAwakenLevel || effect.MissingEvidence != null)
            throw new InvalidDataException("Awaken effect is unavailable, already unlocked or lacks native effect evidence.");
        var nextStage = checked(character.AwakenLevel + 1);
        if (definition.AwakenEffects.Values.Any(candidate => candidate.SelectionStage == effect.SelectionStage
            && candidate.Id != effect.Id && character.AwakenEffects.Contains(candidate.Id, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("Only one awakening choice may be selected for this stage.");
        if (effect.RequiredQuest is { } quest && !QuestCompleted(data, quest))
            throw new InvalidDataException("Awaken effect quest prerequisite is not complete.");
        if (definition.AwakenAwardGap != null && definition.AwakenAwardStages.Contains(nextStage))
            throw new InvalidDataException(definition.AwakenAwardGap);
        if (definition.AwakenCost.Count == 0) throw new InvalidDataException("Missing awaken cost.");
        SpendTemplates(data, definition.AwakenCost);
        character.AwakenEffects.Add(effect.Id);
        character.AwakenLevel++;
        if (!definition.AwakenRewards.TryGetValue(character.AwakenLevel, out var rewards)) return [];
        foreach (var reward in rewards)
        {
            // Current awaken drop evidence resolves to non-stackable business-card
            // templates. Credit keeps the durable item identity without inventing a
            // container-capacity rule for an item class absent from InventoryCatalog.
            BackpackStacks.Credit(data, reward.ItemId, reward.Quantity, long.MaxValue);
        }
        return rewards;
    }

    private bool IsRecentRequest(string key)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var old in _recentRequests.Where(pair =>
            System.Diagnostics.Stopwatch.GetElapsedTime(pair.Value, now).TotalSeconds > 10).Select(pair => pair.Key).ToArray())
            _recentRequests.Remove(old);
        return _recentRequests.ContainsKey(key);
    }

    private static string RequestKey(MintServerRpc operation, CharacterCultivationRequest request)
    {
        var materials = request.Materials.OrderBy(material => material.Id.Slot).ThenBy(material => material.Id.Serial)
            .Select(material => $"{material.Id.Slot}:{material.Id.Serial}:{material.Quantity}");
        return $"{operation}|{request.Character.Slot}:{request.Character.Serial}|{string.Join(',', materials)}|{request.AbilityOrEffect}|{request.TargetLevel}";
    }

    private static bool QuestCompleted(PlayerData data, string quest)
    {
        foreach (var key in new[] { "quests.completed", "CompletedQuests", "finishedQuests" })
        {
            if (data.Features.TryGetValue(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Array
                && value.EnumerateArray().Any(item => item.ValueKind == System.Text.Json.JsonValueKind.String
                    && string.Equals(item.GetString(), quest, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return data.Features.TryGetValue("quest:" + quest, out var flag)
            && flag.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    private static void UpgradeSkill(PlayerData data, CharacterData character, CharacterCultivationDefinition definition, string? id, int? targetLevel)
    {
        if (id == null || !definition.Skills.TryGetValue(id, out var skill)) throw new InvalidDataException("No captured cost map for this owned character skill.");
        if (skill.MissingEffectEvidence != null) throw new InvalidDataException(skill.MissingEffectEvidence);
        var current = CharacterCultivationState.SavedLevel(skill, character);
        if (targetLevel is <= 0) throw new InvalidDataException("Invalid requested skill level.");
        var target = targetLevel is { } requested ? (uint)requested : checked(current + 1);
        if (target <= current || target > 256 || skill.Type == 1 && target > 1) throw new InvalidDataException("Invalid skill target level.");
        var costs = new List<CultivationCost>();
        for (var level = current; level < target; level++)
        {
            if (!skill.Steps.TryGetValue(level, out var step) || character.BreakthroughLevel < step.RequiredBreakthrough
                || character.AwakenLevel < step.RequiredAwaken || step.Costs.Count == 0)
                throw new InvalidDataException("Missing skill level cost or unmet breakthrough/awaken prerequisite.");
            costs.AddRange(step.Costs);
        }
        SpendTemplates(data, costs);
        foreach (var alias in character.SkillLevels.Keys.Where(key => string.Equals(key, skill.Id, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            character.SkillLevels.Remove(alias);
        }
        character.SkillLevels[skill.Id] = target;
    }

    private void ClaimBreakthrough(PlayerData data, CharacterData character, CharacterCultivationDefinition definition, int? requested)
    {
        if (requested is not { } stage || stage <= 0 || stage > character.BreakthroughLevel)
            throw new InvalidDataException("Breakthrough reward stage is not unlocked.");
        var rewards = Stage(definition, (uint)stage).Rewards;
        if (rewards.Count == 0) throw new InvalidDataException("No captured breakthrough reward for this stage.");
        foreach (var reward in rewards)
        {
            BackpackStacks.Add(data, assets.Inventory, reward.ItemId, InventoryCatalog.Backpack, reward.Quantity);
        }
        character.ClaimedBreakthroughRewards.Add((uint)stage);
    }

    public static CharacterItemId InventoryIdentity(long id) => new(unchecked((uint)id), unchecked((uint)(id >> 32)) | 0x80000000);
    private static CharacterBreakthroughStep Stage(CharacterCultivationDefinition definition, uint stage) =>
        definition.Breakthroughs.TryGetValue(stage, out var row) ? row : throw new InvalidDataException($"Missing breakthrough stage {stage}.");
    private static void SpendTemplates(PlayerData data, IReadOnlyList<CultivationCost> costs)
    {
        var instances = new Dictionary<long, long>();
        AddTemplateCosts(data, costs, instances);
        Spend(data, instances);
    }
    private static void AddTemplateCosts(PlayerData data, IReadOnlyList<CultivationCost> costs, Dictionary<long, long> instances)
    {
        foreach (var group in costs.GroupBy(cost => cost.ItemId, StringComparer.OrdinalIgnoreCase))
        {
            var remaining = group.Aggregate(0L, (total, cost) => cost.Quantity > 0
                ? checked(total + cost.Quantity) : throw new InvalidDataException("Nonpositive cultivation cost."));
            foreach (var item in data.Inventory.Where(item => item.Container == "backpack" && string.Equals(item.TemplateId, group.Key, StringComparison.OrdinalIgnoreCase) && !item.Locked).OrderBy(item => item.InstanceId))
            {
                var available = item.Quantity - instances.GetValueOrDefault(item.InstanceId);
                var consumed = Math.Min(available, remaining);
                if (consumed > 0) instances[item.InstanceId] = checked(instances.GetValueOrDefault(item.InstanceId) + consumed);
                remaining -= consumed;
                if (remaining == 0) break;
            }
            if (remaining != 0) throw new InvalidDataException($"Insufficient cultivation material {group.Key}.");
        }
    }
    private static void Spend(PlayerData data, IReadOnlyDictionary<long, long> instances)
    {
        foreach (var (id, quantity) in instances)
        {
            var item = data.Inventory.Single(item => item.InstanceId == id);
            if (item.Locked || item.Quantity < quantity) throw new InvalidDataException("Cultivation material changed before commit.");
            item.Quantity -= quantity;
            if (item.Quantity == 0) data.Inventory.Remove(item);
        }
    }
}
