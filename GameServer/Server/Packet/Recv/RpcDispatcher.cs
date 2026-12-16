using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv.Movement;
using MintServer.GameServer.Server.Packet.Recv.Player;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv;

public static class RpcDispatcher
{
    private static readonly Logger Logger = new("MintServerRPC");

    public static void Dispatch(MintServerSession session, NetworkGuid actor, NetworkGuid target, uint index, BitReader reader)
    {
        var world = session.World;
        var connection = session.Connection;
        var layout = world.Actors.ContainsKey(target)
            ? world.ActorObject(target).Layout.Name
            : world.Objects[target].Layout.Name;
        if (!world.Profile.TryServerRpc(layout, index, out var rpc))
        {
            Logger.Warn($"Unhandled {layout} RPC {index} for profile {world.Profile.Id}");
            return;
        }
        switch (rpc)
        {
            case MintServerRpc.ServerAcknowledgePossession:
                PlayerRpcHandler.HandleAcknowledgePossession(world, connection, actor, reader); break;
            case MintServerRpc.ServerRequestActorItems:
                session.QueueActorItems(); break;
            case MintServerRpc.ServerSetLockDirectionType:
                PlayerRpcHandler.HandleSetLockDirection(world); break;
            case MintServerRpc.ServerHeartbeat:
                PlayerRpcHandler.HandleHeartbeat(world, actor); break;
            case MintServerRpc.ServerPlayerRename:
                PlayerRpcHandler.HandleRename(world, reader); break;
            case MintServerRpc.ServerEditPlayerInfoRPC:
                PlayerProfileRpcHandler.Handle(session, actor, target, reader); break;
            case MintServerRpc.ServerAppearanceRpc:
                AppearanceRpcHandler.Handle(session, actor, target, reader); break;
            case MintServerRpc.ServerComposeRPC:
                ComposeRpcHandler.Handle(session, actor, target, reader); break;
            case MintServerRpc.ServerAddMiniMapCustomMarkIcon:
            case MintServerRpc.ServerModifyMiniMapCustomMarkIcon:
            case MintServerRpc.ServerDeleteMiniMapCustomMarkIcon:
            case MintServerRpc.ServerDeleteAllMiniMapCustomMarkIcons:
                MapMarkRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerCharacterForkChange:
            case MintServerRpc.ServerCharacterForkUnequiped:
            case MintServerRpc.ServerEquipmentItemLocked:
            case MintServerRpc.ServerForkItemLocked:
                EquipmentRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerMailRPC:
                MailRpcHandler.Handle(session, actor, target, reader); break;
            case MintServerRpc.ServerGashaponLotteryRpc:
            case MintServerRpc.ServerGashaponRPC:
            case MintServerRpc.ServerMonopolyRpc:
                GachaRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.Server_Friend_RPC:
            case MintServerRpc.ServerSendChatEmojiMessage:
            case MintServerRpc.ServerReCreateChatChannel:
            case MintServerRpc.ServerUpdateSaveChatEmojis:
                SocialRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerCharacterUpgrade:
            case MintServerRpc.ServerCharacterUpgradeWithFullExps:
            case MintServerRpc.ServerCharacterBreakthrough:
            case MintServerRpc.ServerCharacterBreakthroughRewardGet:
            case MintServerRpc.ServerCharacterAwaken:
            case MintServerRpc.ServerUpgradeCharacterAbility:
            case MintServerRpc.ServerUpgradeCharacterAbilityToLevel:
                CharacterCultivationRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerAddItemsToQuickBarList:
            case MintServerRpc.ServerAddItemToQuickBarForce:
            case MintServerRpc.ServerChangeEquippedQuickBarItems:
            case MintServerRpc.ServerRevertQuickBarListToCustomize:
                QuickBarRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerMovePacked:
                MovementRpcHandler.Handle(world, connection, actor, reader); break;
            case MintServerRpc.ServerTravelToTeleport:
                TeleportRpcHandler.Handle(session, actor, reader); break;
            case MintServerRpc.ServerMapIconTransfer:
            case MintServerRpc.ServerActivateTeleport:
                TeleportRpcHandler.HandleMap(session, actor, target, rpc, reader); break;
            case MintServerRpc.ServerChangeCharacter:
                PlayerRpcHandler.HandleChangeCharacter(session, actor, reader); break;
            case MintServerRpc.ServerActiveCharacterFormation:
            case MintServerRpc.ServerSetFormationName:
            case MintServerRpc.ServerCharacterEquipFormation:
            case MintServerRpc.ServerCharacterChangeFormation:
            case MintServerRpc.ServerCharacterUnEquipFormation:
            case MintServerRpc.ServerFormationExchangeCharacter:
            case MintServerRpc.ServerChangeFormationAll:
                CharacterFormationRpcHandler.Handle(session, actor, target, rpc, reader); break;
            case MintServerRpc.SendEnterStateRequestToServer:
            case MintServerRpc.SendBreakStateRequestToServer:
            case MintServerRpc.ServerTryActivateAbility:
            case MintServerRpc.ServerTryActivateAbilityWithEventData:
            case MintServerRpc.ServerReceiveGameplayEventToActor:
            case MintServerRpc.ServerAbilityRPCBatch:
            case MintServerRpc.HTServerTryActivateAbilityWithData:
            case MintServerRpc.ServerTriggerAbilityNextSection:
            case MintServerRpc.ServerEndAbility:
            case MintServerRpc.ServerCancelAbility:
            case MintServerRpc.ServerSetInputPressed:
            case MintServerRpc.ServerSetInputReleased:
            case MintServerRpc.ServerSetReplicatedEvent:
            case MintServerRpc.ServerSetReplicatedEventWithPayload:
            case MintServerRpc.ServerCurrentMontageJumpToSectionName:
            case MintServerRpc.ServerCurrentMontageSetNextSectionName:
            case MintServerRpc.ServerCurrentMontageSetPlayRate:
            case MintServerRpc.ServerSetReplicatedTargetData:
            case MintServerRpc.ServerSetReplicatedTargetDataCancelled:
            case MintServerRpc.ServerAbilityFunction_HybridMode:
            case MintServerRpc.ServerFinishAutoFire:
            case MintServerRpc.ServerTriggerRootMotionNotifyArgs:
            case MintServerRpc.ServerMontage_JumpToSection:
            case MintServerRpc.ServerMulticastMontage:
            case MintServerRpc.ServerStopAnimMontage:
            case MintServerRpc.ServerCheckEquipWeapon:
            case MintServerRpc.ServerOnSkillEffectEnd:
            case MintServerRpc.ServerPlayJumpoutLoopMontage:
            case MintServerRpc.ServerSetCurrentWeaponHoldState:
            case MintServerRpc.ServerRemoveGameEffectsWithClass:
            case MintServerRpc.ServerActivateGameEffectsWithClassByActor:
            case MintServerRpc.ServerAbilityFunction:
                CharacterActionRpcHandler.Handle(session, actor, target, rpc, reader); break;
            default: throw new InvalidDataException($"Unexpected server RPC mapping: {rpc}");
        }
    }
}
