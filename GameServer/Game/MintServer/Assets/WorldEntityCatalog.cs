using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed record WorldMapAssetEntry(string Package, string PakPath, string Name);
public sealed record WorldEntityEntry(string Map, string Cell, string Name, string Type, string Class,
    UnrealVector? Location, UnrealVector? Rotation, UnrealVector? Scale3D, UnrealVector? BoxExtent,
    JsonObject? Properties);

public sealed class WorldEntityCatalog
{
    private const string CatalogFile = "WorldEntities.json";
    public static WorldEntityCatalog Empty { get; } = new([], []);

    public IReadOnlyList<WorldMapAssetEntry> MapPackages { get; }
    public IReadOnlyList<WorldEntityEntry> Entities { get; }
    public FrozenDictionary<string, IReadOnlyList<WorldEntityEntry>> ByMap { get; }
    public bool Available => MapPackages.Count > 0 || Entities.Count > 0;

    private WorldEntityCatalog(IReadOnlyList<WorldMapAssetEntry> maps, IReadOnlyList<WorldEntityEntry> entities)
    {
        MapPackages = maps;
        Entities = entities;
        ByMap = entities
            .GroupBy(e => e.Map, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<WorldEntityEntry>)g.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    public static WorldEntityCatalog Load(string directory)
    {
        var path = Path.Combine(directory, CatalogFile);
        if (!File.Exists(path)) return Empty;
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException($"Invalid WorldEntities catalog: {path}");
        if (root["Format"]?.GetValue<string>() != "MintServerWorldEntities-v1"
            || (root["BuildSha256"]?.GetValue<string>() is { } sha && !MintServerProtocolProfiles.IsKnownClientSha256(sha)))
            throw new InvalidDataException($"Invalid or unrecognized WorldEntities header: {path}");

        var maps = new List<WorldMapAssetEntry>();
        foreach (var node in root["Maps"] as JsonArray ?? [])
        {
            if (node is not JsonObject m) continue;
            maps.Add(new(m["Package"]?.GetValue<string>() ?? "",
                         m["PakPath"]?.GetValue<string>() ?? "",
                         m["Name"]?.GetValue<string>() ?? ""));
        }

        var entities = new List<WorldEntityEntry>();
        foreach (var node in root["Entities"] as JsonArray ?? [])
        {
            if (node is not JsonObject e) continue;
            entities.Add(new(
                e["Map"]?.GetValue<string>() ?? "",
                e["Cell"]?.GetValue<string>() ?? "",
                e["Name"]?.GetValue<string>() ?? "",
                e["Type"]?.GetValue<string>() ?? "",
                e["Class"]?.GetValue<string>() ?? "",
                ReadVec(e["Location"]),
                ReadRot(e["Rotation"]),
                ReadVec(e["Scale3D"]),
                ReadVec(e["BoxExtent"]),
                e["Properties"]?.DeepClone() as JsonObject));
        }
        return new(maps.AsReadOnly(), entities.AsReadOnly());
    }

    private static UnrealVector? ReadVec(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        return new(obj["X"]?.GetValue<double>() ?? 0, obj["Y"]?.GetValue<double>() ?? 0, obj["Z"]?.GetValue<double>() ?? 0);
    }

    private static UnrealVector? ReadRot(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        return new(obj["Pitch"]?.GetValue<double>() ?? 0, obj["Yaw"]?.GetValue<double>() ?? 0, obj["Roll"]?.GetValue<double>() ?? 0);
    }
}
