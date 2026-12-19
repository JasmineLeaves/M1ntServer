using MintServer.Database;
namespace MintServer.GameServer.Game.MintServer.Player;

/// <summary>Lifecycle hook for modules owned by a per-player aggregate.</summary>
public interface IPlayerModule
{
    void OnLoaded(PlayerData data) { }
    void OnEnterWorld(MintServerWorld world) { }
    void OnTick(TimeSpan delta, long nowTimestamp) { }
    void OnLeaveWorld() { }
}
