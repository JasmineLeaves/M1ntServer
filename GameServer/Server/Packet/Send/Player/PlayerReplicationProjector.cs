using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Domain;
using MintServer.GameServer.Server.MintServer;

namespace MintServer.GameServer.Server.Packet.Send.Player;

/// <summary>Projects semantic domain events onto the owning player's UE replication queues.</summary>
internal sealed class PlayerReplicationProjector : IDisposable
{
    private readonly IDisposable _subscription;

    public PlayerReplicationProjector(MintServerWorld world, MintServerConnection connection)
    {
        _subscription = world.Events.Subscribe<CharactersAcquiredEvent>(
            value => PlayerInitializationSender.QueueNewCharacters(world, connection, value.CharacterKeys));
    }

    public void Dispose() => _subscription.Dispose();
}