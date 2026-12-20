using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

/// <summary>
/// Game-layer output port for projecting semantic player events into RPC payloads.
/// Implementations belong to Server/Packet/Send; gameplay code must not encode wire bytes.
/// </summary>
public interface IPlayerPacketProjection
{
    (uint Index, BitBuffer Data) CharacterChanged(MintServerProtocolProfile profile, string incoming, string outgoing);
    (uint Index, BitBuffer Data) CharacterActionState(MintServerProtocolProfile profile,
        CharacterStateRequest request, bool enter, bool accepted);
    (uint Index, BitBuffer Data) CancelLevelTransfer(MintServerProtocolProfile profile);
    (uint Index, BitBuffer Data) CharacterActionActivation(MintServerProtocolProfile profile,
        uint handle, CurrentPredictionKey key, bool accepted, BitBuffer? eventData = null);
    (uint Index, BitBuffer Data) CharacterActionEndOrCancel(MintServerProtocolProfile profile,
        uint handle, CurrentPredictionKey key, bool cancelled);
    (uint Index, BitBuffer Data) CharacterActionStateBreak(MintServerProtocolProfile profile,
        CharacterState state, CurrentPredictionKey key);
    (uint Index, BitBuffer Data)? IgnoreCooldownsAndCosts(MintServerProtocolProfile profile,
        bool ignoreCooldowns, bool ignoreCosts);
    (uint Index, BitBuffer Data)? GaitChanged(MintServerProtocolProfile profile, uint gait, uint desiredGait);
    (uint Index, BitBuffer Data) BuildPlayerRpc(uint index, Action<BitWriter>? argument = null);
    (uint Index, BitBuffer Data) PlayerObject(MintServerRpc rpc, NetworkGuid guid, MintServerProtocolProfile profile);
    (uint Index, BitBuffer Data) PlayerObject(uint index, NetworkGuid guid);
    (uint Index, BitBuffer Data) SetLocation(MintServerProtocolProfile profile, UnrealVector location, UnrealRotation? rotation = null);
    (uint Index, BitBuffer Data) EnterLevelTransfer(MintServerProtocolProfile profile, string level,
        UnrealVector position, UnrealRotation rotation, UnrealVector scale, UnrealVector camera);
    (uint Index, BitBuffer Data) InventoryStackItem(NetworkGuid inventory, InventoryItemData item,
        bool setAmount, MintServerProtocolProfile profile);
}
