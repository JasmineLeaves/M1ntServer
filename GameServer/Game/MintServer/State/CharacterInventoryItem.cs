using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.State;

public sealed record CharacterFashionDye(string FashionId, int DyeId);

public sealed record CharacterInventoryItem(
    string ItemId,
    uint Slot,
    uint Serial,
    int Level,
    int Experience,
    string FashionId,
    int DyeId)
{
    public uint BreakthroughLevel { get; init; }
    public uint AwakenLevel { get; init; }
    public string? EquippedFashionId { get; init; }
    public IReadOnlyList<CharacterFashionDye> FashionDyes { get; init; } = [];
    public IReadOnlyList<CharacterSkillLevel> Skills { get; init; } = [];
    public IReadOnlyList<CharacterSkillLevel> CitySkills { get; init; } = [];
    public IReadOnlyList<string> PassiveSkills { get; init; } = [];
    public IReadOnlyList<CharacterAwakenEffect> AwakenEffects { get; init; } = [];
    public IReadOnlyList<uint> ClaimedBreakthroughRewards { get; init; } = [];
    public CharacterAttributes Attributes { get; init; } = CharacterAttributes.ServerDefaults;
    public CharacterVitals? Vitals { get; init; }
}
