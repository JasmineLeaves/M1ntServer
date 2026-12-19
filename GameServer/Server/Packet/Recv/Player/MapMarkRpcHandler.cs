using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class MapMarkRpcHandler
{
    private static readonly Logger Logger = new("MintServerMapMarks");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target)) return;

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
                    CharacterActionWire.End(reader);
                    foreach (var id in world.Maps.ClearCustomMarks()) MapMarkSender.Deleted(world, id);
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or JsonException or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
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
        world.Maps.AddCustomMark(new CustomMarkRecord
        {
            LevelName = levelName, GameplayAreaId = gameplayArea, FloorAreaId = floorArea, Floor = floor,
            Location = [location.X, location.Y, location.Z], IconIndex = iconIndex, Description = desc
        });
    }

    private static void HandleModify(MintServerWorld world, BitReader reader)
    {
        // Reflected 1.5.14 params: (Str InUniqueID, Int IconIndex, Str InCustomDesc)
        var uniqueId = reader.Bit() ? reader.String() : "";
        var iconIndex = reader.Bit() ? unchecked((int)reader.U32()) : 0;
        var desc = reader.Bit() ? reader.String() : "";
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerModifyMiniMapCustomMarkIcon.");
        world.Maps.ModifyCustomMark(uniqueId, iconIndex, desc);
    }

    private static void HandleDelete(MintServerWorld world, BitReader reader)
    {
        // Reflected 1.5.14 params: (Str InUniqueID)
        var uniqueId = reader.Bit() ? reader.String() : "";
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerDeleteMiniMapCustomMarkIcon.");
        world.Maps.DeleteCustomMark(uniqueId);
        MapMarkSender.Deleted(world, uniqueId);
    }
}
