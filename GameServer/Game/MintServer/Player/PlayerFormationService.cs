using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class PlayerFormationService(MintServerPlayerService player) : IPlayerModule
{
    private readonly MintServerPlayerService _player = player;
    private List<PlayerFormationData>? _sessionFormations;
    private int _sessionCurrentFormationIndex;

    public void ResetSession()
    {
        _sessionFormations = null;
        _sessionCurrentFormationIndex = 0;
    }
    public PlayerFormationsSnapshot GetFormationsSnapshot()
    {
        var data = _player.Data;
        var characters = data?.Characters ?? _player.DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList();
        var formations = data?.Formations ?? _sessionFormations ?? PlayerPersistence.DefaultFormations(characters, _player.World.Assets);
        var charactersByKey = characters.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var snapshots = formations.Select(formation => new CharacterFormationSnapshot(
            formation.Name, formation.UgcId, formation.Persistent, formation.PersistentOrder, formation.CharacterKeys.Select(key =>
            {
                if (key == null || !_player.HasFormationLayout(key)) return null;
                var character = charactersByKey[key];
                return new FormationCharacterSnapshot(_player.World.Assets.Characters[key].CharacterId, character.Slot, character.Serial);
            }).ToArray())).ToArray();
        return new(data?.CurrentFormationIndex ?? _sessionCurrentFormationIndex, snapshots);
    }

    public bool SetPersistent(int formationIndex, bool persistent)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)) return false;
        var formation = formations[formationIndex];
        if (formation.Persistent == persistent) return false;
        formation.Persistent = persistent;
        formation.PersistentOrder = persistent
            ? checked(formations.Where((saved, index) => index != formationIndex && saved.Persistent)
                .Select(saved => saved.PersistentOrder).DefaultIfEmpty(0).Max() + 1)
            : 0;
        return SaveFormations(formations, currentIndex);
    }

    public bool ActivateFormation(int formationIndex)
    {
        var (formations, _) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)) return false;
        return SaveFormations(formations, formationIndex);
    }

    public bool RenameFormation(int formationIndex, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return false;
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)) return false;
        formations[formationIndex].Name = name;
        return SaveFormations(formations, currentIndex);
    }

    public bool EquipCharacter(uint slot, uint serial, int formationIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex)
            || FindCharacter(slot, serial) is not { } character || !_player.HasFormationLayout(character.Key)) return false;
        var members = formations[formationIndex].CharacterKeys;
        if (members.Contains(character.Key, StringComparer.Ordinal)) return true;
        var memberIndex = members.FindIndex(key => key == null);
        if (memberIndex < 0) return false;
        members[memberIndex] = character.Key;
        return SaveFormations(formations, currentIndex);
    }

    public bool ChangeCharacterFormation(uint slot, uint serial, int formationIndex, int memberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, memberIndex)
            || FindCharacter(slot, serial) is not { } character || !_player.HasFormationLayout(character.Key)) return false;
        var members = formations[formationIndex].CharacterKeys;
        var previousIndex = members.IndexOf(character.Key);
        if (previousIndex == memberIndex) return true;
        if (previousIndex >= 0)
        {
            members[previousIndex] = members[memberIndex];
        }
        members[memberIndex] = character.Key;
        return SaveFormations(formations, currentIndex);
    }

    public bool UnequipCharacter(int formationIndex, int memberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, memberIndex)) return false;
        formations[formationIndex].CharacterKeys[memberIndex] = null;
        return SaveFormations(formations, currentIndex);
    }

    public bool ExchangeFormationCharacters(int formationIndex, int firstMemberIndex, int secondMemberIndex)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || !ValidMemberIndex(formations, firstMemberIndex)
            || !ValidMemberIndex(formations, secondMemberIndex)) return false;
        (formations[formationIndex].CharacterKeys[firstMemberIndex], formations[formationIndex].CharacterKeys[secondMemberIndex]) =
            (formations[formationIndex].CharacterKeys[secondMemberIndex], formations[formationIndex].CharacterKeys[firstMemberIndex]);
        return SaveFormations(formations, currentIndex);
    }

    public bool ReplaceFormation(int formationIndex, IReadOnlyList<(string CharacterId, uint Slot, uint Serial)> items)
    {
        var (formations, currentIndex) = CopyFormations();
        if (!ValidFormationIndex(formations, formationIndex) || items.Count > formations[formationIndex].CharacterKeys.Count) return false;
        var keys = Enumerable.Repeat<string?>(null, 4).ToList();
        var index = 0;
        foreach (var item in items)
        {
            if (item is ("None", 0, 0))
            {
                index++;
                continue;
            }
            var character = FindCharacter(item.Slot, item.Serial);
            if (character == null || !_player.HasFormationLayout(character.Key) || _player.World.Assets.Characters[character.Key].CharacterId != item.CharacterId
                || keys.Contains(character.Key, StringComparer.Ordinal)) return false;
            keys[index++] = character.Key;
        }
        formations[formationIndex].CharacterKeys = keys;
        return SaveFormations(formations, currentIndex);
    }

    internal (List<PlayerFormationData> Formations, int CurrentIndex) CopyFormations()
    {
        var data = _player.Data;
        var source = data?.Formations ?? _sessionFormations;
        var formations = source == null
            ? PlayerPersistence.DefaultFormations(data?.Characters ?? _player.DefaultRoster()
                .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList(), _player.World.Assets)
            : source.Select(formation => new PlayerFormationData
                { Name = formation.Name, UgcId = formation.UgcId, Persistent = formation.Persistent,
                    PersistentOrder = formation.PersistentOrder, CharacterKeys = formation.CharacterKeys.ToList() }).ToList();
        return (formations, data?.CurrentFormationIndex ?? _sessionCurrentFormationIndex);
    }

    private bool SaveFormations(List<PlayerFormationData> formations, int currentIndex)
    {
        if (formations.Count is < 1 or > 10 || (uint)currentIndex >= (uint)formations.Count
            || formations.Any(formation => formation.CharacterKeys.Count != 4))
            throw new InvalidDataException("Invalid character formation state.");
        // A profile that displays an unavailable saved slot as empty must not erase it
        // when the client sends back its visible team, or overwrite it during a swap.
        var stored = _player.Data?.Formations ?? _sessionFormations;
        if (stored != null)
        {
            if (stored.Count != formations.Count) return false;
            for (var team = 0; team < stored.Count; team++)
            {
                var members = formations[team].CharacterKeys;
                for (var slot = 0; slot < members.Count; slot++)
                {
                    var saved = stored[team].CharacterKeys[slot];
                    if (members[slot] is { } member && member != saved && !_player.HasFormationLayout(member)) return false;
                    if (saved == null || members[slot] == saved || _player.HasFormationLayout(saved)) continue;
                    if (members[slot] != null) return false;
                    members[slot] = saved;
                }
            }
        }
        var ownedKeys = (_player.Data?.Characters ?? _player.DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList())
            .Select(character => character.Key).ToHashSet(StringComparer.Ordinal);
        if (formations.Any(formation => formation.CharacterKeys.OfType<string>().Any(key => !ownedKeys.Contains(key))
            || formation.CharacterKeys.OfType<string>().Distinct(StringComparer.Ordinal).Count() !=
                formation.CharacterKeys.OfType<string>().Count()))
            throw new InvalidDataException("Character formation contains an unowned or duplicate character.");
        var keys = _player.ReplicatedMembers(formations[currentIndex]);
        if (keys.Length == 0) return false;
        var oldKey = _player.CharacterKey;
        var nextKey = keys.Contains(oldKey, StringComparer.Ordinal) ? oldKey : keys[0];
        if (nextKey != oldKey && (!_player.PossessionAcknowledged || _player.PendingTeleport != null
            || _player.World.Actions.IsInState(CharacterState.Dead) || _player.World.Actions.IsInState(CharacterState.HitStun)
            || _player.World.Actions.IsInState(CharacterState.Dialogue) || _player.World.Actions.IsInState(CharacterState.Driving))) return false;
        // Resolve every new actor and outgoing RPC before committing the candidate save.
        var prepared = keys.Where(key => !_player.SpawnedCharacters.ContainsKey(key))
            .ToDictionary(key => key, _player.PrepareCharacterSpawn, StringComparer.Ordinal);
        var controller = _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller");
        var changed = nextKey == oldKey ? ((uint Index, BitBuffer Data)?)null
            : _player.World.PacketProjection.CharacterChanged(_player.World.Profile, _player.World.Assets.Characters[nextKey].CharacterId,
                _player.World.Assets.Characters[oldKey].CharacterId);
        var restartIndex = changed == null ? (uint?)null : _player.World.Profile.Rpc(MintServerRpc.ClientRestart);
        var location = changed == null || _player.World.Profile.UsesReferenceLayouts ? ((uint Index, BitBuffer Data)?)null
            : _player.World.PacketProjection.SetLocation(_player.World.Profile, _player.World.Actors[_player.PawnGuid].Position, _player.LastMove?.ControlRotation);
        var copy = formations.Select(formation => new PlayerFormationData
            { Name = formation.Name, UgcId = formation.UgcId, Persistent = formation.Persistent,
                PersistentOrder = formation.PersistentOrder, CharacterKeys = formation.CharacterKeys.ToList() }).ToList();
        if (_player.Persistence != null)
        {
            _player.Persistence.Update(data =>
            {
                data.Formations = copy;
                data.CurrentFormationIndex = currentIndex;
                data.ActiveCharacter = nextKey;
                if (nextKey != oldKey && _player.LastMove is { } move) _player.WriteSavedPosition(data, move.Location);
            });
        }
        else
        {
            _sessionFormations = copy;
            _sessionCurrentFormationIndex = currentIndex;
        }
        foreach (var (key, layouts) in prepared)
        {
            _player.SpawnCharacter(controller, _player.StateGuid, key, _player.World.Actors[_player.PawnGuid].Position, layouts);
        }
        if (changed is { } change && restartIndex is { } index)
        {
            var character = FindCharacterByKey(nextKey);
            _player.SelectCharacterPawn(controller, nextKey, character.Slot, character.Serial);
            var rpcs = _player.World.ActorObject(controller).Rpcs;
            rpcs.Add(_player.World.PacketProjection.PlayerObject(index, _player.PawnGuid));
            if (location is { } correction) rpcs.Add(correction);
            rpcs.Add(change);
        }
        else _player.RefreshFormationActors(controller, keys);
        _player.FormationReplicationPending = true;
        return true;
    }

    private CharacterData? FindCharacter(uint slot, uint serial) =>
        (_player.Data?.Characters ?? _player.DefaultRoster()
            .Select((key, index) => new CharacterData { Key = key, Slot = checked((uint)index + 1), Serial = 1 }).ToList())
        .SingleOrDefault(character => character.Slot == slot && character.Serial == serial);

    private CharacterData FindCharacterByKey(string key) =>
        _player.Data?.Characters.Single(character => character.Key == key)
        ?? new CharacterData { Key = key, Slot = checked((uint)_player.DefaultRoster().ToList().IndexOf(key) + 1) };


    private static bool ValidFormationIndex(IReadOnlyList<PlayerFormationData> formations, int index) =>
        (uint)index < (uint)formations.Count;

    private static bool ValidMemberIndex(IReadOnlyList<PlayerFormationData> formations, int index) => index is >= 0 and < 4;

}