using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed record MapFogDefinition(string Id, string Level, bool DefaultUnlock);
public sealed record MapTeleportDefinition(string Id, string Level, UnrealVector Position, UnrealRotation Rotation,
    UnrealVector Scale, UnrealVector Camera, string Fog, bool CanTeleport)
{
    public bool FromNativeTable { get; init; }
    public UnrealVector? ActivationPosition { get; init; }
}

public sealed class MapRecordCatalog
{
    public static MapRecordCatalog Empty { get; } = new([], [], []);
    public FrozenDictionary<string, MapTeleportDefinition> Teleports { get; }
    public FrozenDictionary<string, MapFogDefinition> Fog { get; }
    public FrozenDictionary<string, string> IconTeleports { get; }
    public MapRecordCatalog(IEnumerable<MapTeleportDefinition> teleports, IEnumerable<MapFogDefinition> fog,
        IEnumerable<KeyValuePair<string, string>> icons)
    {
        Teleports = teleports.ToFrozenDictionary(point => point.Id, StringComparer.Ordinal);
        Fog = fog.ToFrozenDictionary(block => block.Id, StringComparer.Ordinal);
        IconTeleports = icons.ToFrozenDictionary(StringComparer.Ordinal);
        static bool Invalid(string id) => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl);
        if (Teleports.Values.Any(point => Invalid(point.Id) || Invalid(point.Level))
            || Fog.Values.Any(block => Invalid(block.Id) || Invalid(block.Level))
            || IconTeleports.Any(icon => Invalid(icon.Key) || Invalid(icon.Value)))
            throw new InvalidDataException("Invalid map record identity or level.");
    }
}

public sealed partial class GameAssets
{
    private static MapRecordCatalog ReadMapRecords(IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables,
        WorldCatalog worlds, List<string> diagnostics)
    {
        JsonObject Table(string name)
        {
            var matches = tables.Where(pair => pair.Key.EndsWith("." + name, StringComparison.Ordinal)).ToArray();
            if (matches.Length > 1) throw Error(name, "ambiguous map record table");
            return matches.Length == 1 ? matches[0].Value.Rows : new();
        }
        var fog = Table("DT_MiniMapFogBlock").Select(row => new MapFogDefinition(row.Key,
            row.Value?["BelongsLevel"]?.GetValue<string>() ?? throw Error(row.Key, "missing fog level"),
            row.Value?["DefaultUnlock"]?.GetValue<bool>() ?? false)).ToArray();
        var teleports = new Dictionary<string, MapTeleportDefinition>(StringComparer.Ordinal);
        foreach (var row in Table("DT_TeleportPoint"))
        {
            var value = row.Value;
            var transform = value?["bOverrideTeleportTransform"]?.GetValue<bool>() == true
                ? value["TeleportTransformOverride"] : value?["Transform"];
            var location = Vector(transform?["Translation"], row.Key);
            var scale = Vector(transform?["Scale3D"], row.Key);
            var rotation = transform?["Rotation"];
            var x = Number(rotation, "X"); var y = Number(rotation, "Y");
            var z = Number(rotation, "Z"); var w = Number(rotation, "W");
            if (Math.Abs(x*x+y*y+z*z+w*w-1) > 0.001 || scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
                throw Error(row.Key, "invalid teleport transform");
            const double degrees = 180 / Math.PI;
            var rotator = new UnrealRotation(Math.Asin(Math.Clamp(2*(z*x-w*y), -1, 1))*degrees,
                Math.Atan2(2*(w*z+x*y), 1-2*(y*y+z*z))*degrees,
                Math.Atan2(-2*(w*x+y*z), 1-2*(x*x+y*y))*degrees);
            var camera = value?["CameraRotation"];
            var point = new MapTeleportDefinition(row.Key, value?["BelongsLevel"]?.GetValue<string>()
                ?? throw Error(row.Key, "missing teleport level"), location, rotator, scale,
                new(Number(camera, "Pitch"), Number(camera, "Yaw"), Number(camera, "Roll")),
                value?["UnlockFogID"]?.GetValue<string>() ?? "None", value?["bCanTeleport"]?.GetValue<bool>() == true)
                { FromNativeTable = true, ActivationPosition = Vector(value?["Transform"]?["Translation"], row.Key) };
            teleports.Add(row.Key, point);
        }
        // Explicit server map points are valid destinations; UI IconTransform never supplies gameplay coordinates.
        foreach (var map in worlds.Maps)
        {
            var level = map.Path.Split('/')[^1];
            foreach (var (id, position) in map.Teleports.Concat(map.Scenes.Values.SelectMany(scene => scene.Teleports)))
            {
                if (id.Length > 128 || id.Any(char.IsControl))
                {
                    // Console-only IDs remain usable by coordinate; native record IDs are bounded text.
                    diagnostics.Add($"Map {map.Id} contains a console-only point omitted from native map records.");
                    continue;
                }
                if (teleports.TryGetValue(id, out var native) && (native.Position != position || native.Level != level))
                    throw Error(id, "configured point conflicts with native teleport");
                teleports.TryAdd(id, new(id, level, position, default, new(1,1,1), default, "None", true));
            }
        }
        var icons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in Table("DT_MiniMapFixedIcons"))
            foreach (var extension in row.Value?["ExtendDatas"] as JsonArray ?? [])
                if (extension?["_type"]?.GetValue<string>() == "/Script/HTGame.MiniMapIconExtendData_Transfer"
                    && extension["value"]?["TeleportID"]?.GetValue<string>() is { } id) icons.Add(row.Key, id);
        diagnostics.Add($"Map records: {teleports.Count} verified destinations, {fog.Length} fog blocks; unresolved icon locations are not destinations.");
        return new(teleports.Values, fog, icons);
    }

    private static double Number(JsonNode? node, string field)
    {
        var value = node?[field]?.GetValue<double>() ?? throw Error(field, "missing map transform value");
        if (!double.IsFinite(value)) throw Error(field, "nonfinite map transform value");
        return value;
    }
    private static UnrealVector Vector(JsonNode? node, string source)
    {
        var vector = new UnrealVector(Number(node, "X"), Number(node, "Y"), Number(node, "Z"));
        if (!WorldCatalog.IsValidPosition(vector)) throw Error(source, "map vector outside supported bounds");
        return vector;
    }
}
