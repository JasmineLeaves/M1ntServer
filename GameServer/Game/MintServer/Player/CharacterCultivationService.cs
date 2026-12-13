using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record CharacterCultivationResult(bool Changed, MintServerRpc Operation,
    CharacterData Before, CharacterData After, CharacterAttributes Attributes,
    IReadOnlyList<CharacterExperienceMaterial>? ReturnedCards = null);

/// <summary>Costs, progression and reward receipts commit together on the owning world thread.</summary>
public sealed class CharacterCultivationService(PlayerPersistence persistence, GameAssets assets)
{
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
            && request.TargetLevel == skill.SavedLevel(before))
            return new(false, operation, before, before, Attributes(before));

        CharacterData? after = null;
        CharacterAttributes? attributes = null;
        IReadOnlyList<CharacterExperienceMaterial> returnedCards = [];
        persistence.Update(data =>
        {
            var character = data.Characters.Single(row => row.Key == before.Key);
            switch (operation)
            {
                case MintServerRpc.ServerCharacterUpgrade:
                    returnedCards = Upgrade(data, character, definition, request.Materials); break;
                case MintServerRpc.ServerCharacterUpgradeWithFullExps:
                    ApplyExperience(character, definition);
                    if (character.Level == before.Level) throw new InvalidDataException("Saved experience cannot advance this character.");
                    break;
                case MintServerRpc.ServerCharacterBreakthrough:
                    Breakthrough(data, character, definition); break;
                case MintServerRpc.ServerCharacterAwaken:
                    Awaken(data, character, definition, request.AbilityOrEffect); break;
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
        return new(true, operation, before, after ?? throw new InvalidOperationException("Missing committed cultivation result."),
            attributes ?? throw new InvalidOperationException("Missing committed attributes."), returnedCards);
    }

    private CharacterAttributes Attributes(CharacterData character) => assets.CharacterAttributes.Calculate(
        assets.Characters[character.Key], character.Level, character.BreakthroughLevel,
        assets.Cultivation.AttributeModifiers(assets.Cultivation.For(assets.Characters[character.Key].CharacterId), character));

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

        var returned = new List<CharacterExperienceMaterial>();
        if (character.Level == cap && character.Experience > 0 && policy.ReturnOverflowCards)
        {
            var overflow = character.Experience;
            character.Experience = 0;
            if (experience > 0 && currencyTotals.TryGetValue(policy.CurrencyId, out var totalGold) && totalGold > 0)
            {
                var refundGold = checked((long)((Int128)overflow * totalGold / experience));
                currencyTotals[policy.CurrencyId] = Math.Max(0L, totalGold - refundGold);
            }
            var remainingOverflow = overflow;
            var returnPlan = new List<(string TemplateId, long Count)>();
            foreach (var pair in assets.Cultivation.ExperienceMaterials
                .Where(p => p.Value > 0)
                .OrderByDescending(p => p.Value))
            {
                var count = remainingOverflow / pair.Value;
                if (count <= 0) continue;
                returnPlan.Add((pair.Key, count));
                remainingOverflow -= count * pair.Value;
                if (remainingOverflow == 0) break;
            }
            // Commit material consumption and refund currency first, then apply returned cards
            var currencyCosts = currencyTotals
                .Where(kv => kv.Value > 0)
                .Select(kv => new CultivationCost(kv.Key, kv.Value))
                .ToArray();
            AddTemplateCosts(data, currencyCosts, costs);
            Spend(data, costs);
            foreach (var (templateId, count) in returnPlan)
            {
                var addedId = AddOverflowCardToInventory(data, templateId, count);
                if (addedId > 0) returned.Add(new(InventoryIdentity(addedId), count));
            }
            return returned;
        }

        var finalCosts = currencyTotals
            .Where(kv => kv.Value > 0)
            .Select(kv => new CultivationCost(kv.Key, kv.Value))
            .ToArray();
        AddTemplateCosts(data, finalCosts, costs);
        Spend(data, costs);
        return returned;
    }

    private long AddOverflowCardToInventory(PlayerData data, string templateId, long quantity)
    {
        if (assets.Inventory.Available)
        {
            BackpackStacks.Add(data, assets.Inventory, templateId, InventoryCatalog.Backpack, quantity);
            return data.Inventory.FirstOrDefault(i => i.Container == InventoryCatalog.Backpack
                && string.Equals(i.TemplateId, templateId, StringComparison.OrdinalIgnoreCase))?.InstanceId ?? 0;
        }
        var existing = data.Inventory.FirstOrDefault(i => i.Container == InventoryCatalog.Backpack
            && string.Equals(i.TemplateId, templateId, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Quantity = checked(existing.Quantity + quantity);
            return existing.InstanceId;
        }
        var nextId = data.Inventory.Count == 0 ? 1L : data.Inventory.Max(i => i.InstanceId) + 1L;
        data.Inventory.Add(new() { InstanceId = nextId, Container = InventoryCatalog.Backpack, TemplateId = templateId, Quantity = quantity });
        return nextId;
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

    private static void Awaken(PlayerData data, CharacterData character, CharacterCultivationDefinition definition, string? id)
    {
        if (id == null || !definition.AwakenEffects.TryGetValue(id, out var effect) || character.AwakenEffects.Contains(id, StringComparer.OrdinalIgnoreCase)
            || character.AwakenLevel >= definition.MaximumAwakenLevel || effect.MissingEvidence != null)
            throw new InvalidDataException("Awaken effect is unavailable, already unlocked or lacks native effect evidence.");
        if (definition.AwakenAwardGap != null && (definition.UnknownAwakenAwardSchedule
            || definition.AwakenAwardStages.Contains(character.AwakenLevel + 1)))
            throw new InvalidDataException(definition.AwakenAwardGap);
        if (definition.AwakenCost.Count == 0) throw new InvalidDataException("Missing awaken cost.");
        SpendTemplates(data, definition.AwakenCost);
        character.AwakenEffects.Add(effect.Id);
        character.AwakenLevel++;
    }

    private static void UpgradeSkill(PlayerData data, CharacterData character, CharacterCultivationDefinition definition, string? id, int? targetLevel)
    {
        if (id == null || !definition.Skills.TryGetValue(id, out var skill)) throw new InvalidDataException("No captured cost map for this owned character skill.");
        if (skill.MissingEffectEvidence != null) throw new InvalidDataException(skill.MissingEffectEvidence);
        var current = skill.SavedLevel(character);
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
