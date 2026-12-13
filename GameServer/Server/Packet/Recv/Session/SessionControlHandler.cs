using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Server.MintServer;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Session;

public static class SessionControlHandler
{
    private static readonly Logger Logger = new("MintServerControl");

    public static void HandleHello(MintServerConnection connection, BitReader reader)
    {
        _ = reader.Read(8);
        _ = reader.U32();
        _ = reader.String();
        _ = reader.Read(16);
        connection.SendControl(ControlMessageId.Challenge, writer => writer.String("8B69DF87"));
    }

    public static void HandleNetSpeed(MintServerConnection connection, BitReader reader) =>
        connection.NetSpeed = reader.U32();

    public static void HandleLogin(MintServerSession session, BitReader reader)
    {
        _ = reader.String();
        var requestUrl = reader.String();
        var uniqueHeader = (byte)reader.Read(8);
        var unique = reader.String();
        var platform = reader.String();
        Logger.Debug($"Control Login fields: uniqueHeader={uniqueHeader}, unique='{unique}', platform='{platform}', url='{requestUrl}'.");
        session.Login(unique, requestUrl);
    }

    public static void HandleJoin(MintServerSession session) => session.Join();

    public static string HandleCloseReason(BitReader reader) => reader.String();
}
