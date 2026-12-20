using System.Collections.Frozen;
using System.Text.Json;
using MintServer.Database;

namespace MintServer.GameData.Catalogs;

internal sealed class CharacterAppearanceCatalog
{
    private sealed record Appearance(string Id, string? CharacterId);
    private sealed record CatalogData(Dictionary<string, string> DefaultFashions,
        Dictionary<string, string[]> CharacterFashions, string[] OtherAppearances);

    private const string LegacyDefaultFashionId = "DefaultFashion";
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
            if (!ValidId(id) || NameComparer.Equals(id, LegacyDefaultFashionId)
                || !appearances.TryAdd(id, new(id, characterId)))
                throw new InvalidDataException($"Invalid or duplicate appearance {id}: {path}");
        }
    }



    internal string? EquippedId(string characterId, string selectedId)
    {
        if (!_defaults.TryGetValue(characterId, out var defaultId)) return null;
        // The equipped default sentinel selects the model from DT_DefaultAppearanceData.
        return NameComparer.Equals(defaultId, selectedId) ? LegacyDefaultFashionId : selectedId;
    }


    // The permissive legacy save fallback must not authorize an incoming equip request.


    internal string? ResolveId(string characterId, string id)
    {
        if (NameComparer.Equals(id, LegacyDefaultFashionId))
            return _defaults.GetValueOrDefault(characterId) ?? LegacyDefaultFashionId;
        if (_appearances.TryGetValue(id, out var appearance))
            return NameComparer.Equals(characterId, appearance.CharacterId) ? appearance.Id : null;
        return _defaults.ContainsKey(characterId) ? null : id;
    }



    internal string DefaultId(string characterId) => _defaults.GetValueOrDefault(characterId) ?? LegacyDefaultFashionId;
    internal bool HasDefault(string characterId) => _defaults.ContainsKey(characterId);
    internal string? FindCanonicalId(string id) => _appearances.TryGetValue(id, out var appearance) ? appearance.Id : null;
    internal IReadOnlyList<string> AllAppearanceIds =>
        _appearances.Values.Select(a => a.Id).Order(StringComparer.Ordinal).ToArray();

    private static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 254
        && !NameComparer.Equals(id, "None");
}
