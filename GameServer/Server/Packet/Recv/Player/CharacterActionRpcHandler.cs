using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class CharacterActionRpcHandler
{
    private static readonly Logger Logger = new("MintServerActions");
    private static int _loggedRejectPayloads;

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var actions = session.World.Actions;
        var pawnRpc = rpc is MintServerRpc.ServerMontage_JumpToSection or MintServerRpc.ServerMulticastMontage
            or MintServerRpc.ServerStopAnimMontage or MintServerRpc.ServerCheckEquipWeapon
            or MintServerRpc.ServerOnSkillEffectEnd or MintServerRpc.ServerPlayJumpoutLoopMontage
            or MintServerRpc.ServerSetCurrentWeaponHoldState or MintServerRpc.ServerRemoveGameEffectsWithClass
            or MintServerRpc.ServerActivateGameEffectsWithClassByActor or MintServerRpc.ServerAbilityFunction;
        var state = rpc is MintServerRpc.SendEnterStateRequestToServer or MintServerRpc.SendBreakStateRequestToServer;
        if (pawnRpc)
        {
            if (!actions.OwnsPawn(session.Connection.Controller, actor, target))
            {
                actions.ReportDroppedRpc(rpc, session.Connection.Controller, actor, target, pawn: true);
                return;
            }
        }
        else if (!actions.Owns(session.Connection.Controller, actor, target, ability: !state))
        {
            actions.ReportDroppedRpc(rpc, session.Connection.Controller, actor, target, pawn: false);
            return;
        }
        var startPosition = reader.Position;
        var totalBits = reader.Length - startPosition;
        try
        {
            switch (rpc)
            {
                case MintServerRpc.ServerReceiveGameplayEventToActor:
                    if (!reader.Bit()) throw new InvalidDataException("Missing gameplay event tag.");
                    var eventTag = CharacterActionWire.GameplayTag(reader);
                    var payload = CharacterActionWire.GameplayEvent(reader);
                    var section = 0;
                    var loop = 0;
                    if (reader.Bit())
                    {
                        reader.Name(); reader.U32();
                        section = unchecked((int)reader.U32()); loop = unchecked((int)reader.U32());
                    }
                    var eventKey = CharacterActionWire.Prediction(reader);
                    var eventTime = reader.Bit() ? reader.F32() : 0;
                    CharacterActionWire.End(reader);
                    if (!float.IsFinite(eventTime) || eventTime < 0) throw new InvalidDataException("Invalid event timestamp.");
                    actions.GameplayEvent(payload, eventTag, eventKey, section, loop);
                    break;
                case MintServerRpc.ServerAbilityRPCBatch:
                    var batch = CharacterActionWire.Batch(reader);
                    CharacterActionWire.End(reader);
                    if (actions.Activate(batch.Handle, batch.InputPressed, batch.Key) && batch.Ended)
                        actions.End(batch.Handle, batch.Key);
                    break;
                case MintServerRpc.SendEnterStateRequestToServer:
                case MintServerRpc.SendBreakStateRequestToServer:
                    var enter = rpc == MintServerRpc.SendEnterStateRequestToServer;
                    var request = CharacterActionWire.StateRequest(reader, enter);
                    var alreadyApplied = reader.Bit();
                    CharacterActionWire.End(reader);
                    actions.ChangeState(request, enter, alreadyApplied);
                    break;
                case MintServerRpc.ServerTryActivateAbility:
                case MintServerRpc.ServerTryActivateAbilityWithEventData:
                    var handle = CharacterActionWire.Handle(reader);
                    var pressed = reader.Bit();
                    var key = CharacterActionWire.Prediction(reader);
                    BitBuffer? triggerEventData = null;
                    if (rpc == MintServerRpc.ServerTryActivateAbilityWithEventData)
                        triggerEventData = CharacterActionWire.EmptyGameplayEvent(reader);
                    CharacterActionWire.End(reader);
                    actions.Activate(handle, pressed, key, triggerEventData);
                    break;
                case MintServerRpc.HTServerTryActivateAbilityWithData:
                case MintServerRpc.ServerTriggerAbilityNextSection:
                    var dataHandle = CharacterActionWire.Handle(reader);
                    var data = CharacterActionWire.EventData(reader);
                    float? time = rpc == MintServerRpc.ServerTriggerAbilityNextSection
                        ? reader.Bit() ? reader.F32() : 0F : null;
                    CharacterActionWire.End(reader);
                    actions.SetEventData(dataHandle, data, time);
                    break;
                case MintServerRpc.ServerEndAbility:
                case MintServerRpc.ServerCancelAbility:
                    var endHandle = CharacterActionWire.Handle(reader);
                    var info = CharacterActionWire.ActivationInfo(reader);
                    CurrentPredictionKey endKey = default;
                    if (rpc == MintServerRpc.ServerEndAbility)
                    {
                        endKey = CharacterActionWire.Prediction(reader);
                        if (endKey.IsServerInitiated) return;
                    }
                    CharacterActionWire.End(reader);
                    var targetKey = info.PredictionKey.IsValid ? info.PredictionKey : endKey;
                    actions.End(endHandle, targetKey, rpc == MintServerRpc.ServerCancelAbility);
                    break;
                case MintServerRpc.ServerSetInputPressed:
                case MintServerRpc.ServerSetInputReleased:
                    var inputHandle = CharacterActionWire.Handle(reader);
                    CharacterActionWire.End(reader);
                    actions.SetInput(inputHandle, rpc == MintServerRpc.ServerSetInputPressed);
                    break;
                case MintServerRpc.ServerSetReplicatedEvent:
                case MintServerRpc.ServerSetReplicatedEventWithPayload:
                    var eventType = reader.Bit() ? (byte)reader.Read(4) : (byte)0;
                    var eventHandle = CharacterActionWire.Handle(reader);
                    var original = CharacterActionWire.Prediction(reader);
                    var current = CharacterActionWire.Prediction(reader);
                    if (rpc == MintServerRpc.ServerSetReplicatedEventWithPayload && reader.Bit())
                    {
                        var vector = reader.PackedVector(100);
                        if (!double.IsFinite(vector.X) || !double.IsFinite(vector.Y) || !double.IsFinite(vector.Z))
                            throw new InvalidDataException("Invalid ability event vector.");
                    }
                    CharacterActionWire.End(reader);
                    actions.ReplicatedEvent(eventHandle, eventType, original, current);
                    break;
                case MintServerRpc.ServerCurrentMontageJumpToSectionName:
                    _ = CharacterActionWire.ObjectParam(reader);
                    var jumpSection = CharacterActionWire.NameParam(reader);
                    CharacterActionWire.End(reader);
                    actions.UpdateActiveMontageSection(jumpSection);
                    break;
                case MintServerRpc.ServerCurrentMontageSetNextSectionName:
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = CharacterActionWire.FloatParam(reader);
                    _ = CharacterActionWire.NameParam(reader);
                    var nextSection = CharacterActionWire.NameParam(reader);
                    CharacterActionWire.End(reader);
                    actions.UpdateActiveMontageSection(nextSection);
                    break;
                case MintServerRpc.ServerCurrentMontageSetPlayRate:
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = CharacterActionWire.FloatParam(reader);
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerSetReplicatedTargetData:
                    var tdHandle = CharacterActionWire.Handle(reader);
                    var tdOriginal = CharacterActionWire.Prediction(reader);
                    CharacterActionWire.TargetDataParam(reader);
                    if (reader.Bit()) _ = CharacterActionWire.GameplayTag(reader);
                    var tdCurrent = CharacterActionWire.Prediction(reader);
                    CharacterActionWire.End(reader);
                    actions.ReplicatedTargetData(tdHandle, tdOriginal, tdCurrent, cancelled: false);
                    break;
                case MintServerRpc.ServerSetReplicatedTargetDataCancelled:
                    var tdcHandle = CharacterActionWire.Handle(reader);
                    var tdcOriginal = CharacterActionWire.Prediction(reader);
                    var tdcCurrent = CharacterActionWire.Prediction(reader);
                    CharacterActionWire.End(reader);
                    actions.ReplicatedTargetData(tdcHandle, tdcOriginal, tdcCurrent, cancelled: true);
                    break;
                case MintServerRpc.ServerAbilityFunction_HybridMode:
                case MintServerRpc.ServerAbilityFunction:
                    _ = CharacterActionWire.ParameterWrapperArrayParam(reader);
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerFinishAutoFire:
                    _ = CharacterActionWire.ObjectParam(reader);
                    CharacterActionWire.GuidParam(reader);
                    _ = CharacterActionWire.UInt32Param(reader);
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerTriggerRootMotionNotifyArgs:
                    var rmHandle = CharacterActionWire.Handle(reader);
                    var rmArgs = CharacterActionWire.RootMotionArgs(reader);
                    CharacterActionWire.End(reader);
                    actions.ApplyRootMotion(rmHandle, rmArgs);
                    break;
                case MintServerRpc.ServerMontage_JumpToSection:
                    var charJumpSection = CharacterActionWire.NameParam(reader);
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = reader.Bit();
                    _ = reader.Bit();
                    CharacterActionWire.End(reader);
                    actions.UpdateActiveMontageSection(charJumpSection);
                    break;
                case MintServerRpc.ServerMulticastMontage:
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = CharacterActionWire.FloatParam(reader);
                    var startSection = CharacterActionWire.NameParam(reader);
                    _ = reader.Bit();
                    _ = reader.Bit();
                    CharacterActionWire.End(reader);
                    actions.UpdateActiveMontageSection(startSection);
                    break;
                case MintServerRpc.ServerStopAnimMontage:
                    _ = CharacterActionWire.ObjectParam(reader);
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerPlayJumpoutLoopMontage:
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerCheckEquipWeapon:
                    var equip = reader.Bit();
                    _ = reader.Bit();
                    _ = reader.Bit();
                    CharacterActionWire.End(reader);
                    actions.SetWeaponHoldState(equip ? 2U : 0U);
                    break;
                case MintServerRpc.ServerSetCurrentWeaponHoldState:
                    var holdState = CharacterActionWire.EnumParam(reader,
                        bits: MintServerProtocolProfiles.WeaponHoldStateBits,
                        maxExclusive: MintServerProtocolProfiles.WeaponHoldStateMax);
                    CharacterActionWire.End(reader);
                    actions.SetWeaponHoldState(holdState);
                    break;
                case MintServerRpc.ServerOnSkillEffectEnd:
                    _ = CharacterActionWire.EnumParam(reader, bits: 4, maxExclusive: 15);
                    _ = CharacterActionWire.SkillEffectEndParam(reader);
                    _ = reader.Bit();
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerRemoveGameEffectsWithClass:
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = CharacterActionWire.Int32Param(reader);
                    _ = CharacterActionWire.ObjectParam(reader);
                    CharacterActionWire.End(reader);
                    break;
                case MintServerRpc.ServerActivateGameEffectsWithClassByActor:
                    _ = CharacterActionWire.ObjectParam(reader);
                    _ = CharacterActionWire.ObjectParam(reader);
                    CharacterActionWire.BufferDataParam(reader);
                    _ = CharacterActionWire.EnumParam(reader, bits: 7, maxExclusive: 69);
                    var buffKey = CharacterActionWire.Prediction(reader);
                    if (buffKey.IsServerInitiated) return;
                    CharacterActionWire.End(reader);
                    break;
                default:
                    throw new InvalidDataException($"Unexpected character action RPC {rpc}.");
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException)
        {
            // Drop only this RPC so a malformed action cannot discard later reliable requests.
            if (Interlocked.Increment(ref _loggedRejectPayloads) <= 16)
                Logger.Warn($"Rejected {rpc}: {exception.Message} (bits={totalBits}, hex={GachaRpcHandler.PeekHex(reader, startPosition)})");
            else
                Logger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }
}
