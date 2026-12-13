using System.Buffers.Binary;
using System.Net;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;

namespace MintServer.WebServer.MintServer;

public static class GameSdkPackets
{
    private static readonly byte[] Header = Convert.FromHexString("0000000000000a000c000400000008000a000000");
    public const int MaximumPacketBytes = 1024 * 1024;

    public static void ValidateLogin(byte[] payload, MintServerProtocolProfile profile)
    {
        var login = new FlatTable(payload);
        for (var i = 0; i < 14; i++)
            if (i == 3) _ = login.UInt32(i); else _ = login.String(i);
        if (profile.UsesReferenceLayouts) return;
        // Current native builder 0x146b45bc0 appends three 32-bit scalars
        // and one string. Optional fields are validated without inventing semantics.
        for (var i = 14; i < 17; i++) _ = login.UInt32(i);
        _ = login.String(17);
    }

    public static byte[] Version(IPEndPoint remote)
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Frame((uint)GameSdkMessageId.GatewayServerVersionCmd, FlatTable.Build("20200704", remote.Address.ToString(), remote.Port,
            (byte)1, 30U, uint.MaxValue, 11000, now - 3 * 3600 * 1000, now));
    }

    public static byte[] Travel(MintServerConfiguration config, string? playerUid = null, ulong? roleId = null, string? character = null) => Frame((uint)GameSdkMessageId.GatewayClientTravelCmd, FlatTable.Build(
        131644UL, playerUid ?? "Molly", "", "", config.AdvertisedGameAddress, "", "", roleId ?? 1337UL,
        $"/Game/Blueprints/Character/Player/{character ?? config.PlayerCharacter}.{character ?? config.PlayerCharacter}_C",
        null, 322, 1, true, 0xCDCDCDCDU));

    public static byte[] Frame(uint messageId, byte[] payload)
    {
        var result = new byte[16 + Header.Length + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)(result.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)Header.Length);
        Header.CopyTo(result, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8 + Header.Length), messageId);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12 + Header.Length), (uint)payload.Length);
        payload.CopyTo(result, 16 + Header.Length);
        return result;
    }

    public static (uint MessageId, byte[] Payload) Parse(byte[] frame)
    {
        if (frame.Length < 12) throw new InvalidDataException("Truncated GameSDK packet.");
        var headerLength = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        if (headerLength > frame.Length - 12) throw new InvalidDataException("Invalid GameSDK header length.");
        var offset = 4 + (int)headerLength;
        var id = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset));
        var length = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset + 4));
        if (length != frame.Length - offset - 8) throw new InvalidDataException("Invalid GameSDK payload length.");
        return (id, frame[(offset + 8)..]);
    }
}
