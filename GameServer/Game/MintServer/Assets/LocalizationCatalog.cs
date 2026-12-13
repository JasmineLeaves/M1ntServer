using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed class LocalizationCatalog
{
    private const string CatalogFile = "LocalizationCatalog.json";
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _locres;
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _stringTables;

    public static LocalizationCatalog Empty { get; } = new(
        FrozenDictionary<string, FrozenDictionary<string, string>>.Empty,
        FrozenDictionary<string, FrozenDictionary<string, string>>.Empty);

    public string Locale { get; }
    public int NamespaceCount => _locres.Count;
    public int StringTableCount => _stringTables.Count;
    public bool Available => _locres.Count > 0 || _stringTables.Count > 0;

    private LocalizationCatalog(
        FrozenDictionary<string, FrozenDictionary<string, string>> locres,
        FrozenDictionary<string, FrozenDictionary<string, string>> stringTables,
        string locale = "zh-CN")
    {
        _locres = locres;
        _stringTables = stringTables;
        Locale = locale;
    }

    public string? Resolve(string? ns, string? key, string? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(key) && _locres.TryGetValue(ns ?? "", out var entries) && entries.TryGetValue(key, out var text))
            return text;
        return fallback;
    }

    public string? ResolveStringTable(string? tableId, string? key, string? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(tableId) || string.IsNullOrWhiteSpace(key))
            return fallback;
        if (_stringTables.TryGetValue(tableId, out var entries) && entries.TryGetValue(key, out var text))
            return text;
        var norm = CurveTableCatalog.NormalizePackagePath(tableId);
        if (_stringTables.TryGetValue(norm, out entries) && entries.TryGetValue(key, out text))
            return text;
        return fallback;
    }

    public string? ResolveFText(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var plain)) return plain;
        if (node is not JsonObject obj) return null;
        if (obj["LocalizedString"]?.GetValue<string>() is { Length: > 0 } localized) return localized;
        if (obj["SourceString"]?.GetValue<string>() is { Length: > 0 } source) return source;
        if (obj["CultureInvariantString"]?.GetValue<string>() is { Length: > 0 } invariant) return invariant;
        var tableId = obj["TableId"]?.GetValue<string>();
        var key = obj["Key"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(tableId) && !string.IsNullOrWhiteSpace(key))
            return ResolveStringTable(tableId, key);
        var ns = obj["Namespace"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(key))
            return Resolve(ns, key);
        return null;
    }

    private sealed record StringTable(string? TableNamespace, Dictionary<string, string?>? Entries);
    private sealed record Resource(string? Format, string? BuildSha256, string? Locale,
        Dictionary<string, Dictionary<string, string?>?>? LocresNamespaces, Dictionary<string, StringTable?>? StringTables);

    public static LocalizationCatalog Load(string directory)
    {
        var path = Path.Combine(directory, CatalogFile);
        if (!File.Exists(path)) return Empty;
        using var stream = File.OpenRead(path);
        var root = JsonSerializer.Deserialize<Resource>(stream, new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (root?.Format != "MintServerLocalization-v1"
            || (root.BuildSha256 is { } sha && !MintServerProtocolProfiles.IsKnownClientSha256(sha)))
            throw new InvalidDataException($"Invalid or unrecognized Localization catalog header: {path}");

        var locres = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (name, entries) in root.LocresNamespaces ?? [])
        {
            if (entries != null) locres[name] = Freeze(entries);
        }
        var tables = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, table) in root.StringTables ?? [])
        {
            if (table?.Entries is not { } entries) continue;
            // These are separate lookups. Share storage only for identical key/value sets.
            var shared = table.TableNamespace == null ? null : locres.GetValueOrDefault(table.TableNamespace);
            var frozen = shared != null && entries.Count == shared.Count
                && entries.All(pair => shared.TryGetValue(pair.Key, out var text) && text == pair.Value)
                ? shared : Freeze(entries);
            tables[id] = frozen;
            tables.TryAdd(CurveTableCatalog.NormalizePackagePath(id), frozen);
            if (table.TableNamespace is { Length: > 0 } ns) tables.TryAdd(ns, frozen);
        }
        return new(locres.ToFrozenDictionary(StringComparer.Ordinal), tables.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            root.Locale ?? "zh-CN");
    }

    private static FrozenDictionary<string, string> Freeze(Dictionary<string, string?> entries) =>
        entries.Where(pair => pair.Value != null).ToFrozenDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal);
}
