using System.Buffers.Binary;

namespace MintServer.NteProtocol.Wire;

/// <summary>
/// Unreal Engine <c>FCrc::MemCrc32</c> and 1.6.5 <c>ClientInventoryNotifyMessage</c> <c>ItemPayload</c> framing.
/// Header layout verified against 1.6.5 <c>HTGame.exe</c> <c>0x148a3d9f0</c>:
/// <c>uint8 version (3)</c>, <c>uint8 compressed (0=raw, 1=LZ4)</c>, <c>int32 bitCount</c>, <c>uint32 crc32</c>,
/// followed by raw bit-packed bytes where <c>crc32 == FCrc::MemCrc32(bytes, byteLen, (uint)bitCount)</c>.
/// </summary>
public static class InventoryPayloadCodec
{
    public const byte CurrentVersion = 3;
    public const byte CompressionNone = 0;
    public const int HeaderSize = 10;
    public const int MaxPayloadBytes = 65534;

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        const uint poly = 0xEDB88320u;
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? (c >> 1) ^ poly : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint MemCrc32(ReadOnlySpan<byte> data, uint crc = 0)
    {
        var c = ~crc;
        foreach (var b in data)
            c = (c >> 8) ^ CrcTable[(c ^ b) & 0xFF];
        return ~c;
    }

    public static byte[] EncodeUncompressed(BitBuffer bitBuffer)
    {
        if (bitBuffer.Length < 16 || bitBuffer.Length > 0x2000000)
            throw new InvalidDataException($"Inventory payload bit count {bitBuffer.Length} is out of range.");
        var byteLen = (bitBuffer.Length + 7) >> 3;
        var totalLen = HeaderSize + byteLen;
        if (totalLen > MaxPayloadBytes)
            throw new InvalidDataException($"Inventory payload size {totalLen} exceeds 1.6.5 wire limit {MaxPayloadBytes}.");

        var payload = new byte[totalLen];
        var body = payload.AsSpan(HeaderSize, byteLen);
        bitBuffer.Data.AsSpan(0, byteLen).CopyTo(body);
        var excessBits = byteLen * 8 - bitBuffer.Length;
        if (excessBits > 0)
            body[^1] &= (byte)((1 << (8 - excessBits)) - 1);

        var crc = MemCrc32(body, (uint)bitBuffer.Length);
        payload[0] = CurrentVersion;
        payload[1] = CompressionNone;
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(2, 4), bitBuffer.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(6, 4), crc);
        return payload;
    }

    public static BitBuffer DecodeUncompressed(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderSize || payload.Length > MaxPayloadBytes)
            throw new InvalidDataException($"Invalid inventory payload length {payload.Length}.");
        if (payload[0] != CurrentVersion)
            throw new InvalidDataException($"Unsupported inventory payload version {payload[0]}.");
        if (payload[1] != CompressionNone)
            throw new InvalidDataException($"Unsupported inventory payload compression {payload[1]}.");
        var bitCount = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(2, 4));
        if (bitCount < 16 || bitCount > 0x2000000)
            throw new InvalidDataException($"Invalid inventory payload bit count {bitCount}.");
        var expectedByteLen = (bitCount + 7) >> 3;
        var body = payload.Slice(HeaderSize);
        if (body.Length != expectedByteLen)
            throw new InvalidDataException($"Inventory payload byte length {body.Length} disagrees with bit count {bitCount}.");
        var expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(6, 4));
        var actualCrc = MemCrc32(body, (uint)bitCount);
        if (actualCrc != expectedCrc)
            throw new InvalidDataException($"Inventory payload CRC mismatch: expected 0x{expectedCrc:X8}, got 0x{actualCrc:X8}.");
        return new BitBuffer(body.ToArray(), bitCount);
    }
}
