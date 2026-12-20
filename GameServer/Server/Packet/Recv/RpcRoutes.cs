using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv.Movement;
using MintServer.GameServer.Server.Packet.Recv.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv;

internal static class RpcRoutes
{
    [RpcHandler(MintServerRpc.ServerAcknowledgePossession)]
    private static void AcknowledgePossession(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) =>
        PlayerRpcHandler.HandleAcknowledgePossession(session.World, session.Connection, actor, reader);

    [RpcHandler(MintServerRpc.ServerRequestActorItems)]
    private static void RequestActorItems(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => session.QueueActorItems();

    [RpcHandler(MintServerRpc.ServerSetLockDirectionType)]
    private static void SetLockDirection(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerRpcHandler.HandleSetLockDirection(session.World);

    [RpcHandler(MintServerRpc.ServerHeartbeat)]
    private static void Heartbeat(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerRpcHandler.HandleHeartbeat(session.World, actor);

    [RpcHandler(MintServerRpc.ServerPlayerRename)]
    private static void RenamePlayer(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerRpcHandler.HandleRename(session.World, reader);

    [RpcHandler(MintServerRpc.ServerEditPlayerInfoRPC)]
    private static void EditPlayerInfo(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerProfileRpcHandler.Handle(session, actor, target, reader);

    [RpcHandler(MintServerRpc.ServerAppearanceRpc)]
    private static void Appearance(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => AppearanceRpcHandler.Handle(session, actor, target, reader);

    [RpcHandler(MintServerRpc.ServerComposeRPC)]
    private static void Compose(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => ComposeRpcHandler.Handle(session, actor, target, reader);

    [RpcHandler(MintServerRpc.ServerAddMiniMapCustomMarkIcon, MintServerRpc.ServerModifyMiniMapCustomMarkIcon,
        MintServerRpc.ServerDeleteMiniMapCustomMarkIcon, MintServerRpc.ServerDeleteAllMiniMapCustomMarkIcons)]
    private static void MapMarks(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => MapMarkRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerCharacterForkChange, MintServerRpc.ServerCharacterForkUnequiped,
        MintServerRpc.ServerEquipmentItemLocked, MintServerRpc.ServerForkItemLocked)]
    private static void Equipment(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => EquipmentRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerMailRPC)]
    private static void Mail(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => MailRpcHandler.Handle(session, actor, target, reader);

    [RpcHandler(MintServerRpc.ServerGashaponLotteryRpc, MintServerRpc.ServerGashaponRPC,
        MintServerRpc.ServerMonopolyRpc)]
    private static void Gacha(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => GachaRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.Server_Friend_RPC, MintServerRpc.Server_UserCache_RPC,
        MintServerRpc.ServerSendChatEmojiMessage, MintServerRpc.ServerReCreateChatChannel,
        MintServerRpc.ServerUpdateSaveChatEmojis)]
    private static void Social(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => SocialRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerCharacterUpgrade, MintServerRpc.ServerCharacterUpgradeWithFullExps,
        MintServerRpc.ServerCharacterBreakthrough, MintServerRpc.ServerCharacterBreakthroughRewardGet,
        MintServerRpc.ServerCharacterAwaken, MintServerRpc.ServerUpgradeCharacterAbility,
        MintServerRpc.ServerUpgradeCharacterAbilityToLevel)]
    private static void CharacterCultivation(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => CharacterCultivationRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerWorldLevelRPC)]
    private static void WorldLevel(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => WorldLevelRpcHandler.Handle(session, actor, target, reader);

    [RpcHandler(MintServerRpc.ServerMovePacked)]
    private static void Move(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => MovementRpcHandler.Handle(session.World, session.Connection, actor, reader);

    [RpcHandler(MintServerRpc.ServerTravelToTeleport)]
    private static void TravelToTeleport(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => TeleportRpcHandler.Handle(session, actor, reader);

    [RpcHandler(MintServerRpc.ServerMapIconTransfer, MintServerRpc.ServerActivateTeleport)]
    private static void MapTeleport(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => TeleportRpcHandler.HandleMap(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerChangeCharacter)]
    private static void ChangeCharacter(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerRpcHandler.HandleChangeCharacter(session, actor, reader);

    [RpcHandler(MintServerRpc.ServerActiveCharacterFormation, MintServerRpc.ServerSetFormationName,
        MintServerRpc.ServerCharacterEquipFormation, MintServerRpc.ServerCharacterChangeFormation,
        MintServerRpc.ServerCharacterUnEquipFormation, MintServerRpc.ServerFormationExchangeCharacter,
        MintServerRpc.ServerChangeFormationAll, MintServerRpc.ServerSetFormationPersistent)]
    private static void CharacterFormation(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => CharacterFormationRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerRequestTPSVehicleLean)]
    private static void PlayerGameplay(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerGameplayRpcHandler.Handle(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerSetGaitRPC)]
    private static void SetGait(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => PlayerGameplayRpcHandler.HandleSetGait(session, actor, target, rpc, reader);

    [RpcHandler(MintServerRpc.ServerSetCampPlanName)]
    private static void SetCampPlanName(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => CampPlanNameRpcHandler.Handle(session, actor, target, reader);

    private static int _unsupportedGameplayLogs;
    private static readonly Logger Logger = new("MintServerRPC");

    [RpcHandler(
        MintServerRpc.ServerCancelCover, MintServerRpc.ServerCommand, MintServerRpc.ServerConfirmGameplayTrialExit,
        MintServerRpc.ServerConsumeBackgroundStage, MintServerRpc.ServerEnterElectricRoad, MintServerRpc.ServerEquipItem,
        MintServerRpc.ServerEquipmentRpc, MintServerRpc.ServerExitGameplay, MintServerRpc.ServerFinishCoverEntry,
        MintServerRpc.ServerRegisterGameplayEntranceVisit, MintServerRpc.ServerReleaseGangChaseNpc, MintServerRpc.ServerRequestCoverAim,
        MintServerRpc.ServerRequestCoverEntryPreview, MintServerRpc.ServerRequestExitTPSHipFire, MintServerRpc.ServerRequestGameplayExitSync,
        MintServerRpc.ServerRequestGangChaseSpawnManager, MintServerRpc.ServerRoomNpcCommonBehaviorFun,
        MintServerRpc.ServerSetCoverMovement, MintServerRpc.ServerSetStateSnapshot, MintServerRpc.ServerStart,
        MintServerRpc.ServerSubmitPaintingCompletion, MintServerRpc.ServerSwingEventReliable, MintServerRpc.ServerSwingEventUnreliable,
        MintServerRpc.ServerTeleportPlayerToStageStart, MintServerRpc.ServerToggleCover,
        MintServerRpc.ServerUpdateTPSVehicleAim,
        MintServerRpc.TryGrantExecutionExtraDrop)]
    private static void UnsupportedGameplay(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        // The reflected API and parameters are recorded; generic routing is not a substitute for server rules.
        if (System.Threading.Interlocked.Increment(ref _unsupportedGameplayLogs) <= 32)
            Logger.Warn($"Ignored gameplay RPC {rpc}: its server behavior is not implemented.");
    }

    [RpcHandler(MintServerRpc.SendEnterStateRequestToServer, MintServerRpc.SendBreakStateRequestToServer,
        MintServerRpc.ServerTryActivateAbility, MintServerRpc.ServerTryActivateAbilityWithEventData,
        MintServerRpc.ServerReceiveGameplayEventToActor, MintServerRpc.ServerAbilityRPCBatch,
        MintServerRpc.HTServerTryActivateAbilityWithData, MintServerRpc.ServerTriggerAbilityNextSection,
        MintServerRpc.ServerEndAbility, MintServerRpc.ServerCancelAbility, MintServerRpc.ServerSetInputPressed,
        MintServerRpc.ServerSetInputReleased, MintServerRpc.ServerSetReplicatedEvent,
        MintServerRpc.ServerSetReplicatedEventWithPayload, MintServerRpc.ServerCurrentMontageJumpToSectionName,
        MintServerRpc.ServerCurrentMontageSetNextSectionName, MintServerRpc.ServerCurrentMontageSetPlayRate,
        MintServerRpc.ServerSetReplicatedTargetData, MintServerRpc.ServerSetReplicatedTargetDataCancelled,
        MintServerRpc.ServerAbilityFunction_HybridMode, MintServerRpc.ServerFinishAutoFire,
        MintServerRpc.ServerTriggerRootMotionNotifyArgs, MintServerRpc.ServerMontage_JumpToSection,
        MintServerRpc.ServerMulticastMontage, MintServerRpc.ServerStopAnimMontage,
        MintServerRpc.ServerCheckEquipWeapon, MintServerRpc.ServerOnSkillEffectEnd,
        MintServerRpc.ServerPlayJumpoutLoopMontage, MintServerRpc.ServerSetCurrentWeaponHoldState,
        MintServerRpc.ServerRemoveGameEffectsWithClass, MintServerRpc.ServerActivateGameEffectsWithClassByActor,
        MintServerRpc.ServerAbilityFunction)]
    private static void CharacterAction(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader) => CharacterActionRpcHandler.Handle(session, actor, target, rpc, reader);
}
