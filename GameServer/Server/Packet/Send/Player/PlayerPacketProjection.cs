using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

/// <summary>Concrete RPC projection adapter used by the UDP/session composition root.</summary>
public sealed class PlayerPacketProjection : IPlayerPacketProjection
{
    public (uint Index, BitBuffer Data) CharacterChanged(MintServerProtocolProfile profile, string incoming, string outgoing) =>
        CharacterActionPackets.CharacterChanged(profile, incoming, outgoing);

    public (uint Index, BitBuffer Data) CharacterActionState(MintServerProtocolProfile profile,
        CharacterStateRequest request, bool enter, bool accepted) => CharacterActionPackets.State(profile, request, enter, accepted);

    public (uint Index, BitBuffer Data) CancelLevelTransfer(MintServerProtocolProfile profile)
    {
        var body = new BitWriter();
        body.Write(7, (byte)CharacterState.LevelTransfer);
        body.U32(0);
        body.Write(7, 0);
        body.F32(0);
        body.Write(2, (byte)StateExecutionPolicy.Client);
        default(CurrentPredictionKey).Write(body);
        var request = new CharacterStateRequest(CharacterState.LevelTransfer, CharacterState.Invalid, 0,
            StateExecutionPolicy.Client, default, body.Buffer);
        return CharacterActionPackets.State(profile, request, enter: false, accepted: true);
    }

    public (uint Index, BitBuffer Data) CharacterActionActivation(MintServerProtocolProfile profile,
        uint handle, CurrentPredictionKey key, bool accepted, BitBuffer? eventData = null) =>
        CharacterActionPackets.Activation(profile, handle, key, accepted, eventData);

    public (uint Index, BitBuffer Data) CharacterActionEndOrCancel(MintServerProtocolProfile profile,
        uint handle, CurrentPredictionKey key, bool cancelled) =>
        CharacterActionPackets.EndOrCancel(profile, handle,
            new AbilityActivationInfo(0, false, key), cancelled);

    public (uint Index, BitBuffer Data) CharacterActionStateBreak(MintServerProtocolProfile profile,
        CharacterState state, CurrentPredictionKey key) =>
        CharacterActionPackets.StateBreak(profile, state, key);

    public (uint Index, BitBuffer Data)? IgnoreCooldownsAndCosts(MintServerProtocolProfile profile,
        bool ignoreCooldowns, bool ignoreCosts) =>
        CharacterActionPackets.IgnoreCooldownsAndCosts(profile, ignoreCooldowns, ignoreCosts);

    public (uint Index, BitBuffer Data)? GaitChanged(MintServerProtocolProfile profile, uint gait, uint desiredGait) =>
        CharacterActionPackets.GaitChanged(profile, gait, desiredGait);

    public (uint Index, BitBuffer Data) BuildPlayerRpc(uint index, Action<BitWriter>? argument = null) => PlayerRpcPackets.Build(index, argument);

    public (uint Index, BitBuffer Data) PlayerObject(MintServerRpc rpc, NetworkGuid guid, MintServerProtocolProfile profile) =>
        PlayerRpcPackets.Object(rpc, guid, profile);

    public (uint Index, BitBuffer Data) PlayerObject(uint index, NetworkGuid guid) => PlayerRpcPackets.Object(index, guid);

    public (uint Index, BitBuffer Data) SetLocation(MintServerProtocolProfile profile, UnrealVector location,
        UnrealRotation? rotation = null) =>
        TeleportPackets.SetLocation(profile, location, rotation);

    public (uint Index, BitBuffer Data) EnterLevelTransfer(MintServerProtocolProfile profile, string level,
        UnrealVector position, UnrealRotation rotation, UnrealVector scale, UnrealVector camera) =>
        TeleportPackets.EnterLevelTransfer(profile, level, position, rotation, scale, camera);

    public (uint Index, BitBuffer Data) InventoryStackItem(NetworkGuid inventory, InventoryItemData item,
        bool setAmount, MintServerProtocolProfile profile) => InventoryRpcPackets.StackItem(inventory, item, setAmount, profile);
}
