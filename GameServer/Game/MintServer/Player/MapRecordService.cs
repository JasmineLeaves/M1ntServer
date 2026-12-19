using System.Text.Json;
using System.Diagnostics;
using System.Text.Json.Serialization;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed class MapProgress
{
    public int Version { get; set; } = 1;
    public List<string> Teleports { get; set; } = [];
    public List<string> Fog { get; set; } = [];
    public string? LastTeleport { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>Map progress belongs to the UDP world; TCP receives immutable snapshots only.</summary>
public sealed partial class MapRecordService(MintServerWorld world)
{
    private MapProgress _state = new();
    private bool _initialized;
    private bool _dirty;
    private long? _lastPublishAttempt;
    private string Key => "mapRecords:" + world.Map.Id;
    private string Level => world.Map.Path.Split('/')[^1];
    public bool IsInitialized => _initialized;
    public bool HasRecords => world.Assets.MapRecords.Fog.Values.Any(block => block.Level == Level)
        || world.Assets.MapRecords.Teleports.Values.Any(point => point.Level == Level);

    public void Initialize()
    {
        if (_initialized || world.Profile.UsesReferenceLayouts || (!HasRecords && world.Player.Activities == null)) return;
        _state = Read(world.Player.SavedData);
        var before = JsonSerializer.Serialize(_state);
        var teleports = world.Assets.MapRecords.Teleports.Values.Where(point => point.Level == Level && world.Config.UnlockAllMapRecords).Select(point => point.Id);
        var fog = world.Assets.MapRecords.Fog.Values.Where(block => block.Level == Level
            && (block.DefaultUnlock || world.Config.UnlockAllMapRecords)).Select(block => block.Id);
        _state.Teleports = _state.Teleports.Concat(teleports).Distinct(StringComparer.Ordinal).ToList();
        _state.Fog = _state.Fog.Concat(fog).Distinct(StringComparer.Ordinal).ToList();
        Validate(_state);
        if (JsonSerializer.Serialize(_state) != before) world.Player.SaveMapProgress(Key, _state);
        _initialized = true;
        QueueSync();
    }

    public bool Activate(string id)
    {
        Initialize();
        if (!_initialized || !world.Player.PossessionAcknowledged || !world.Combat.IsAlive(world.Player.PawnGuid)
            || !world.Assets.MapRecords.Teleports.TryGetValue(id, out var point) || point.Level != Level) return false;
        var location = world.Actors[world.Player.PawnGuid].Position;
        var activation = point.ActivationPosition ?? point.Position;
        var dx = location.X - activation.X; var dy = location.Y - activation.Y; var dz = location.Z - activation.Z;
        if (dx*dx+dy*dy+dz*dz > 500*500) return false;
        var candidate = Copy(_state);
        if (!candidate.Teleports.Contains(id, StringComparer.Ordinal)) candidate.Teleports.Add(id);
        if (point.Fog != "None" && world.Assets.MapRecords.Fog.TryGetValue(point.Fog, out var block)
            && block.Level == Level && !candidate.Fog.Contains(point.Fog, StringComparer.Ordinal)) candidate.Fog.Add(point.Fog);
        if (JsonSerializer.Serialize(candidate) != JsonSerializer.Serialize(_state)) world.Player.SaveMapProgress(Key, candidate);
        _state = candidate;
        QueueSync();
        return true;
    }

    public bool Travel(NetworkGuid controller, string id)
    {
        Initialize();
        if (!_initialized || !_state.Teleports.Contains(id, StringComparer.Ordinal)
            || !world.Assets.MapRecords.Teleports.TryGetValue(id, out var point) || !point.CanTeleport || point.Level != Level) return false;
        return world.Player.BeginMapTeleport(controller, point);
    }

    public string ResolveIcon(string id) => world.Assets.MapRecords.IconTeleports.GetValueOrDefault(id) ?? id;

    public void QueueSync() { if (_initialized) { _dirty = true; _lastPublishAttempt = null; } }
    public void Tick()
    {
        if (!_dirty || !_initialized || !world.Player.StateGuid.Valid) return;
        if (_lastPublishAttempt is { } last && Stopwatch.GetElapsedTime(last).TotalSeconds < 1) return;
        _lastPublishAttempt = Stopwatch.GetTimestamp();
        var state = world.ActorObject(world.Player.StateGuid).Layout;
        var snapshot = new GameMapSnapshot(state.Get<ulong>("role_id"),
            Array.AsReadOnly(_state.Teleports.Where(id => world.Assets.MapRecords.Teleports.TryGetValue(id, out var p) && p.Level == Level).ToArray()),
            Array.AsReadOnly(_state.Fog.Where(id => world.Assets.MapRecords.Fog.TryGetValue(id, out var p) && p.Level == Level).ToArray()))
            { Mail = world.Mail.Snapshot, IncludesMail = world.Player.Activities != null };
        if (world.PublishMap(snapshot)) _dirty = false;
    }

    internal void WriteArrival(PlayerData candidate, string id)
    {
        var progress = Read(candidate);
        progress.LastTeleport = id;
        candidate.Features[Key] = JsonSerializer.SerializeToElement(progress);
    }
    internal void Arrived(string id) { _state.LastTeleport = id; QueueSync(); }

    private MapProgress Read(PlayerData? data)
    {
        MapProgress state;
        try
        {
            state = data?.Features.TryGetValue(Key, out var value) == true
                ? value.Deserialize<MapProgress>() ?? throw new InvalidDataException("Invalid saved map progress.") : new();
        }
        catch (JsonException exception) { throw new InvalidDataException("Invalid saved map progress.", exception); }
        Validate(state);
        return state;
    }
    private static MapProgress Copy(MapProgress state) => new()
    {
        Version = state.Version, Teleports = state.Teleports.ToList(), Fog = state.Fog.ToList(), LastTeleport = state.LastTeleport,
        AdditionalData = state.AdditionalData?.ToDictionary(row => row.Key, row => row.Value.Clone(), StringComparer.Ordinal)
    };
    private static void Validate(MapProgress state)
    {
        if (state.Version != 1 || state.LastTeleport is { Length: > 128 } || state.Teleports == null || state.Fog == null
            || new[] { state.Teleports, state.Fog }.Any(list => list.Count > 10000
            || list.Distinct(StringComparer.Ordinal).Count() != list.Count
            || list.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl))))
            throw new InvalidDataException("Invalid saved map records.");
    }
}
