using MintServer.GameData.Models;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class PlayerRosterState
{
    private readonly Dictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> _spawnedCharacters = [];
    private readonly Dictionary<string, (uint Level, uint Stage, string Growth, CharacterAttributes Attributes)> _attributeSnapshots = [];
    public string? SelectedCharacter { get; private set; }
    public IReadOnlyDictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> Spawned => _spawnedCharacters;
    public Dictionary<string, (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager)> SpawnedActors => _spawnedCharacters;
    public IDictionary<string, (uint Level, uint Stage, string Growth, CharacterAttributes Attributes)> AttributeSnapshots => _attributeSnapshots;

    public string ActiveCharacter(PlayerData? save, string configuredDefault) =>
        save?.ActiveCharacter ?? SelectedCharacter ?? configuredDefault;

    public void Select(string key) => SelectedCharacter = key;

    public void Register(string key, NetworkGuid pawn, NetworkGuid abilitySystem, NetworkGuid stateManager) =>
        _spawnedCharacters.Add(key, (pawn, abilitySystem, stateManager));

    public bool TryGet(string key, out (NetworkGuid Pawn, NetworkGuid AbilitySystem, NetworkGuid StateManager) components) =>
        _spawnedCharacters.TryGetValue(key, out components);

    public bool Contains(string key) => _spawnedCharacters.ContainsKey(key);
}
