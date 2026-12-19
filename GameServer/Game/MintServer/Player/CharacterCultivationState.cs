using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;

namespace MintServer.GameServer.Game.MintServer.State;

internal static class CharacterCultivationState
{
    public static uint SavedLevel(CharacterSkillDefinition skill, CharacterData character)
    {
        var matches = character.SkillLevels.Where(pair => string.Equals(pair.Key, skill.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1) throw new InvalidDataException($"Duplicate saved skill name {skill.Id}.");
        return matches.Length == 0 ? skill.InitialLevel : matches[0].Value;
    }

    public static uint SkillLevel(CharacterCultivationDefinition definition, CharacterData character, string skillId)
    {
        if (!definition.Skills.TryGetValue(skillId, out var skill)) return 1;
        var level = SavedLevel(skill, character);
        foreach (var id in character.AwakenEffects)
            level = checked(level + definition.AwakenEffects[id].SkillBonuses.GetValueOrDefault(skill.Id));
        return level;
    }

    public static IReadOnlyList<EffectModifier> AttributeModifiers(CharacterCultivationDefinition definition, CharacterData character)
    {
        var result = new List<EffectModifier>();
        foreach (var id in character.AwakenEffects)
        {
            if (!definition.AwakenEffects.TryGetValue(id, out var effect)) throw new InvalidDataException($"Unknown saved awaken effect {id}.");
            if (effect.MissingEvidence != null) throw new InvalidDataException($"Awaken effect {id}: {effect.MissingEvidence}.");
            result.AddRange(effect.Modifiers);
        }
        foreach (var skill in definition.Skills.Values.Where(skill => skill.Type == 1 && SavedLevel(skill, character) > 0))
        {
            if (skill.MissingEffectEvidence != null) throw new InvalidDataException($"Passive skill {skill.Id}: {skill.MissingEffectEvidence}.");
            result.AddRange(skill.Modifiers);
        }
        return result;
    }
}