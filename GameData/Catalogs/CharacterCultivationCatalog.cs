using System.Collections.Frozen;
using MintServer.Database;

namespace MintServer.GameData.Catalogs;

public sealed record CultivationCost(string ItemId, long Quantity);
public sealed record CharacterBreakthroughStep(uint MaximumLevel, uint RequiredWorldLevel,
    IReadOnlyList<CultivationCost> Costs, IReadOnlyList<CultivationCost> Rewards);
public sealed record CharacterSkillStep(uint RequiredBreakthrough, uint RequiredAwaken, IReadOnlyList<CultivationCost> Costs);
public sealed record CharacterSkillDefinition(string Id, string Tag, byte Type,
    IReadOnlyDictionary<uint, CharacterSkillStep> Steps)
{
    public uint InitialLevel => Type == 2 ? 1U : 0U;
    public bool UpgradeRulesCaptured { get; init; } = true;
    public IReadOnlyList<EffectModifier> Modifiers { get; init; } = [];
    public string? MissingEffectEvidence { get; init; }

}
public sealed record CharacterAwakenDefinition(string Id, IReadOnlyDictionary<string, uint> SkillBonuses,
    IReadOnlyList<EffectModifier> Modifiers, string? MissingEvidence)
{
    /// <summary>Permanent gameplay effects that must be installed on the live GAS actor.</summary>
    public IReadOnlyList<string> BuffEffects { get; init; } = [];
    /// <summary>The awakening stage represented by this choice (Effect3/resonance_3 both map to 3).</summary>
    public uint SelectionStage { get; init; }
    public bool IsResonance { get; init; }
    public string? RequiredQuest { get; init; }
}
public sealed record CharacterCultivationDefinition(string ExperiencePack,
    IReadOnlyDictionary<uint, CharacterBreakthroughStep> Breakthroughs,
    uint MaximumAwakenLevel, IReadOnlyList<CultivationCost> AwakenCost,
    IReadOnlyDictionary<string, CharacterAwakenDefinition> AwakenEffects,
    IReadOnlyDictionary<string, CharacterSkillDefinition> Skills, string? AwakenAwardGap)
{
    public IReadOnlySet<uint> AwakenAwardStages { get; init; } = new HashSet<uint>();
    public bool UnknownAwakenAwardSchedule { get; init; }
    public IReadOnlyDictionary<uint, IReadOnlyList<CultivationCost>> AwakenRewards { get; init; }
        = FrozenDictionary<uint, IReadOnlyList<CultivationCost>>.Empty;
}
public sealed record CharacterExperienceRules(bool UsesTargetLevelRow, string CurrencyId, long CurrencyNumerator,
    long CurrencyDenominator, bool RetainOverflow, string Source, bool ReturnOverflowCards = false);

/// <summary>Captured rules only. Missing inputs disable the operation that requires them.</summary>
public sealed class CharacterCultivationCatalog(
    IReadOnlyDictionary<string, CharacterCultivationDefinition> characters,
    IReadOnlyDictionary<string, long> experienceRows,
    IReadOnlyDictionary<string, long> experienceMaterials,
    CharacterExperienceRules? experienceRules)
{
    public static CharacterCultivationCatalog Empty { get; } = new(
        FrozenDictionary<string, CharacterCultivationDefinition>.Empty,
        FrozenDictionary<string, long>.Empty, FrozenDictionary<string, long>.Empty, null);
    public IReadOnlyDictionary<string, CharacterCultivationDefinition> Characters { get; } = characters;
    public IReadOnlyDictionary<string, long> ExperienceMaterials { get; } = experienceMaterials;
    public IReadOnlyDictionary<string, IReadOnlyList<CultivationCost>> ExperienceMaterialCosts { get; init; }
        = FrozenDictionary<string, IReadOnlyList<CultivationCost>>.Empty;
    public CharacterExperienceRules? ExperienceRules { get; } = experienceRules;

    public CharacterCultivationDefinition For(string id) => Characters.TryGetValue(id, out var character) ? character
        : throw new InvalidDataException($"No captured cultivation rules for character {id}.");

    public long ExperienceToNextLevel(CharacterCultivationDefinition character, uint currentLevel)
    {
        var rules = ExperienceRules ?? throw new InvalidDataException("Character experience indexing, currency and overflow evidence is missing.");
        var row = character.ExperiencePack + "_" + (rules.UsesTargetLevelRow ? checked(currentLevel + 1) : currentLevel);
        return experienceRows.TryGetValue(row, out var value) && value > 0 ? value
            : throw new InvalidDataException($"Missing character experience row {row}.");
    }

}
