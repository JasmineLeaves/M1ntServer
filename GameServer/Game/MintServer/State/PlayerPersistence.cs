using MintServer.GameData.Models;
using System.Text.Json;
using System.Data;
using MintServer.Util;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;

namespace MintServer.GameServer.Game.MintServer.State;

/// <summary>Commits detached changes before publishing them to the owning session.</summary>
public sealed class PlayerPersistence
{
    private readonly IPlayerStore _database;
    private readonly GameAssets _assets;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private static readonly Logger Logger = new("MintServerPersistence");
    private Task<long>? _checkpointWrite;
    private PlayerPositionCheckpoint? _checkpointInFlight;
    private PlayerPositionCheckpoint? _queuedCheckpoint;
    private PlayerData _data;
    private Dictionary<string, string> _progressionSignatures = new(StringComparer.Ordinal);
    internal PlayerData Current { get { EnsureOwner(); return _data; } }
    public PlayerData Snapshot
    {
        get { EnsureOwner(); FlushPositionCheckpoints(); return PlayerDataJson.Copy(_data); }
    }

    public PlayerPersistence(IPlayerStore database, GameAssets assets, long accountId, string initialCharacter,
        string defaultAvatarId = PlayerData.DefaultAvatarId, bool unlockAllCharacters = false)
    {
        _database = database;
        _assets = assets;
        _data = database.LoadPlayer(accountId) ?? Create(accountId, initialCharacter, defaultAvatarId, unlockAllCharacters);
        ValidateAssets(_data);
        if (EnsureFormations(_data))
        {
            _data.Revision = database.SavePlayer(_data);
        }
        else if (_data.Revision == 0)
        {
            _data.Revision = database.SavePlayer(_data);
        }
        ValidateAssets(_data);
        _progressionSignatures = ProgressionSignatures(_data);
    }

    private PlayerData Create(long accountId, string character, string defaultAvatarId, bool unlockAllCharacters)
    {
        var data = new PlayerData { AccountId = accountId, ActiveCharacter = character, AvatarId = defaultAvatarId, NextItemId = 1 };
        foreach (var key in _assets.StartingRoster(character, unlockAllCharacters))
        {
            AddOwnedCharacter(data, _assets, key, checked((uint)data.Characters.Count + 1));
        }
        data.NextItemId = Math.Max(data.NextItemId, 2); // Preserve the initial reserved slot on saves without defaults.
        data.Formations = DefaultFormations(data.Characters, _assets);
        return data;
    }

    internal static List<PlayerFormationData> DefaultFormations(IReadOnlyList<CharacterData> characters, GameAssets assets)
    {
        var formations = Enumerable.Range(0, 6)
            .Select(_ => new PlayerFormationData { CharacterKeys = Enumerable.Repeat<string?>(null, 4).ToList() })
            .ToList();
        var usedArchetypes = new HashSet<string>(StringComparer.Ordinal);
        var slot = 0;
        foreach (var character in characters)
        {
            if (slot >= formations[0].CharacterKeys.Count) break;
            var definition = assets.Characters[character.Key];
            if (!definition.ActorConfigurationCaptured) continue;
            var weaponName = assets.WeaponFor(character.Key)?.Name;
            if (usedArchetypes.Contains(definition.Name)
                || (weaponName != null && (weaponName == definition.Name || usedArchetypes.Contains(weaponName))))
                continue;
            usedArchetypes.Add(definition.Name);
            if (weaponName != null) usedArchetypes.Add(weaponName);
            formations[0].CharacterKeys[slot++] = character.Key;
        }
        return formations;
    }

    private bool EnsureFormations(PlayerData data)
    {
        var changed = false;
        if (data.Formations == null || data.Formations.Count == 0)
        {
            data.Formations = DefaultFormations(data.Characters, _assets);
            data.CurrentFormationIndex = 0;
            changed = true;
        }
        var current = data.Formations[data.CurrentFormationIndex];
        for (var index = 0; index < current.CharacterKeys.Count; index++)
        {
            if (current.CharacterKeys[index] is not { } member || _assets.Characters[member].ActorConfigurationCaptured) continue;
            current.CharacterKeys[index] = null;
            changed = true;
        }
        if (current.CharacterKeys.Contains(data.ActiveCharacter, StringComparer.Ordinal)) return changed;
        var selectedFormation = data.Formations.FindIndex(formation =>
            formation.CharacterKeys.Contains(data.ActiveCharacter, StringComparer.Ordinal)
            && formation.CharacterKeys.OfType<string>().All(key => _assets.Characters[key].ActorConfigurationCaptured));
        if (selectedFormation >= 0) data.CurrentFormationIndex = selectedFormation;
        else if (current.CharacterKeys.OfType<string>().FirstOrDefault() is { } key) data.ActiveCharacter = key;
        else
        {
            var recoveredKey = _assets.Characters[data.ActiveCharacter].ActorConfigurationCaptured ? data.ActiveCharacter
                : data.Characters.FirstOrDefault(character => _assets.Characters[character.Key].ActorConfigurationCaptured)?.Key
                    ?? throw new InvalidDataException("Player has no character with captured actor abilities for an active formation.");
            data.ActiveCharacter = recoveredKey;
            current.CharacterKeys[0] = recoveredKey;
        }
        return true;
    }

    public void Update(Action<PlayerData> change)
    {
        EnsureOwner();
        FlushPositionCheckpoints();
        var candidate = PlayerDataJson.Copy(_data);
        change(candidate);
        if (candidate.AccountId != _data.AccountId || candidate.Revision != _data.Revision)
            throw new InvalidDataException("A player mutation cannot change account identity or revision.");
        ValidateAssets(candidate, _progressionSignatures);
        candidate.Revision = _database.SavePlayer(candidate);
        // Copy again: the mutation callback may have retained references to candidate collections.
        _data = PlayerDataJson.Copy(candidate);
        _progressionSignatures = ProgressionSignatures(_data);
    }

    public void QueuePositionCheckpoint(double x, double y, double z, string? map, string? scene)
    {
        EnsureOwner();
        CompletePositionCheckpoint(block: false);
        if (_database is not IPlayerCheckpointStore)
        {
            Update(data =>
            {
                data.Position = [x, y, z];
                data.PositionMap = map;
                data.PositionScene = scene;
            });
            return;
        }

        var current = _data;
        var checkpoint = new PlayerPositionCheckpoint(current.AccountId, current.Revision, x, y, z, map, scene);
        if (_checkpointWrite != null)
        {
            _queuedCheckpoint = checkpoint;
            return;
        }
        StartPositionCheckpoint(checkpoint);
    }

    public void FlushPositionCheckpoints()
    {
        EnsureOwner();
        while (_checkpointWrite != null)
            CompletePositionCheckpoint(block: true);
    }

    private void StartPositionCheckpoint(PlayerPositionCheckpoint checkpoint)
    {
        try
        {
            _checkpointInFlight = checkpoint;
            _checkpointWrite = ((IPlayerCheckpointStore)_database).QueuePositionCheckpointAsync(checkpoint);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            _checkpointInFlight = null;
            _checkpointWrite = null;
            Logger.Warn($"Position checkpoint for account {checkpoint.AccountId} could not be queued: {exception.Message}");
        }
    }

    private void CompletePositionCheckpoint(bool block)
    {
        if (_checkpointWrite == null || !block && !_checkpointWrite.IsCompleted) return;
        var task = _checkpointWrite;
        var checkpoint = _checkpointInFlight!;
        _checkpointWrite = null;
        _checkpointInFlight = null;
        try
        {
            var revision = task.GetAwaiter().GetResult();
            if (_data.AccountId != checkpoint.AccountId || _data.Revision != checkpoint.ExpectedRevision)
                throw new DBConcurrencyException("Queued checkpoint completed against an unexpected player revision.");
            _data.Position = [checkpoint.X, checkpoint.Y, checkpoint.Z];
            _data.PositionMap = checkpoint.Map;
            _data.PositionScene = checkpoint.Scene;
            _data.Revision = revision;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.DBConcurrencyException
            or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
        {
            Logger.Warn($"Position checkpoint for account {checkpoint.AccountId} failed: {exception.Message}");
        }

        if (_queuedCheckpoint is { } queued)
        {
            _queuedCheckpoint = null;
            StartPositionCheckpoint(queued with { ExpectedRevision = _data.Revision });
        }
    }

    // Initial and drawn characters use the same captured default association, if one exists.
    internal static void AddOwnedCharacter(PlayerData data, GameAssets assets, string key, uint slot)
    {
        var owned = new CharacterData { Key = key, Slot = slot };
        data.Characters.Add(owned);
        if (assets.WeaponFor(key) is not { } weapon) return;
        var weaponKey = assets.Characters[key].WeaponKey ?? assets.Weapons.Single(pair => pair.Value == weapon).Key;
        var id = data.NextItemId;
        data.NextItemId = checked(id + 1);
        data.Weapons.Add(new() { InstanceId = id, TemplateId = weaponKey });
        owned.WeaponId = id;
    }

    public void AddCharacter(string key)
    {
        Update(data =>
        {
            if (data.Characters.Any(row => row.Key == key)) throw new InvalidOperationException("Character is already owned.");
            data.Characters.Add(new() { Key = key, Slot = checked(data.Characters.Max(row => row.Slot) + 1) });
        });
    }

    public long AddWeapon(string templateId)
    {
        var id = 0L;
        Update(data =>
        {
            id = data.NextItemId;
            data.NextItemId = checked(id + 1);
            data.Weapons.Add(new() { InstanceId = id, TemplateId = templateId });
        });
        return id;
    }

    public void EquipWeapon(string characterKey, long? weaponId)
    {
        Update(data =>
        {
            var character = data.Characters.Single(row => row.Key == characterKey);
            if (weaponId is { } id)
            {
                var weapon = data.Weapons.Single(row => row.InstanceId == id);
                if (!_assets.Weapons.TryGetValue(weapon.TemplateId, out var definition) || _assets.WeaponFor(characterKey) != definition)
                    throw new InvalidDataException("Weapon does not match this character's supported archetype.");
            }
            character.WeaponId = weaponId;
        });
    }

    public void SetInventoryQuantity(string container, string templateId, long quantity)
    {
        if (quantity < 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        Update(data =>
        {
            var item = data.Inventory.SingleOrDefault(row => row.Container == container && row.TemplateId == templateId);
            if (quantity == 0)
            {
                if (item != null) data.Inventory.Remove(item);
                return;
            }
            if (item == null)
            {
                item = new() { InstanceId = data.NextItemId, Container = container, TemplateId = templateId };
                data.NextItemId = checked(data.NextItemId + 1);
                data.Inventory.Add(item);
            }
            item.Quantity = quantity;
        });
    }

    public void SetFeature(string key, JsonElement value) => Update(data => data.Features[key] = value.Clone());

    private void ValidateAssets(PlayerData data, IReadOnlyDictionary<string, string>? unchangedProgression = null)
    {
        if (data.Characters.Any(row => !_assets.Characters.ContainsKey(row.Key)) || data.Weapons.Any(row => !_assets.Weapons.ContainsKey(row.TemplateId)))
            throw new InvalidDataException("Saved character or weapon is missing from the asset catalog.");
        if (data.Formations == null || data.Formations.Count > 10 || data.Formations.Any(formation => formation.CharacterKeys == null
            || formation.CharacterKeys.Count != 4
            || formation.CharacterKeys.Any(key => key != null && data.Characters.All(character => character.Key != key))))
            throw new InvalidDataException("Saved character formation is malformed or references an unowned character.");
        if (data.Formations.Count > 0 && (uint)data.CurrentFormationIndex >= (uint)data.Formations.Count)
            throw new InvalidDataException("Saved current formation index is outside the formation list.");
        foreach (var character in data.Characters)
        {
            var signature = ProgressionSignature(character);
            if (unchangedProgression?.TryGetValue(character.Key, out var prior) == true && prior == signature)
                continue;
            var characterDefinition = _assets.Characters[character.Key];
            if (_assets.CharacterAttributes.Available)
            {
                var modifiers = _assets.Cultivation.Characters.TryGetValue(characterDefinition.CharacterId, out var cultivation)
                    ? CharacterCultivationState.AttributeModifiers(cultivation, character) : [];
                _ = _assets.CharacterAttributes.Calculate(characterDefinition, character.Level, character.BreakthroughLevel, modifiers);
            }
            if (!_assets.Cultivation.Characters.TryGetValue(characterDefinition.CharacterId, out var definition))
            {
                if (character.AwakenLevel != 0 || character.SkillLevels.Count != 0 || character.AwakenEffects.Count != 0)
                    throw new InvalidDataException("Saved cultivation needs native character rules.");
                continue;
            }
            if (character.SkillLevels.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != character.SkillLevels.Count
                || character.AwakenEffects.Distinct(StringComparer.OrdinalIgnoreCase).Count() != character.AwakenEffects.Count)
                throw new InvalidDataException("Duplicate saved cultivation name.");
            if (character.AwakenLevel != character.AwakenEffects.Count || character.AwakenLevel > definition.MaximumAwakenLevel
                || character.AwakenEffects.Any(id => !definition.AwakenEffects.ContainsKey(id)))
                throw new InvalidDataException("Invalid saved awaken selection or level.");
            foreach (var (id, level) in character.SkillLevels)
            {
                if (!definition.Skills.TryGetValue(id, out var skill) || level < skill.InitialLevel
                    || skill.UpgradeRulesCaptured && level > skill.InitialLevel && !skill.Steps.ContainsKey(level - 1) || skill.Type == 1 && level > 1)
                    throw new InvalidDataException("Invalid saved character skill level.");
                if (!skill.UpgradeRulesCaptured) continue;
                for (var previous = skill.InitialLevel; previous < level; previous++)
                {
                    if (!skill.Steps.TryGetValue(previous, out var step) || character.BreakthroughLevel < step.RequiredBreakthrough
                        || character.AwakenLevel < step.RequiredAwaken)
                        throw new InvalidDataException("Saved skill level does not satisfy its native prerequisite steps.");
                }
            }
        }
    }

    private static Dictionary<string, string> ProgressionSignatures(PlayerData data) =>
        data.Characters.ToDictionary(character => character.Key, ProgressionSignature, StringComparer.Ordinal);

    private static string ProgressionSignature(CharacterData character) => string.Join("|",
        character.Level.ToString(System.Globalization.CultureInfo.InvariantCulture),
        character.BreakthroughLevel.ToString(System.Globalization.CultureInfo.InvariantCulture),
        character.AwakenLevel.ToString(System.Globalization.CultureInfo.InvariantCulture),
        string.Join(",", character.SkillLevels.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key + ":" + pair.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        string.Join(",", character.AwakenEffects));

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Only the world receive thread can mutate or snapshot player state.");
    }
}
