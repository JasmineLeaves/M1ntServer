namespace MintServer.NteProtocol.Unreal;

public enum ControlMessageId : byte
{
    Hello = 0,
    Welcome = 1,
    Challenge = 3,
    NetSpeed = 4,
    Login = 5,
    Join = 9,
    CloseReason = 23
}
