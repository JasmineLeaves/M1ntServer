using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed partial class GameAssets
{
    private static void ReadCultivationResources(string directory,
        Dictionary<string, (JsonObject Rows, string File)> tables, List<string> diagnostics,
        string? expectedClientSha256 = null)
    {
        var path = Path.Combine(directory, "CharacterCultivationResources.json");
        if (!File.Exists(path)) return;
        var data = GameAssets.ReadCatalog(path) as JsonObject ?? throw Error(path, "invalid cultivation supplement");
        var actualSha = data["ModuleSha256"]?.GetValue<string>();
        bool hashOk = expectedClientSha256 != null
            ? actualSha == expectedClientSha256
            : MintServerProtocolProfiles.IsKnownClientSha256(actualSha);
        if (data["Format"]?.GetValue<string>() != "MintServerCultivationResources-v1"
            || !hashOk
            || string.IsNullOrWhiteSpace(data["Source"]?.GetValue<string>()) || data["Sources"] is not JsonArray { Count: > 0 }
            || data["Tables"] is not JsonObject captured)
            throw Error(path, "cultivation supplement has no matching build or package provenance");
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "DT_PlayerPackData", "DT_PlayerModifyPackData", "DT_CharacterAbilityConfig", "DT_ItemConfig", "DT_Character"
        };
        foreach (var source in data["Sources"]!.AsArray())
        {
            if (string.IsNullOrWhiteSpace(source?["File"]?.GetValue<string>())
                || source?["Package"]?.GetValue<string>() is not { } package || !package.StartsWith("/Game/", StringComparison.Ordinal)
                || source["Sha256"]?.GetValue<string>() is not { Length: 64 } digest || digest.Any(character => !Uri.IsHexDigit(character))
                || source["Rows"]?.GetValue<int>() is not > 0)
                throw Error(path, "invalid cultivation package provenance");
        }
        foreach (var (identity, rows) in captured)
        {
            if (!allowed.Contains(identity.Split('.')[^1]) || rows is not JsonObject supplement)
                throw Error(path, "unexpected cultivation table " + identity);
            if (tables.TryGetValue(identity, out var existing)) Merge(existing.Rows, supplement, identity);
            else tables.Add(identity, ((JsonObject)supplement.DeepClone(), path));
        }
        diagnostics.Add($"Cultivation supplement: {captured.Count} tables; resolved dump values checked before filling gaps.");

        void Merge(JsonObject destination, JsonObject source, string context)
        {
            foreach (var (name, value) in source)
            {
                if (!destination.TryGetPropertyValue(name, out var current) || current is JsonObject unresolved && unresolved.ContainsKey("_unresolved"))
                    destination[name] = value?.DeepClone();
                else if (current is JsonObject currentObject && value is JsonObject sourceObject)
                    Merge(currentObject, sourceObject, context + "." + name);
                else if (current is JsonArray currentArray && value is JsonArray sourceArray && currentArray.Count == sourceArray.Count)
                {
                    for (var i = 0; i < sourceArray.Count; i++)
                    {
                        if (currentArray[i] is JsonObject curItem && sourceArray[i] is JsonObject srcItem)
                            Merge(curItem, srcItem, $"{context}.{name}[{i}]");
                        else if (!JsonNode.DeepEquals(currentArray[i], sourceArray[i]))
                            throw Error(path, $"cultivation supplement disagrees with resolved dump field {context}.{name}[{i}]");
                    }
                }
                else if (!JsonNode.DeepEquals(current, value))
                {
                    if (current is JsonValue cv && value is JsonValue sv
                        && cv.TryGetValue<string>(out var cs) && sv.TryGetValue<string>(out var ss)
                        && string.Equals(cs, ss, StringComparison.OrdinalIgnoreCase))
                        continue;
                    throw Error(path, "cultivation supplement disagrees with resolved dump field " + context + "." + name);
                }
            }
        }
    }
}
