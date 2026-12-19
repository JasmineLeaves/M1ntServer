using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Game.MintServer.Domain;

namespace MintServer.GameServer.Game.MintServer.Player;

/// <summary>Per-session player aggregate and lifecycle owner. The network facade remains available during migration.</summary>
public sealed class PlayerInstance
{
    private readonly IPlayerModule[] _modules;
    private bool _inWorld;

    public MintServerPlayerService Roster { get; }
    internal PlayerFormationService Formations { get; }
    internal PlayerMovementService Movement { get; }
    internal PlayerTeleportService Teleport { get; }
    public DomainEventBus Events { get; } = new();
    public long? AccountId => Roster.Persistence?.Current.AccountId;

    internal PlayerInstance(MintServerPlayerService roster)
    {
        Roster = roster;
        Formations = roster.FormationsModule;
        Movement = roster.MovementService;
        Teleport = roster.TeleportService;
        _modules = [Roster, Formations, Movement, Teleport];
    }

    internal void OnLoaded(PlayerData data)
    {
        foreach (var module in _modules) module.OnLoaded(data);
    }

    internal void OnEnterWorld(MintServerWorld world)
    {
        if (_inWorld) return;
        _inWorld = true;
        world.GameWorld.Add(this);
        foreach (var module in _modules) module.OnEnterWorld(world);
    }

    internal void Tick(TimeSpan delta, long nowTimestamp)
    {
        if (!_inWorld) return;
        foreach (var module in _modules) module.OnTick(delta, nowTimestamp);
    }

    internal void OnLeaveWorld(MintServerWorld world)
    {
        if (!_inWorld) return;
        foreach (var module in _modules) module.OnLeaveWorld();
        world.GameWorld.Remove(this);
        _inWorld = false;
    }
}
