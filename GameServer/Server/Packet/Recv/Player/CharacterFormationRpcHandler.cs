using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.GameServer.Game.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class CharacterFormationRpcHandler
{
    private static readonly Logger Logger = new("MintServerFormations");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target, requirePossession: false)) return;

        try
        {
            var previousIndex = world.Player.GetFormationsSnapshot().CurrentIndex;
            var changed = rpc switch
            {
                MintServerRpc.ServerActiveCharacterFormation => Activate(world, reader, out previousIndex),
                MintServerRpc.ServerSetFormationName => Rename(world, reader),
                MintServerRpc.ServerSetFormationPersistent => SetPersistent(world, reader),
                MintServerRpc.ServerCharacterEquipFormation => Equip(world, reader),
                MintServerRpc.ServerCharacterChangeFormation => Change(world, reader),
                MintServerRpc.ServerCharacterUnEquipFormation => Unequip(world, reader),
                MintServerRpc.ServerFormationExchangeCharacter => Exchange(world, reader),
                MintServerRpc.ServerChangeFormationAll => Replace(world, reader),
                _ => false
            };
            CharacterActionWire.End(reader);
            if (changed) PlayerInitializationSender.QueueFormations(world,
                rpc == MintServerRpc.ServerActiveCharacterFormation ? previousIndex : null);
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException
            or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }

    private static bool Activate(MintServerWorld world, BitReader reader, out int previousIndex)
    {
        previousIndex = world.Player.GetFormationsSnapshot().CurrentIndex;
        var formationIndex = I32(reader);
        CharacterActionWire.End(reader);
        return world.Player.ActivateFormation(formationIndex);
    }

    private static bool Rename(MintServerWorld world, BitReader reader)
    {
        var formationIndex = I32(reader);
        var name = String(reader);
        CharacterActionWire.End(reader);
        return world.Player.RenameFormation(formationIndex, name);
    }

    private static bool SetPersistent(MintServerWorld world, BitReader reader)
    {
        var formationIndex = I32(reader);
        var persistent = reader.Bit() && reader.Bit();
        CharacterActionWire.End(reader);
        return world.Player.SetFormationPersistent(formationIndex, persistent);
    }

    private static bool Equip(MintServerWorld world, BitReader reader)
    {
        var (slot, serial) = ItemNetId(reader);
        var formationIndex = I32(reader);
        CharacterActionWire.End(reader);
        return world.Player.EquipCharacter(slot, serial, formationIndex);
    }

    private static bool Change(MintServerWorld world, BitReader reader)
    {
        var (slot, serial) = ItemNetId(reader);
        var formationIndex = I32(reader);
        var memberIndex = I32(reader);
        CharacterActionWire.End(reader);
        return world.Player.ChangeCharacterFormation(slot, serial, formationIndex, memberIndex);
    }

    private static bool Unequip(MintServerWorld world, BitReader reader)
    {
        var formationIndex = I32(reader);
        var memberIndex = I32(reader);
        CharacterActionWire.End(reader);
        return world.Player.UnequipCharacter(formationIndex, memberIndex);
    }

    private static bool Exchange(MintServerWorld world, BitReader reader)
    {
        var formationIndex = I32(reader);
        var dragIndex = I32(reader);
        var exchangeIndex = I32(reader);
        CharacterActionWire.End(reader);
        return world.Player.ExchangeFormationCharacters(formationIndex, dragIndex, exchangeIndex);
    }

    private static bool Replace(MintServerWorld world, BitReader reader)
    {
        var formationIndex = I32(reader);
        var count = reader.Bit() ? checked((int)reader.Read(16)) : 0;
        if (count > 4) throw new InvalidDataException("Formation contains more than four character slots.");
        var items = new (string CharacterId, uint Slot, uint Serial)[count];
        for (var index = 0; index < count; index++)
        {
            var name = reader.Name();
            var slot = reader.U32();
            var serial = reader.U32();
            var characterId = name.Text ?? (name.Index == 0 ? "None" : null);
            if (characterId is not { Length: > 0 })
                throw new InvalidDataException("Formation item has no character ID.");
            items[index] = (characterId, slot, serial);
        }
        CharacterActionWire.End(reader);
        return world.Player.ReplaceFormation(formationIndex, items);
    }

    private static int I32(BitReader reader)
    {
        return reader.Bit() ? unchecked((int)reader.U32()) : 0;
    }

    private static string String(BitReader reader)
    {
        return reader.Bit() ? reader.String() : "";
    }

    private static (uint Slot, uint Serial) ItemNetId(BitReader reader)
    {
        return reader.Bit() ? (reader.U32(), reader.U32()) : (0, 0);
    }
}
