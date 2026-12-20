using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class CharacterActionPackets
{
    public static (uint Index, BitBuffer Data) CharacterChanged(MintServerProtocolProfile profile, string incoming, string outgoing)
    {
        var writer = new BitWriter();
        writer.Bit(true); writer.Name(UnrealName.Custom(incoming));
        writer.Bit(true); writer.Name(UnrealName.Custom(outgoing));
        return (profile.Rpc(MintServerRpc.ClientChangeCharacter), writer.Buffer);
    }

    public static (uint Index, BitBuffer Data)? IgnoreCooldownsAndCosts(MintServerProtocolProfile profile,
        bool ignoreCooldowns, bool ignoreCosts)
    {
        if (profile.UsesReferenceLayouts
            || !profile.TryFieldNetIndex("/Script/HTGame.HTAbilitySystemComponent", "ClientIgnoreCooldownsAndCosts", out var binding)
            || !profile.TryLayoutBound("AbilitySystemComponent", out var maxIndex)
            || binding.FieldNetIndex >= maxIndex)
        {
            return null;
        }
        var writer = new BitWriter();
        // Both parameters are BoolProperty (offset 0 bCoolDown, offset 1 bCost); UE RPC bools carry no presence bit.
        writer.Bit(ignoreCooldowns);
        writer.Bit(ignoreCosts);
        return (binding.FieldNetIndex, writer.Buffer);
    }

    public static (uint Index, BitBuffer Data)? GaitChanged(MintServerProtocolProfile profile, uint gait, uint desiredGait)
    {
        if (profile.UsesReferenceLayouts
            || !profile.TryRpc(MintServerRpc.NetMulticastSetGaitRPC, out var rpcIndex)
            || !profile.TryLayoutBound("PlayerState", out var maxIndex)
            || rpcIndex >= maxIndex)
        {
            return null;
        }
        var writer = new BitWriter();
        writer.Bit(true);
        writer.Write(MintServerProtocolProfiles.GaitBits, gait);
        writer.Bit(true);
        writer.Write(MintServerProtocolProfiles.GaitBits, desiredGait);
        return (rpcIndex, writer.Buffer);
    }
    public static (uint Index, BitBuffer Data) Activation(MintServerProtocolProfile profile,
        uint handle, CurrentPredictionKey key, bool accepted, BitBuffer? eventData = null)
    {
        var writer = new BitWriter();
        writer.Bit(true);
        writer.U32(handle);
        writer.Bit(true);
        if (accepted)
        {
            key.Write(writer);
            if (eventData is { } payload
                && profile.TryRpc(MintServerRpc.ClientActivateAbilitySucceedWithEventData, out var withEventIndex))
            {
                if (payload.Length > 0) writer.Bits(payload);
                else writer.Bit(false);
                return (withEventIndex, writer.Buffer);
            }
        }
        else
        {
            writer.Write(16, unchecked((ushort)key.Current));
        }
        return (profile.Rpc(accepted ? MintServerRpc.ClientActivateAbilitySucceed : MintServerRpc.ClientActivateAbilityFailed), writer.Buffer);
    }

    public static (uint Index, BitBuffer Data) EndOrCancel(MintServerProtocolProfile profile,
        uint handle, AbilityActivationInfo info, bool cancelled)
    {
        var writer = new BitWriter();
        writer.Bit(true);
        writer.U32(handle);
        writer.Bit(true);
        writer.Write(3, info.Mode);
        writer.Bit(info.CanBeEndedByOtherInstance);
        info.PredictionKey.Write(writer);
        return (profile.Rpc(cancelled ? MintServerRpc.ClientCancelAbility : MintServerRpc.ClientEndAbility), writer.Buffer);
    }

    public static (uint Index, BitBuffer Data) StateBreak(MintServerProtocolProfile profile,
        CharacterState state, CurrentPredictionKey key)
    {
        // Same rollback shape used by the native rejected-enter response: an empty
        // argument list, no requester, local policy, the prediction key and success.
        var writer = new BitWriter();
        writer.Bit(true);
        writer.Write(7, (byte)state);
        writer.U32(0);
        writer.Write(7, 0);
        writer.F32(0);
        writer.Write(2, 0);
        key.Write(writer);
        writer.Bit(true);
        return (profile.Rpc(MintServerRpc.SendBreakStateRequestToClient), writer.Buffer);
    }

    public static (uint Index, BitBuffer Data) State(MintServerProtocolProfile profile,
        CharacterStateRequest request, bool enter, bool accepted)
    {
        var writer = new BitWriter();
        writer.Bit(true);
        if (enter && !accepted)
        {
            // Native server rolls back a rejected predicted enter using a successful break.
            writer.Write(7, (byte)request.State);
            writer.U32(0);
            writer.Write(7, 0);
            writer.F32(0);
            writer.Write(2, 0);
            request.PredictionKey.Write(writer);
            writer.Bit(true);
            return (profile.Rpc(MintServerRpc.SendBreakStateRequestToClient), writer.Buffer);
        }
        writer.Bits(request.Body);
        writer.Bit(accepted);
        return (profile.Rpc(enter ? MintServerRpc.SendEnterStateRequestToClient : MintServerRpc.SendBreakStateRequestToClient), writer.Buffer);
    }
}
