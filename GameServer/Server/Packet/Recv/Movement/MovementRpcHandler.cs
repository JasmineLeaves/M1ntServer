using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Movement;

public static class MovementRpcHandler
{
    private static readonly Logger Logger = new("MintServerMovement");
    private static int _decodeFailureLogs;

    public static void Handle(
        MintServerWorld world,
        MintServerConnection connection,
        NetworkGuid actor,
        BitReader reader)
    {
        if (!world.Profile.UsesReferenceLayouts)
        {
            CurrentPackedMovement movement;
            try
            {
                movement = CurrentPackedMovement.Read(reader);
            }
            catch (InvalidDataException exception)
            {
                if (Interlocked.Increment(ref _decodeFailureLogs) <= 5)
                    Logger.Warn($"Dropped ServerMovePacked: {exception.Message} (remainingBits={reader.Remaining})");
                return;
            }

            world.Player.AcceptMove(connection.Controller, actor, movement);
            return;
        }

        // The reference only observes this incomplete movement decoder; it does not apply movement.
        _ = reader.Bit();
        if (reader.Remaining < 29) return;
        reader.Position += 29;
        try
        {
            var timestamp = reader.F32();
            var acceleration = reader.PackedVector(10);
            var location = reader.PackedVector(100);
            _ = reader.Rotation();
            if (acceleration == default && timestamp > 0)
                Logger.Debug($"Movement observation: timestamp={timestamp}, location={location}");
        }
        catch (InvalidDataException)
        {
            // fadia-rs treats failure of this optional, incomplete move decoder as no move data.
        }
    }
}
