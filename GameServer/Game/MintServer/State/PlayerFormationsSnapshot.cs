namespace MintServer.GameServer.Game.MintServer.State;

public sealed record FormationCharacterSnapshot(string CharacterId, uint Slot, uint Serial);

public sealed record CharacterFormationSnapshot(
    string Name,
    string UgcId,
    bool Persistent,
    long PersistentOrder,
    IReadOnlyList<FormationCharacterSnapshot?> Slots);

public sealed record PlayerFormationsSnapshot(
    int CurrentIndex,
    IReadOnlyList<CharacterFormationSnapshot> Formations);
