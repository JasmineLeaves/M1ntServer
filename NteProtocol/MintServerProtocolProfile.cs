using System.Collections.Frozen;

namespace MintServer.NteProtocol;

public enum MintServerRpc
{
    NetMulticast_NotifyOracleStoneOpen,
    ServerExitGameplay,
    ServerMovePacked,
    ClientRestart,
    ClientRetryClientRestart,
    ClientSetHUD,
    ServerAcknowledgePossession,
    ServerRequestActorItems,
    ServerSetLockDirectionType,
    ClientSetCharacterItems,
    ClientDataLayer,
    ClientQuestInfo,
    ClientSubmittedQuest,
    ClientHeartbeatResponse,
    ClientInitialRpcsFinished,
    ClientPlayerProperties,
    ServerHeartbeat,
    ServerPlayerRename,
    ClientInventoryNotifyMessage,
    ClientSetCharacterFormations,
    ClientSetCharacterEquipedFormation,
    ClientSetCurrCharacterFormationIndex,
    ClientMoveResponsePacked,
    ClientSetLocation,
    ServerTravelToTeleport,
    SendEnterStateRequestToServer,
    SendEnterStateRequestToClient,
    SendBreakStateRequestToServer,
    SendBreakStateRequestToClient,
    ServerTryActivateAbility,
    ClientActivateAbilitySucceed,
    ClientActivateAbilityFailed,
    ServerEndAbility,
    ServerCancelAbility,
    ServerSetInputPressed,
    ServerSetInputReleased,
    ServerSetReplicatedEvent,
    ServerSetReplicatedEventWithPayload,
    HTServerTryActivateAbilityWithData,
    ServerTriggerAbilityNextSection,
    ServerAbilityRPCBatch,
    ServerTryActivateAbilityWithEventData,
    ServerChangeCharacter,
    ServerActiveCharacterFormation,
    ServerChangeFormationAll,
    ServerCharacterChangeFormation,
    ServerCharacterEquipFormation,
    ServerCharacterUnEquipFormation,
    ServerFormationExchangeCharacter,
    ServerSetFormationName,
    ClientChangeCharacter,
    ServerReceiveGameplayEventToActor,
    ClientFunctionUnlock,
    ClientSyncSwitches,
    ServerMapIconTransfer,
    ServerActivateTeleport,
    ServerMailRPC,
    ClientMailRPC,
    ServerCharacterUpgrade,
    ServerCharacterUpgradeWithFullExps,
    ServerCharacterBreakthrough,
    ServerCharacterBreakthroughRewardGet,
    ServerCharacterAwaken,
    ServerUpgradeCharacterAbility,
    ServerUpgradeCharacterAbilityToLevel,
    ClientCharacterUpgrade,
    ClientCharacterBreakthrough,
    ClientCharacterAwaken,
    ServerWorldLevelRPC,
    ClientWorldLevelRPC,
    ClientNotifyWorldLevelChange,
    ServerGashaponLotteryRpc,
    ClientGashaponLotteryRpc,
    ServerGashaponRPC,
    ClientGashaponRPC,
    ServerMonopolyRpc,
    ClientMonopolyRpc,
    ClientInitAndReliableLotteryInfo,
    ClientSyncMonopolyLotteryGiftDatas,
    Server_Friend_RPC,
    Client_Friend_RPC,
    Server_UserCache_RPC,
    ServerSendChatEmojiMessage,
    ClientSendChatEmojiMessage,
    ServerReCreateChatChannel,
    ClientUpdateChatChannelId,
    ServerUpdateSaveChatEmojis,
    ClientUpdateSaveChatEmojis,
    ClientActivateAbilitySucceedWithEventData,
    ClientCancelAbility,
    ClientEndAbility,
    ClientSetReplicatedEvent,
    ServerCurrentMontageJumpToSectionName,
    ServerCurrentMontageSetNextSectionName,
    ServerCurrentMontageSetPlayRate,
    ServerSetReplicatedTargetData,
    ServerSetReplicatedTargetDataCancelled,
    ServerAbilityFunction_HybridMode,
    ServerFinishAutoFire,
    ServerTriggerRootMotionNotifyArgs,
    ServerMontage_JumpToSection,
    ServerMulticastMontage,
    ServerStopAnimMontage,
    ServerCheckEquipWeapon,
    ServerOnSkillEffectEnd,
    ServerPlayJumpoutLoopMontage,
    ServerSetCurrentWeaponHoldState,
    ServerRemoveGameEffectsWithClass,
    ServerActivateGameEffectsWithClassByActor,
    ServerAbilityFunction,
    ServerEditPlayerInfoRPC,
    ClientEditPlayerInfoRPC,
    ServerAppearanceRpc,
    ClientAppearanceRpc,
    ServerComposeRPC,
    ClientComposeRPC,
    ServerAddMiniMapCustomMarkIcon,
    ServerModifyMiniMapCustomMarkIcon,
    ServerDeleteMiniMapCustomMarkIcon,
    ServerDeleteAllMiniMapCustomMarkIcons,
    ClientDeleteMiniMapCustomMarkIcon,
    ServerCharacterForkChange,
    ServerCharacterForkUnequiped,
    ServerEquipmentItemLocked,
    ServerForkItemLocked,
    ServerSetGaitRPC,
    NetMulticastSetGaitRPC,
Act08_Check,
SwordChange,
end_plus,
tonghide,
ClientTryOverLap,
EventOn_LeaveBattleBox,
EventOn_OverlapBox,
Brocast_Complete,
Brocast_LeaveRange,
Brocast_OnStartOverLap,
Brocast_OverLapLeaveRangeAgain,
CloseGate,
OpenGate,
ClientNotifySpotlightImmuneDeath,
TryGrantExecutionExtraDrop,
MulticastShowBuffReactionText,
MulticastHit,
MultiReceiveOnExploded,
ClientConfirmTPSVehicleLean,
ServerRequestExitTPSHipFire,
ServerRequestTPSVehicleLean,
ServerUpdateTPSVehicleAim,
ClientAbilityFunction,
ClientApplyGameplayEffectOnNetTargetList,
ClientConfirmInteractRequest,
ClientRecoverTimedGameAndUIInput,
ClientSummonAISucceeded_HybridMode,
ServerCommand,
ServerEnterElectricRoad,
ServerStart,
ServerTeleportPlayerToStageStart,
ClientBeginGameplayTrialTransition,
ClientCampPlanOpResult,
ClientCancelGameplayTrialTransition,
ClientEquipmentRpc,
ClientFinishGameplayEntranceUnload,
ClientFinishGameplayTrialTransition,
ClientGangChaseSpawnManagerByWave,
ClientPaintingRewardResult,
ClientResetGameplayTrialContext,
ClientRoomNpcCommonBehaviorFun,
ClientSetCampPlanName,
ClientSyncGameplayExit,
ServerConfirmGameplayTrialExit,
ServerEquipmentRpc,
ServerRegisterGameplayEntranceVisit,
ServerReleaseGangChaseNpc,
ServerRequestGameplayExitSync,
ServerRequestGangChaseSpawnManager,
ServerRoomNpcCommonBehaviorFun,
ServerSetCampPlanName,
ServerSetFormationPersistent,
ServerSubmitPaintingCompletion,
MulticastPlayHitReaction,
MulticastSwingEventReliable,
MulticastSwingEventUnreliable,
ServerSetStateSnapshot,
ServerSwingEventReliable,
ServerSwingEventUnreliable,
ClientConfirmCoverCanceled,
ClientRejectCoverAim,
ClientRejectCoverEntryPreview,
ServerCancelCover,
ServerFinishCoverEntry,
ServerRequestCoverAim,
ServerRequestCoverEntryPreview,
ServerSetCoverMovement,
ServerToggleCover,
ServerEquipItem,
NetMulticast_OnTakeShoot,
ServerConsumeBackgroundStage,
}

public sealed record MintServerRpcBinding(MintServerRpc Rpc, string Layout, uint Index, bool Server);
public sealed record MintServerFieldHandle(string Layout, string Field, uint Handle, string? Kind = null,
    uint Index = 0, bool Derived = false);
public sealed record MintServerLayoutBound(string Layout, uint MaximumIndex);
public sealed record MintServerClassNetCache(string ClassPath, uint FieldsBase, uint OwnFieldCount,
    uint ExclusiveEnd, uint ClassChecksum, string? SuperClass);
public sealed record MintServerFieldNetIndex(string ClassPath, string Field, uint FieldNetIndex,
    uint? Checksum, bool Derived = false);
public sealed record MintServerReplicationLayout(string ClassPath, uint ParentCount, uint CommandCount,
    bool Derived = false);

public sealed class MintServerProtocolProfile
{
    private readonly FrozenDictionary<MintServerRpc, MintServerRpcBinding> _rpcs;
    private readonly FrozenDictionary<(string Layout, uint Index), MintServerRpc> _serverRpcs;
    private readonly FrozenDictionary<(string Layout, string Field), uint> _handles;
    private readonly FrozenDictionary<(string Layout, string Field), MintServerFieldHandle> _fields;
    private readonly FrozenDictionary<string, uint> _bounds;
    private readonly FrozenDictionary<string, MintServerClassNetCache> _classNetCaches;
    private readonly FrozenDictionary<(string ClassPath, string Field), MintServerFieldNetIndex> _fieldNetIndices;
    private readonly FrozenDictionary<string, MintServerReplicationLayout> _replicationLayouts;
    public string Id { get; }
    public string ClientVersion { get; }
    public string? ClientSha256 { get; }
    public uint? NetworkVersion { get; }
    public bool UsesReferenceLayouts { get; }
    public IReadOnlyList<string> MissingEvidence { get; }
    public bool CanStart => MissingEvidence.Count == 0 && NetworkVersion.HasValue;

    internal MintServerProtocolProfile(string id, string? clientSha256, uint? networkVersion,
        bool usesReferenceLayouts, MintServerRpcBinding[] rpcs, MintServerFieldHandle[] handles,
        MintServerLayoutBound[] bounds, string[] missingEvidence, string clientVersion = MintServerProtocol.ClientVersion,
        MintServerClassNetCache[]? classNetCaches = null, MintServerFieldNetIndex[]? fieldNetIndices = null,
        MintServerReplicationLayout[]? replicationLayouts = null)
    {
        Id = id;
        ClientVersion = usesReferenceLayouts ? id : clientVersion;
        ClientSha256 = clientSha256;
        NetworkVersion = networkVersion;
        UsesReferenceLayouts = usesReferenceLayouts;
        MissingEvidence = Array.AsReadOnly(missingEvidence);
        _rpcs = rpcs.ToFrozenDictionary(binding => binding.Rpc);
        _serverRpcs = rpcs.Where(binding => binding.Server)
            .ToFrozenDictionary(binding => (binding.Layout, binding.Index), binding => binding.Rpc);
        _handles = handles.ToFrozenDictionary(binding => (binding.Layout, binding.Field), binding => binding.Handle);
        _fields = handles.ToFrozenDictionary(binding => (binding.Layout, binding.Field));
        _bounds = bounds.ToFrozenDictionary(binding => binding.Layout, binding => binding.MaximumIndex);
        _classNetCaches = (classNetCaches ?? []).ToFrozenDictionary(binding => binding.ClassPath, StringComparer.Ordinal);
        _fieldNetIndices = (fieldNetIndices ?? []).ToFrozenDictionary(
            binding => (binding.ClassPath, binding.Field));
        _replicationLayouts = (replicationLayouts ?? []).ToFrozenDictionary(binding => binding.ClassPath, StringComparer.Ordinal);
        if (!_rpcs.ContainsKey(MintServerRpc.Server_UserCache_RPC)
            && _fieldNetIndices.TryGetValue(("/Script/HTGame.HTPlayerState", "Server_UserCache_RPC"), out var userCacheRpc)
            && !_serverRpcs.ContainsKey(("PlayerState", userCacheRpc.FieldNetIndex)))
        {
            var binding = new MintServerRpcBinding(MintServerRpc.Server_UserCache_RPC, "PlayerState", userCacheRpc.FieldNetIndex, true);
            _rpcs = rpcs.Append(binding).ToFrozenDictionary(item => item.Rpc);
            _serverRpcs = rpcs.Append(binding).Where(item => item.Server)
                .ToFrozenDictionary(item => (item.Layout, item.Index), item => item.Rpc);
        }
    }

    internal MintServerProtocolProfile(string id, uint networkVersion, MintServerProtocolProfile source)
    {
        Id = id;
        ClientVersion = source.ClientVersion;
        ClientSha256 = source.ClientSha256;
        NetworkVersion = networkVersion;
        UsesReferenceLayouts = source.UsesReferenceLayouts;
        MissingEvidence = source.MissingEvidence;
        _rpcs = source._rpcs;
        _serverRpcs = source._serverRpcs;
        _handles = source._handles;
        _fields = source._fields;
        _bounds = source._bounds;
        _classNetCaches = source._classNetCaches;
        _fieldNetIndices = source._fieldNetIndices;
        _replicationLayouts = source._replicationLayouts;
    }

    public uint Rpc(MintServerRpc rpc) => _rpcs.TryGetValue(rpc, out var binding) ? binding.Index :
        throw new InvalidDataException($"Profile {Id} has no confirmed mapping for {rpc}.");

    public bool TryRpc(MintServerRpc rpc, out uint index)
    {
        if (_rpcs.TryGetValue(rpc, out var binding))
        {
            index = binding.Index;
            return true;
        }
        index = 0;
        return false;
    }

    public bool TryRpcBinding(MintServerRpc rpc, out MintServerRpcBinding binding) =>
        _rpcs.TryGetValue(rpc, out binding!);

    public bool TryServerRpc(string layout, uint index, out MintServerRpc rpc) =>
        _serverRpcs.TryGetValue((layout, index), out rpc);

    public bool TryHandle(string layout, string field, out uint handle) =>
        _handles.TryGetValue((layout, field), out handle);

    public bool TryLayoutBound(string layout, out uint maximumIndex) => _bounds.TryGetValue(layout, out maximumIndex);

    public bool TryField(string layout, string field, out MintServerFieldHandle binding) =>
        _fields.TryGetValue((layout, field), out binding!);

    public bool TryClassNetCache(string classPath, out MintServerClassNetCache cache) =>
        _classNetCaches.TryGetValue(classPath, out cache!);

    public bool TryFieldNetIndex(string classPath, string field, out MintServerFieldNetIndex binding) =>
        _fieldNetIndices.TryGetValue((classPath, field), out binding!);

    public bool TryReplicationLayout(string classPath, out MintServerReplicationLayout layout) =>
        _replicationLayouts.TryGetValue(classPath, out layout!);

    public void EnsureLayoutClass(string layout, string actualClass)
    {
        if (UsesReferenceLayouts || _bounds.ContainsKey(ResolveLayoutKey(layout, actualClass))) return;
        throw new InvalidDataException($"Profile {Id} has no observed {layout} layout for {actualClass}.");
    }

    /// <summary>
    /// Returns the layout key for <paramref name="layout"/> and <paramref name="actualClass"/>.
    /// In 1.5.14 and 1.6.5, all captured HTPlayerCharacter / WeaponBase Blueprint subclasses share the exact C++
    /// replicated field handles, so uncaptured subclasses fall back to the confirmed canonical template.
    /// </summary>
    public string ResolveLayoutKey(string layout, string? actualClass)
    {
        var key = LayoutKey(layout, actualClass);
        if (_bounds.ContainsKey(key) && (actualClass == null || _fields.ContainsKey((key, "remote_role"))))
            return key;
        if (actualClass == null || ClientVersion is not ("1.5.14" or "1.6.5"))
            return key;
        return layout switch
        {
            "HTPlayerCharacter" => "HTPlayerCharacter@/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C",
            "WeaponBase" => "WeaponBase@/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C",
            _ => key,
        };
    }

    public static string LayoutKey(string layout, string? actualClass) => actualClass == null ? layout : layout + "@" + actualClass;

    public IReadOnlyList<string> ObservedClasses(string layout) => _bounds.Keys
        .Where(key => key.StartsWith(layout + "@", StringComparison.Ordinal))
        .Select(key => key[(layout.Length + 1)..]).Order(StringComparer.Ordinal).ToArray();

    public void EnsureReady()
    {
        if (CanStart) return;
        throw new InvalidDataException($"Client profile {Id} is incomplete: {string.Join("; ", MissingEvidence)} " +
            "No listeners were opened. Supply matching protocol evidence before enabling this profile.");
    }
}

public static partial class MintServerProtocolProfiles
{
    private const string PreviousClient1514Sha256 = "8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657";

    public static bool IsKnownClientSha256(string? sha256) =>
        !string.IsNullOrWhiteSpace(sha256) &&
        (sha256 == CurrentClient.ClientSha256 ||
         sha256 == NativeClient.ClientSha256 ||
         sha256 == Client165.ClientSha256 ||
         sha256 == PreviousClient1514Sha256);

    public static MintServerProtocolProfile Select(string id) => id switch
    {
        "1.3.10"
            or "1.5.6" or "64ed3cae0b5f" or "native-64ed3cae0b5f"
            or "64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec"
            or "1.5.13" or "native-c3d9eecfb185"
            or "c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3"
            or "1.5.14" or "8cc26492f4d7" or "native-8cc26492f4d7"
            or "8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657"
            => throw new InvalidDataException($"Protocol {id} is no longer supported. Remove ProtocolProfile from your configuration to use {MintServerProtocol.ClientVersion}."),
        "current" => CurrentClient,
        "native-current" => NativeClient,
        _ when id == MintServerProtocol.ClientVersion || id == Client165.ClientVersion
            || id == Client165.Id || id == Client165.ClientSha256 || id == NativeClient.Id => Client165,
        _ when id == CurrentClient.Id => CurrentClient,
        _ => throw new InvalidDataException($"Unknown protocol profile: {id}")
    };

    public static MintServerProtocolProfile Select(string id, bool nativeLogin)
    {
        var profile = Select(id);
        return nativeLogin && ReferenceEquals(profile, CurrentClient) ? NativeClient : profile;
    }
}
