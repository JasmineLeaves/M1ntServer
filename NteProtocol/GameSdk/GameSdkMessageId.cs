namespace MintServer.NteProtocol.GameSdk;

/// <summary>Message identifiers declared by the supplied fadia-rs GameSDK.</summary>
public enum GameSdkMessageId : uint
{
    GatewayClientLoginReq = 1106,
    GatewayClientLoginRes = 1107,
    GatewayServerCustomMsg = 1110,
    GatewayServerCustomMsgData = 1112,
    GatewayClientTravelCmd = 1117,
    GatewayServerVersionCmd = 1120,
    GatewayClientKeepAliveCmd = 1121,
    GatewayServerKeepAliveCmd = 1122,
    GameDataFirstSync = 1652
}
