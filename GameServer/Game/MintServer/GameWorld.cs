using MintServer.Configuration;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;

namespace MintServer.GameServer.Game.MintServer;

/// <summary>Shared immutable map/catalog context and world-thread-owned player membership.</summary>
public sealed class GameWorld
{
    private readonly HashSet<Player.PlayerInstance> _players = [];
    public GameAssets Assets { get; }
    public MapDefinition Map { get; }
    public IReadOnlyCollection<Player.PlayerInstance> Players => _players;

    public GameWorld(GameAssets assets, MintServerConfiguration config)
    {
        Assets = assets;
        Map = assets.Worlds.Resolve(config.Map);
    }

    internal void Add(Player.PlayerInstance player) => _players.Add(player);
    internal void Remove(Player.PlayerInstance player) => _players.Remove(player);
}
