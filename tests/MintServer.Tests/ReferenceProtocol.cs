using MintServer.NteProtocol;

namespace MintServer.Tests;

internal static class ReferenceProtocol
{
    public const uint NetworkVersion = 2566650454;

    public static MintServerProtocolProfile Profile { get; } = new("1.3.10", null, NetworkVersion, true,
    [
        new(MintServerRpc.ServerMovePacked, "HTPlayerCharacter", 42, true),
        new(MintServerRpc.ClientRestart, "PlayerControllerBase", 42, false),
        new(MintServerRpc.ClientRetryClientRestart, "PlayerControllerBase", 43, false),
        new(MintServerRpc.ClientSetHUD, "PlayerControllerBase", 50, false),
        new(MintServerRpc.ServerAcknowledgePossession, "PlayerControllerBase", 69, true),
        new(MintServerRpc.ServerRequestActorItems, "PlayerControllerBase", 197, true),
        new(MintServerRpc.ServerSetLockDirectionType, "PlayerControllerBase", 203, true),
        new(MintServerRpc.ClientSetCharacterItems, "InventoryComponent", 6, false),
        new(MintServerRpc.ClientDataLayer, "PlayerState", 262, false),
        new(MintServerRpc.ClientQuestInfo, "PlayerState", 368, false),
        new(MintServerRpc.ClientSubmittedQuest, "PlayerState", 369, false),
        new(MintServerRpc.ClientHeartbeatResponse, "PlayerState", 167, false),
        new(MintServerRpc.ClientInitialRpcsFinished, "PlayerState", 168, false),
        new(MintServerRpc.ClientPlayerProperties, "PlayerState", 470, false),
        new(MintServerRpc.ServerHeartbeat, "PlayerState", 479, true),
        new(MintServerRpc.ServerPlayerRename, "PlayerState", 676, true)
    ], [], [], []);
}
