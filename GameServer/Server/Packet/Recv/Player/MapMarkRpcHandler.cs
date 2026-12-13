using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class MapMarkRpcHandler
{
    internal const string CustomMarksFeatureKey = "map.custom_marks.v1";
    private const int MaximumCustomMarks = 100;
    private static readonly Logger Logger = new("MintServerMapMarks");
    private static long _markSeq;

    public sealed class CustomMarkRecord
    {
        public string UniqueId { get; set; } = "";
        public string LevelName { get; set; } = "";
        public string GameplayAreaId { get; set; } = "";
        public string FloorAreaId { get; set; } = "";
        public int Floor { get; set; }
        public double[] Location { get; set; } = [0, 0, 0];
        public int IconIndex { get; set; }
        public string Description { get; set; } = "";
    }

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            switch (rpc)
            {
                case MintServerRpc.ServerAddMiniMapCustomMarkIcon:
                    HandleAdd(world, reader);
                    break;
                case MintServerRpc.ServerModifyMiniMapCustomMarkIcon:
                    HandleModify(world, reader);
                    break;
                case MintServerRpc.ServerDeleteMiniMapCustomMarkIcon:
                    HandleDelete(world, reader);
                    break;
                case MintServerRpc.ServerDeleteAllMiniMapCustomMarkIcons:
                    HandleDeleteAll(world, reader);
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected {rpc}: {ex.Message}");
        }
    }

    private static void HandleAdd(MintServerWorld world, BitReader reader)
    {
        // Reflected 1.5.14 params: (Str InLevelName, Name IconInGameplayAreaID, Name IconInFloorArea,
        //   Int IconInFloor, Vector InLocation, Int IconIndex, Str InCustomDesc)
        var levelName = reader.Bit() ? reader.String() : "";
        var gameplayArea = reader.Bit() ? reader.Name().Text ?? "" : "";
        var floorArea = reader.Bit() ? reader.Name().Text ?? "" : "";
        var floor = reader.Bit() ? unchecked((int)reader.U32()) : 0;
        var location = reader.Bit() ? reader.Vector() : default;
        var iconIndex = reader.Bit() ? unchecked((int)reader.U32()) : 0;
        var desc = reader.Bit() ? reader.String() : "";
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerAddMiniMapCustomMarkIcon.");
        if (!WorldCatalog.IsValidPosition(location)) throw new InvalidDataException("Invalid custom mark coordinates.");
        ValidateText(levelName, 128, "level name");
        ValidateText(gameplayArea, 128, "gameplay area");
        ValidateText(floorArea, 128, "floor area");
        ValidateText(desc, 128, "mark description");
        if (iconIndex is < 0 or > 1000) throw new InvalidDataException("Invalid custom mark icon index.");

        var marks = LoadMarks(world);
        if (marks.Count >= MaximumCustomMarks)
            throw new InvalidOperationException($"Custom map mark limit ({MaximumCustomMarks}) reached.");

        var id = $"mark-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Interlocked.Increment(ref _markSeq)}";
        marks.Add(new CustomMarkRecord
        {
            UniqueId = id,
            LevelName = string.IsNullOrEmpty(levelName) ? world.Map.Id : levelName,
            GameplayAreaId = gameplayArea,
            FloorAreaId = floorArea,
            Floor = floor,
            Location = [location.X, location.Y, location.Z],
            IconIndex = iconIndex,
            Description = desc
        });
        SaveMarks(world, marks);
        Logger.Debug($"Added custom map mark {id} at {location} (icon={iconIndex}).");
    }

    private static void HandleModify(MintServerWorld world, BitReader reader)
    {
        // Reflected 1.5.14 params: (Str InUniqueID, Int IconIndex, Str InCustomDesc)
        var uniqueId = reader.Bit() ? reader.String() : "";
        var iconIndex = reader.Bit() ? unchecked((int)reader.U32()) : 0;
        var desc = reader.Bit() ? reader.String() : "";
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerModifyMiniMapCustomMarkIcon.");
        if (string.IsNullOrWhiteSpace(uniqueId) || uniqueId.Length > 128 || uniqueId.Any(char.IsControl))
            throw new InvalidDataException("Invalid custom mark ID.");
        ValidateText(desc, 128, "mark description");
        if (iconIndex is < 0 or > 1000) throw new InvalidDataException("Invalid custom mark icon index.");

        var marks = LoadMarks(world);
        var mark = marks.FirstOrDefault(m => string.Equals(m.UniqueId, uniqueId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Custom map mark '{uniqueId}' not found.");
        mark.IconIndex = iconIndex;
        mark.Description = desc;
        SaveMarks(world, marks);
        Logger.Debug($"Modified custom map mark {uniqueId} (icon={iconIndex}).");
    }

    private static void HandleDelete(MintServerWorld world, BitReader reader)
    {
        // Reflected 1.5.14 params: (Str InUniqueID)
        var uniqueId = reader.Bit() ? reader.String() : "";
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerDeleteMiniMapCustomMarkIcon.");
        if (string.IsNullOrWhiteSpace(uniqueId) || uniqueId.Length > 128 || uniqueId.Any(char.IsControl))
            throw new InvalidDataException("Invalid custom mark ID.");

        var marks = LoadMarks(world);
        var removed = marks.FirstOrDefault(m => string.Equals(m.UniqueId, uniqueId, StringComparison.Ordinal));
        if (removed == null) return;
        marks.Remove(removed);
        SaveMarks(world, marks);

        if (world.Profile.TryRpc(MintServerRpc.ClientDeleteMiniMapCustomMarkIcon, out var clientIdx))
        {
            world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx, w =>
            {
                w.Bit(true);
                w.String(uniqueId);
                w.Bit(false); // InMapIconID default
                w.Bit(false); // InIconTransform default
            }));
        }
        Logger.Debug($"Deleted custom map mark {uniqueId}.");
    }

    private static void HandleDeleteAll(MintServerWorld world, BitReader reader)
    {
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerDeleteAllMiniMapCustomMarkIcons.");
        SaveMarks(world, []);
        Logger.Debug("Deleted all custom map marks.");
    }

    private static List<CustomMarkRecord> LoadMarks(MintServerWorld world)
    {
        if (world.Player.Persistence?.Snapshot.Features.TryGetValue(CustomMarksFeatureKey, out var el) == true)
            return el.Deserialize<List<CustomMarkRecord>>() ?? [];
        return [];
    }

    private static void SaveMarks(MintServerWorld world, List<CustomMarkRecord> marks) =>
        world.Player.Persistence?.SetFeature(CustomMarksFeatureKey, JsonSerializer.SerializeToElement(marks));

    private static void ValidateText(string value, int maxLen, string label)
    {
        if (value.Length > maxLen || value.Any(char.IsControl))
            throw new InvalidDataException($"Invalid custom mark {label}.");
    }
}
