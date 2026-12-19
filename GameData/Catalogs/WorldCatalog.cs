using System.Collections.Frozen;
using System.Text.Json;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameData.Catalogs;

public sealed record MapDefinition(string Id, string Path, UnrealVector Spawn,
    IReadOnlyList<string> ActiveDataLayers, IReadOnlyList<string> LoadedDataLayers,
    FrozenDictionary<string, UnrealVector> Teleports)
{
    public FrozenDictionary<string, SceneDefinition> Scenes { get; init; } = FrozenDictionary<string, SceneDefinition>.Empty;
    public MovementDefinition Movement { get; init; } = MovementDefinition.Empty;
    public IReadOnlyList<MovementBaseDefinition> MovementBases { get; init; } = [];
}

public sealed record SceneDefinition(string Id, UnrealVector Spawn, IReadOnlyList<string> ActiveDataLayers,
    IReadOnlyList<string> LoadedDataLayers, FrozenDictionary<string, UnrealVector> Teleports, MovementDefinition Movement);

public sealed class WorldCatalog
{
    public IReadOnlyList<MapDefinition> Maps { get; }

    private WorldCatalog(MapDefinition[] maps) => Maps = Array.AsReadOnly(maps);

    public MapDefinition Resolve(string id) => Maps.FirstOrDefault(map => map.Id == id || map.Path == id)
        ?? throw new InvalidDataException($"Unknown map '{id}'. Add its verified path, spawn and data layers to Maps/Worlds.json.");

    public static bool IsValidPosition(UnrealVector value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z)
        && Math.Abs(value.X) <= 100_000_000 && Math.Abs(value.Y) <= 100_000_000 && Math.Abs(value.Z) <= 100_000_000;

    public static WorldCatalog Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var maps = new List<MapDefinition>();
        foreach (var row in document.RootElement.GetProperty("Maps").EnumerateArray())
        {
            var id = row.GetProperty("Id").GetString() ?? "";
            var mapPath = row.GetProperty("Path").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(id) || id.Contains('/') || !ids.Add(id)
                || !mapPath.StartsWith("/Game/", StringComparison.Ordinal) || mapPath.EndsWith('/')
                || mapPath.Contains("..", StringComparison.Ordinal) || mapPath.Contains('?') || !paths.Add(mapPath))
                throw new InvalidDataException($"Invalid or duplicate map in {path}.");
            var teleports = Teleports(row.GetProperty("Teleports"));
            var pointIds = teleports.Keys.ToHashSet(StringComparer.Ordinal);
            var scenes = new Dictionary<string, SceneDefinition>(StringComparer.Ordinal);
            if (row.TryGetProperty("Scenes", out var sceneRows))
            {
                foreach (var scene in sceneRows.EnumerateArray())
                {
                    var sceneId = scene.GetProperty("Id").GetString() ?? "";
                    var points = Teleports(scene.GetProperty("Teleports"));
                    var movement = MovementDefinition.Read(scene);
                    var spawn = Position(scene.GetProperty("Spawn"));
                    if (string.IsNullOrWhiteSpace(sceneId) || sceneId.Length > 128 || sceneId == "world" || sceneId.Any(char.IsControl)
                        || !MovementDefinition.CanOccupy(movement, spawn) || points.Values.Any(p => !MovementDefinition.CanOccupy(movement, p))
                        || points.Keys.Any(name => !pointIds.Add(name))
                        || !scenes.TryAdd(sceneId, new(sceneId, spawn, Names(scene.GetProperty("ActiveDataLayers")),
                            Names(scene.GetProperty("LoadedDataLayers")), points, movement)))
                        throw new InvalidDataException($"Invalid scene, blocked spawn or duplicate teleport ID in {path}.");
                }
            }
            var bases = new List<MovementBaseDefinition>();
            var basePaths = new HashSet<string>(StringComparer.Ordinal);
            if (row.TryGetProperty("MovementBases", out var baseRows))
            {
                foreach (var basis in baseRows.EnumerateArray())
                {
                    var component = basis.GetProperty("Path").GetString() ?? "";
                    if (!component.StartsWith(mapPath + ".", StringComparison.Ordinal) || component.Contains("..", StringComparison.Ordinal)
                        || component.Any(char.IsWhiteSpace) || component.Contains('?') || !basePaths.Add(component))
                        throw new InvalidDataException($"Invalid or duplicate movement base component in {path}.");
                    var rotation = basis.TryGetProperty("Rotation", out var r) ? Position(r) : default;
                    bases.Add(new(component, Position(basis.GetProperty("Position")), new(rotation.X, rotation.Y, rotation.Z),
                        basis.GetProperty("Relative").GetBoolean()));
                }
            }
            var mapMovement = MovementDefinition.Read(row);
            var mapSpawn = Position(row.GetProperty("Spawn"));
            if (!MovementDefinition.CanOccupy(mapMovement, mapSpawn) || teleports.Values.Any(p => !MovementDefinition.CanOccupy(mapMovement, p)))
                throw new InvalidDataException($"Map spawn or teleport intersects configured collision in {path}.");
            maps.Add(new(id, mapPath, mapSpawn,
                Names(row.GetProperty("ActiveDataLayers")), Names(row.GetProperty("LoadedDataLayers")),
                teleports) { Scenes = scenes.ToFrozenDictionary(StringComparer.Ordinal), Movement = mapMovement, MovementBases = bases.AsReadOnly() });
        }
        if (maps.Count == 0) throw new InvalidDataException($"No maps in {path}.");
        return new(maps.ToArray());
    }

    private static FrozenDictionary<string, UnrealVector> Teleports(JsonElement element)
    {
        var points = new Dictionary<string, UnrealVector>(StringComparer.Ordinal);
        foreach (var point in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(point.Name) || point.Name == "spawn" || !points.TryAdd(point.Name, Position(point.Value)))
                throw new InvalidDataException("Invalid or duplicate teleport ID.");
        }
        return points.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal static UnrealVector Position(JsonElement element)
    {
        var values = element.EnumerateArray().Select(value => value.GetDouble()).ToArray();
        if (values.Length != 3) throw new InvalidDataException("Map coordinates require three numbers.");
        var result = new UnrealVector(values[0], values[1], values[2]);
        if (!IsValidPosition(result)) throw new InvalidDataException("Invalid map coordinates.");
        return result;
    }

    private static IReadOnlyList<string> Names(JsonElement element)
    {
        var names = element.EnumerateArray().Select(value => value.GetString() ?? "").ToArray();
        if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new InvalidDataException("Invalid or duplicate data layer names.");
        return Array.AsReadOnly(names);
    }
}
