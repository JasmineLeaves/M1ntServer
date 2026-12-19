using MintServer.Database;
using MintServer.GameData.Models;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Player;

internal static class PlayerAppearanceState
{
    private const string LegacyDefaultFashionId = "DefaultFashion";
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    public static CharacterFashionDye Selection(CharacterAppearanceCatalog catalog, string characterId, CharacterData? saved)
    {
        var defaultId = catalog.DefaultId(characterId);
        if (saved == null) return new(defaultId, -1);
        var selectedId = catalog.ResolveId(characterId, saved.FashionId);
        if (selectedId == null) return new(defaultId, DefaultDye(saved, defaultId));
        var legacyDefault = defaultId != LegacyDefaultFashionId
            && NameComparer.Equals(saved.FashionId, LegacyDefaultFashionId);
        var dye = legacyDefault && saved.DyeId == -1 ? DefaultDye(saved, defaultId) : saved.DyeId;
        return new(selectedId, dye);
    }

    public static CharacterFashionDye ActorSelection(CharacterAppearanceCatalog catalog,
        string characterId, CharacterData? saved)
    {
        var selected = Selection(catalog, characterId, saved);
        return selected with { FashionId = catalog.EquippedId(characterId, selected.FashionId) ?? selected.FashionId };
    }

    public static CharacterFashionDye[] Dyes(CharacterAppearanceCatalog catalog,
        string characterId, CharacterData saved, CharacterFashionDye selected)
    {
        var dyes = new Dictionary<string, int>(NameComparer) { [selected.FashionId] = selected.DyeId };
        if (catalog.HasDefault(characterId))
        {
            var defaultId = catalog.DefaultId(characterId);
            dyes.TryAdd(defaultId, DefaultDye(saved, defaultId));
        }
        foreach (var (id, dye) in saved.FashionDyes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (catalog.ResolveId(characterId, id) is { } resolved)
                dyes.TryAdd(resolved, saved.FashionDyes.TryGetValue(resolved, out var exactDye) ? exactDye : dye);
        }
        return new[] { selected }.Concat(dyes.Where(pair => !NameComparer.Equals(pair.Key, selected.FashionId))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new CharacterFashionDye(pair.Key, pair.Value))).ToArray();
    }

    public static string EquipId(CharacterAppearanceCatalog catalog, string characterId, string id) =>
        catalog.HasDefault(characterId) && catalog.ResolveId(characterId, id) is { } resolved ? resolved
            : throw new InvalidDataException($"Unknown fashion '{id}' for character '{characterId}'.");

    public static int DyeFor(CharacterAppearanceCatalog catalog, string characterId, string id, CharacterData saved) =>
        NameComparer.Equals(catalog.DefaultId(characterId), id) ? DefaultDye(saved, id) : SavedDye(saved, id) ?? -1;

    private static int DefaultDye(CharacterData saved, string defaultId) =>
        SavedDye(saved, defaultId) ?? SavedDye(saved, LegacyDefaultFashionId) ?? -1;

    private static int? SavedDye(CharacterData saved, string id)
    {
        if (saved.FashionDyes.TryGetValue(id, out var dye)) return dye;
        foreach (var (key, value) in saved.FashionDyes)
            if (NameComparer.Equals(key, id)) return value;
        return null;
    }
}
