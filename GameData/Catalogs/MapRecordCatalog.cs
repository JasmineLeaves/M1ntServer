using System.Collections.Frozen;
using MintServer.NteProtocol.Wire;
using MintServer.GameData.Catalogs;

namespace MintServer.GameData.Catalogs;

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

