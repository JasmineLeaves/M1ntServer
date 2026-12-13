using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.MintServer;

public readonly record struct MintServerSessionId(byte Session, byte Client, IPEndPoint Remote);
public sealed record HandshakeReply(byte[] Data, int? ServerSequence = null, int? ClientSequence = null);

public sealed class StatelessHandshake
{
    private readonly MintServerProtocolProfile _profile;
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(64);

    public StatelessHandshake(MintServerProtocolProfile profile) => _profile = profile;

    public HandshakeReply? Receive(MintServerSessionId id, BitReader reader)
    {
        if (reader.Bit()) return null;
        _ = reader.Read(8);
        var version = (byte)reader.Read(8);
        var type = (byte)reader.Read(8);
        var count = (byte)reader.Read(8);
        _ = reader.U32(); _ = reader.Read(16);
        if (type == 0)
        {
            var timestamp = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));
            var cookie = Cookie(timestamp, id.Remote);
            var writer = Begin(id, 1, version, count);
            writer.Bit(false); writer.Write(64, timestamp); writer.Bytes(cookie);
            writer.Bytes(RandomNumberGenerator.GetBytes(16));
            return new(writer.Terminate());
        }
        if (type != 2) return null;
        _ = reader.Bit();
        var receivedTimestamp = reader.Read(64);
        var receivedCookie = reader.Bytes(20);
        var expected = Cookie(receivedTimestamp, id.Remote);
        if (!CryptographicOperations.FixedTimeEquals(expected, receivedCookie)) return null;
        var reply = Begin(id, 3, version, count);
        reply.Bit(true); reply.F64(-1); reply.Bytes(expected);
        reply.Bytes(RandomNumberGenerator.GetBytes(16));
        return new(reply.Terminate(), BinaryPrimitives.ReadUInt16LittleEndian(expected) & 16383,
            BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(2)) & 16383);
    }

    private byte[] Cookie(ulong timestamp, IPEndPoint remote)
    {
        Span<byte> input = stackalloc byte[14];
        BinaryPrimitives.WriteUInt64LittleEndian(input, timestamp);
        remote.Address.GetAddressBytes().CopyTo(input[8..]);
        BinaryPrimitives.WriteUInt16LittleEndian(input[12..], (ushort)remote.Port);
        return HMACSHA1.HashData(_secret, input);
    }

    private BitWriter Begin(MintServerSessionId id, byte type, byte version, byte count)
    {
        var writer = new BitWriter();
        writer.Write(2, id.Session); writer.Write(3, id.Client);
        writer.Bit(true); writer.Bit(false);
        writer.Write(8, 3); writer.Write(8, version); writer.Write(8, type); writer.Write(8, count);
        writer.U32(_profile.NetworkVersion ?? throw new InvalidDataException($"Profile {_profile.Id}: network version is unknown."));
        writer.Write(16, 0);
        return writer;
    }
}
