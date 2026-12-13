using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record PlayerSpawnState(
    NetworkGuid Controller,
    NetworkGuid State,
    NetworkGuid Pawn,
    NetworkGuid Inventory,
    NetworkGuid Weapon);

public sealed record ActorInventoryItem(string CharacterId, uint Slot, uint Serial);

public sealed record PlayerActorItemsSnapshot(
    NetworkGuid State,
    NetworkGuid Inventory,
    IReadOnlyList<ActorInventoryItem> Items,
    IReadOnlyList<CharacterInventoryItem> Details);
