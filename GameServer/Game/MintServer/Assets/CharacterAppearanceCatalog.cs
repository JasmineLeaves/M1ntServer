using System.Collections.Frozen;
using System.Text.Json;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Assets;

internal sealed class CharacterAppearanceCatalog
{
    private sealed record Appearance(string Id, string? CharacterId);
    private sealed record CatalogData(Dictionary<string, string> DefaultFashions,
        Dictionary<string, string[]> CharacterFashions, string[] OtherAppearances);

    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;
    private readonly FrozenDictionary<string, string> _defaults;
    private readonly FrozenDictionary<string, Appearance> _appearances;

    public static CharacterAppearanceCatalog Empty { get; } = new(new(), new());

    private CharacterAppearanceCatalog(Dictionary<string, string> defaults, Dictionary<string, Appearance> appearances)
    {
        _defaults = defaults.ToFrozenDictionary(NameComparer);
        _appearances = appearances.ToFrozenDictionary(NameComparer);
    }

    public static CharacterAppearanceCatalog Load(string path)
    {
        if (!File.Exists(path)) return Empty;
        CatalogData? data;
        try
        {
            data = JsonSerializer.Deserialize<CatalogData>(File.ReadAllText(path));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid character appearance catalog: {path}", exception);
        }
        if (data?.DefaultFashions == null || data.CharacterFashions == null || data.OtherAppearances == null)
            throw new InvalidDataException($"Incomplete character appearance catalog: {path}");

        var appearances = new Dictionary<string, Appearance>(NameComparer);
        foreach (var (characterId, ids) in data.CharacterFashions)
        {
            if (!ValidId(characterId) || ids == null)
                throw new InvalidDataException($"Invalid fashion group {characterId}: {path}");
            foreach (var id in ids) Add(id, characterId);
        }
        foreach (var id in data.OtherAppearances) Add(id, null);

        var defaults = new Dictionary<string, string>(NameComparer);
        foreach (var (characterId, id) in data.DefaultFashions)
        {
            if (id == null || !appearances.TryGetValue(id, out var appearance)
                || !NameComparer.Equals(characterId, appearance.CharacterId) || !defaults.TryAdd(characterId, appearance.Id))
                throw new InvalidDataException($"Invalid default fashion {id} for {characterId}: {path}");
        }
        return new(defaults, appearances);

        void Add(string id, string? characterId)
        {
            if (!ValidId(id) || NameComparer.Equals(id, CharacterData.LegacyDefaultFashionId)
                || !appearances.TryAdd(id, new(id, characterId)))
                throw new InvalidDataException($"Invalid or duplicate appearance {id}: {path}");
        }
    }

    public CharacterFashionDye Selection(string characterId, CharacterData? saved)
    {
        var defaultId = _defaults.GetValueOrDefault(characterId) ?? CharacterData.LegacyDefaultFashionId;
        if (saved == null) return new(defaultId, -1);
        var selectedId = ResolveId(characterId, saved.FashionId);
        if (selectedId == null) return new(defaultId, DefaultDye(saved, defaultId));

        // Old saves can carry the implicit default marker and store its dye only in the history map.
        var legacyDefault = defaultId != CharacterData.LegacyDefaultFashionId
            && NameComparer.Equals(saved.FashionId, CharacterData.LegacyDefaultFashionId);
        var dye = legacyDefault && saved.DyeId == -1 ? DefaultDye(saved, defaultId) : saved.DyeId;
        return new(selectedId, dye);
    }

    public CharacterFashionDye ActorSelection(string characterId, CharacterData? saved)
    {
        var selected = Selection(characterId, saved);
        return selected with { FashionId = EquippedId(characterId, selected.FashionId) ?? selected.FashionId };
    }

    public string? EquippedId(string characterId, string selectedId)
    {
        if (!_defaults.TryGetValue(characterId, out var defaultId)) return null;
        // The equipped default sentinel selects the model from DT_DefaultAppearanceData.
        return NameComparer.Equals(defaultId, selectedId) ? CharacterData.LegacyDefaultFashionId : selectedId;
    }

    public CharacterFashionDye[] Dyes(string characterId, CharacterData saved, CharacterFashionDye selected)
    {
        var dyes = new Dictionary<string, int>(NameComparer) { [selected.FashionId] = selected.DyeId };
        if (_defaults.TryGetValue(characterId, out var defaultId))
            dyes.TryAdd(defaultId, DefaultDye(saved, defaultId));
        foreach (var (id, dye) in saved.FashionDyes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (ResolveId(characterId, id) is { } resolved)
                dyes.TryAdd(resolved, saved.FashionDyes.TryGetValue(resolved, out var exactDye) ? exactDye : dye);
        }
        return new[] { selected }.Concat(dyes.Where(pair => !NameComparer.Equals(pair.Key, selected.FashionId))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new CharacterFashionDye(pair.Key, pair.Value))).ToArray();
    }

    // The permissive legacy save fallback must not authorize an incoming equip request.
    internal string EquipId(string characterId, string id) =>
        _defaults.ContainsKey(characterId) && ResolveId(characterId, id) is { } resolved ? resolved
            : throw new InvalidDataException($"Unknown fashion '{id}' for character '{characterId}'.");

    internal int DyeFor(string characterId, string id, CharacterData saved) =>
        NameComparer.Equals(_defaults.GetValueOrDefault(characterId), id) ? DefaultDye(saved, id) : SavedDye(saved, id) ?? -1;

    internal string? ResolveId(string characterId, string id)
    {
        if (NameComparer.Equals(id, CharacterData.LegacyDefaultFashionId))
            return _defaults.GetValueOrDefault(characterId) ?? CharacterData.LegacyDefaultFashionId;
        if (_appearances.TryGetValue(id, out var appearance))
            return NameComparer.Equals(characterId, appearance.CharacterId) ? appearance.Id : null;
        return _defaults.ContainsKey(characterId) ? null : id;
    }

    private static int DefaultDye(CharacterData saved, string defaultId) =>
        SavedDye(saved, defaultId) ?? SavedDye(saved, CharacterData.LegacyDefaultFashionId) ?? -1;

    private static int? SavedDye(CharacterData saved, string id)
    {
        if (saved.FashionDyes.TryGetValue(id, out var dye)) return dye;
        foreach (var (key, value) in saved.FashionDyes)
            if (NameComparer.Equals(key, id)) return value;
        return null;
    }

    private static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 254
        && !NameComparer.Equals(id, "None");
}
