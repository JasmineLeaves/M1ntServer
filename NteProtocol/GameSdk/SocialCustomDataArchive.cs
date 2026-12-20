using System.Buffers.Binary;
using System.Text;
using MintServer.NteProtocol.Wire;

namespace MintServer.NteProtocol.GameSdk;

public enum CustomDataType
{
    FriendList = 3,
    UserCache = 4,
}

public sealed record SocialUserSummary(
    long Uid,
    string Name,
    string AvatarId,
    string FrameId = "1",
    string BackgroundId = "1",
    string TitleId = "None",
    string Signature = "",
    int BirthMonth = 0,
    int BirthDay = 0,
    int Level = 1,
    int WorldLevel = 1,
    long LastTimeTicks = 0,
    int Platform = 2,
    bool IsOnline = false,
    string AccountLabel = "",
    bool IsAcceptFriend = true,
    IReadOnlyList<string>? MedalIds = null,
    IReadOnlyList<(int Key, long Value)>? RankDatas = null);

public sealed record SocialUserDetail(
    int WorldLevel = 1,
    int PlayDay = 1,
    int FigureNum = 0,
    int CharacterNum = 1,
    int AchievementNum = 0,
    int ForkNum = 0);

public sealed record SocialFriendEntry(
    EFriendState State,
    long Uid,
    string Remark,
    long TimestampSeconds,
    SocialUserSummary Summary);

/// <summary>
/// Encodes UHTLocalPlayer::OnCustomData FlatBuffers + raw LZ4 block payloads with trailing LE decoded length,
/// verified against 1.6.5 live captures (types 3 FriendList and 4 UserCache), FUserSummary::Serialize,
/// and the Gateway_ServerCustomMsgData (1112) framing ([FlatBuffer(type, dataLen)][raw payload]).
/// </summary>
public static class SocialCustomDataArchive
{
    public const uint UserSummaryVersion = 0x01352894U;
    public const int UserDetailVersion = 0x0134D8ED;
    public const long DefaultFriendTimestampSeconds = -62135596800L;
    public const int UserCacheMsgSingleRead = 0;
    public const int UserCacheMsgRecommendList = 2;
    public const int MaximumPayloadBytes = 900_000;

    private static readonly string[] DefaultMedals = ["None", "None", "None", "None"];
    private static readonly (int Key, long Value)[] DefaultRanks = [(1, 3_000_000L), (2, 0L)];

    public static byte[] BuildFriendList(long roleId, IReadOnlyList<SocialFriendEntry> entries)
    {
        var inner = BuildFlatBuffer(fb =>
        {
            var entryOffsets = new int[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var remarkOffset = fb.CreateString(entry.Remark);
                var cacheOffset = fb.CreateByteVector(BuildCacheBlob(entry.Summary, detail: null));
                entryOffsets[i] = fb.FinishTable(
                    5,
                    (0, FbField.I32((int)entry.State)),
                    (1, FbField.I64(entry.Uid)),
                    (2, FbField.Offset(remarkOffset)),
                    (3, FbField.I64(entry.TimestampSeconds)),
                    (4, FbField.Offset(cacheOffset)));
            }
            var vecOffset = fb.CreateOffsetVector(entryOffsets);
            return fb.FinishTable(
                3,
                (0, FbField.I64(roleId)),
                (2, FbField.Offset(vecOffset)));
        });

        var outer = BuildFlatBuffer(fb =>
        {
            var innerOffset = fb.CreateByteVector(inner);
            return fb.FinishTable(1, (0, FbField.Offset(innerOffset)));
        });
        EnsureBudget(outer, "FriendList");
        return outer;
    }

    public static byte[] BuildUserCacheSingle(long roleId, int readType, int result, SocialUserSummary summary,
        SocialUserDetail? detail = null)
    {
        var cacheBytes = BuildCacheBlob(summary, detail);
        var inner = BuildFlatBuffer(fb =>
        {
            var cacheOffset = fb.CreateByteVector(cacheBytes);
            var dataTable = fb.FinishTable(
                2,
                (0, FbField.I64(summary.Uid)),
                (1, FbField.Offset(cacheOffset)));
            return fb.FinishTable(
                4,
                (0, FbField.I64(roleId)),
                (1, FbField.I32(readType)),
                (2, FbField.I32(result)),
                (3, FbField.Offset(dataTable)));
        });

        var outer = BuildFlatBuffer(fb =>
        {
            var innerOffset = fb.CreateByteVector(inner);
            return fb.FinishTable(2, (1, FbField.Offset(innerOffset)));
        });
        EnsureBudget(outer, "UserCacheSingle");
        return outer;
    }

    public static byte[] BuildUserCacheRecommend(long roleId, IReadOnlyList<SocialUserSummary> list)
    {
        var inner = BuildFlatBuffer(fb =>
        {
            var entryOffsets = new int[list.Count];
            for (var i = 0; i < list.Count; i++)
            {
                var summary = list[i];
                var cacheOffset = fb.CreateByteVector(BuildCacheBlob(summary, detail: null));
                entryOffsets[i] = fb.FinishTable(
                    2,
                    (0, FbField.I64(summary.Uid)),
                    (1, FbField.Offset(cacheOffset)));
            }
            var vecOffset = fb.CreateOffsetVector(entryOffsets);
            return fb.FinishTable(
                2,
                (0, FbField.I64(roleId)),
                (1, FbField.Offset(vecOffset)));
        });

        var outer = BuildFlatBuffer(fb =>
        {
            var innerOffset = fb.CreateByteVector(inner);
            return fb.FinishTable(
                2,
                (0, FbField.I32(UserCacheMsgRecommendList)),
                (1, FbField.Offset(innerOffset)));
        });
        EnsureBudget(outer, "UserCacheRecommend");
        return outer;
    }

    public static byte[] BuildCacheBlob(SocialUserSummary summary, SocialUserDetail? detail)
    {
        var summaryLz4 = CompressRawLz4Literals(SerializeUserSummary(summary));
        var detailLz4 = detail == null ? null : CompressRawLz4Literals(SerializeUserDetail(detail));
        return BuildFlatBuffer(fb =>
        {
            var sumOffset = fb.CreateByteVector(summaryLz4);
            if (detailLz4 == null)
                return fb.FinishTable(1, (0, FbField.Offset(sumOffset)));
            var detOffset = fb.CreateByteVector(detailLz4);
            return fb.FinishTable(2, (0, FbField.Offset(sumOffset)), (1, FbField.Offset(detOffset)));
        });
    }

    public static byte[] SerializeUserSummary(SocialUserSummary summary)
    {
        return SocialAndGachaWire.BuildBytes(ms =>
        {
            WriteUInt32(ms, UserSummaryVersion);
            SocialAndGachaWire.WriteInt64(ms, summary.Uid);
            WriteFString(ms, ""); // +0x10 PS field 0
            WriteFString(ms, ""); // +0x20 PS field 1
            WriteFString(ms, ""); // +0x30 PS field 2
            SocialAndGachaWire.WriteInt32(ms, 1); // +0x40 valid bool
            WriteFString(ms, summary.Name); // +0x48
            WriteFString(ms, summary.AvatarId); // +0x68 FName
            WriteFString(ms, string.IsNullOrEmpty(summary.FrameId) ? "1" : summary.FrameId); // +0x70 FName
            WriteFString(ms, string.IsNullOrEmpty(summary.BackgroundId) ? "1" : summary.BackgroundId); // +0x78 FName
            WriteFString(ms, string.IsNullOrEmpty(summary.TitleId) ? "None" : summary.TitleId); // +0x80 FName
            SocialAndGachaWire.WriteInt64(ms, 0); // +0x88 title custom value
            SocialAndGachaWire.WriteInt32(ms, -1); // +0x90 title blueprint index
            WriteFString(ms, summary.Signature); // +0x98
            SocialAndGachaWire.WriteInt32(ms, summary.BirthMonth); // +0xb8
            SocialAndGachaWire.WriteInt32(ms, summary.BirthDay); // +0xbc
            SocialAndGachaWire.WriteInt32(ms, Math.Max(1, summary.Level)); // +0xc0
            SocialAndGachaWire.WriteInt32(ms, Math.Max(1, summary.WorldLevel)); // +0xc4
            var ticks = summary.LastTimeTicks != 0 ? summary.LastTimeTicks : DateTime.UtcNow.Ticks;
            SocialAndGachaWire.WriteInt64(ms, ticks); // +0xc8
            SocialAndGachaWire.WriteInt32(ms, summary.Platform); // +0xd0
            SocialAndGachaWire.WriteInt32(ms, summary.IsOnline ? 1 : 0); // +0xd4
            WriteFString(ms, ""); // +0x58 NameUniqueId
            WriteFString(ms, ""); // +0xa8 SignUniqueId
            WriteFString(ms, string.IsNullOrEmpty(summary.AccountLabel) ? $"1_{summary.Uid}" : summary.AccountLabel); // +0xd8
            SocialAndGachaWire.WriteInt32(ms, summary.IsAcceptFriend ? 1 : 0); // +0xe8

            var medals = summary.MedalIds ?? DefaultMedals;
            SocialAndGachaWire.WriteInt32(ms, medals.Count); // +0xf0
            foreach (var medal in medals) WriteFString(ms, string.IsNullOrEmpty(medal) ? "None" : medal);

            var ranks = summary.RankDatas ?? DefaultRanks;
            SocialAndGachaWire.WriteInt32(ms, ranks.Count); // +0x100
            foreach (var (key, value) in ranks)
            {
                SocialAndGachaWire.WriteInt32(ms, key);
                SocialAndGachaWire.WriteInt64(ms, value);
            }

            SocialAndGachaWire.WriteInt32(ms, 0); // +0x150 UnlockMedalRecords count
        });
    }

    public static byte[] SerializeUserDetail(SocialUserDetail detail)
    {
        return SocialAndGachaWire.BuildBytes(ms =>
        {
            WriteTagInt32(ms, "Version", UserDetailVersion);
            WriteTagInt32(ms, "WorldLevel", Math.Max(1, detail.WorldLevel));
            WriteTagInt32(ms, "PlayDay", Math.Max(0, detail.PlayDay));
            WriteTagInt32(ms, "FigureNum", Math.Max(0, detail.FigureNum));
            WriteTagInt32(ms, "CharacterNum", Math.Max(0, detail.CharacterNum));
            WriteTagInt32(ms, "AchievementNum", Math.Max(0, detail.AchievementNum));
            WriteTagInt32(ms, "ForkNum", Math.Max(0, detail.ForkNum));
            WriteTagEmptyArray(ms, "EstateList", "StrProperty");
            WriteTagInt32(ms, "TetrisGameScore", 0);
            WriteTagName(ms, "CurrentRacingSeasonID", "None");
            WriteTagName(ms, "CurrentRacingSeasonTier", "None");
            WriteTagInt32(ms, "CurrentRacingSeasonScore", 0);
            WriteTagName(ms, "RacingSeasonAlwaysUseVehicleID", "None");
            WriteTagFloat(ms, "RacingSeasonMileage", 0F);
            WriteTagFloat(ms, "RacingSeasonBestTime", 0F);
            WriteFString(ms, "None");
        });
    }

    /// <summary>Zero-dependency LZ4 block literal encoding followed by the 4-byte LE uncompressed length.</summary>
    public static byte[] CompressRawLz4Literals(ReadOnlySpan<byte> source)
    {
        if (source.Length == 0) return [];
        using var ms = new MemoryStream(source.Length + 20);
        var token = (byte)(Math.Min(source.Length, 15) << 4);
        ms.WriteByte(token);
        if (source.Length >= 15)
        {
            var remaining = source.Length - 15;
            while (remaining >= 255)
            {
                ms.WriteByte(255);
                remaining -= 255;
            }
            ms.WriteByte((byte)remaining);
        }
        ms.Write(source);
        Span<byte> lengthTrailer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthTrailer, source.Length);
        ms.Write(lengthTrailer);
        return ms.ToArray();
    }

    /// <summary>Decodes an LZ4 block carrying a trailing 4-byte LE uncompressed length.</summary>
    public static byte[] DecompressLz4WithLength(ReadOnlySpan<byte> source, int maxOutputBytes = MaximumPayloadBytes)
    {
        if (source.Length < 4) throw new InvalidDataException("Truncated LZ4 length trailer.");
        var expectedLength = BinaryPrimitives.ReadInt32LittleEndian(source[^4..]);
        if (expectedLength < 0 || expectedLength > maxOutputBytes)
            throw new InvalidDataException($"Invalid LZ4 uncompressed length {expectedLength}.");
        var decoded = DecompressRawLz4(source[..^4], maxOutputBytes);
        if (decoded.Length != expectedLength)
            throw new InvalidDataException($"LZ4 uncompressed length mismatch: expected {expectedLength}, got {decoded.Length}.");
        return decoded;
    }

    /// <summary>Decodes a raw headerless LZ4 block for protocol verification and round-trip tests.</summary>
    public static byte[] DecompressRawLz4(ReadOnlySpan<byte> source, int maxOutputBytes = MaximumPayloadBytes)
    {
        var output = new List<byte>(Math.Min(source.Length * 2, maxOutputBytes));
        var i = 0;
        while (i < source.Length)
        {
            var token = source[i++];
            var literalLength = token >> 4;
            if (literalLength == 15)
            {
                while (i < source.Length)
                {
                    var b = source[i++];
                    literalLength += b;
                    if (b != 255) break;
                }
            }
            if (literalLength < 0 || literalLength > source.Length - i || output.Count > maxOutputBytes - literalLength)
                throw new InvalidDataException("Invalid raw LZ4 literal run.");
            for (var k = 0; k < literalLength; k++) output.Add(source[i++]);
            if (i >= source.Length) break;
            if (i + 2 > source.Length) throw new InvalidDataException("Truncated raw LZ4 match offset.");
            var offset = source[i] | (source[i + 1] << 8);
            i += 2;
            if (offset == 0 || offset > output.Count) throw new InvalidDataException("Invalid raw LZ4 match offset.");
            var matchLength = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                while (i < source.Length)
                {
                    var b = source[i++];
                    matchLength += b;
                    if (b != 255) break;
                }
            }
            if (output.Count > maxOutputBytes - matchLength)
                throw new InvalidDataException("Raw LZ4 output exceeds budget.");
            for (var k = 0; k < matchLength; k++) output.Add(output[^offset]);
        }
        return [.. output];
    }

    /// <summary>
    /// Wraps an OnCustomData payload for Gateway_ServerCustomMsgData (1112):
    /// FlatBuffer header (slot 0 = dataType, slot 1 = payload byte length) followed immediately by the raw payload.
    /// </summary>
    public static byte[] WrapCustomDataEnvelope(CustomDataType dataType, byte[] payload)
    {
        if (payload.Length == 0)
            throw new InvalidDataException("CustomData payload cannot be empty.");
        var header = FlatTable.Build((int)dataType, payload.Length);
        var frame = new byte[header.Length + payload.Length];
        header.CopyTo(frame, 0);
        payload.CopyTo(frame, header.Length);
        return frame;
    }

    private static void EnsureBudget(byte[] payload, string label)
    {
        if (payload.Length > MaximumPayloadBytes)
            throw new InvalidDataException($"{label} payload exceeds the bounded GameSDK frame budget.");
    }

    private static void WriteUInt32(MemoryStream ms, uint value) =>
        SocialAndGachaWire.WriteInt32(ms, unchecked((int)value));

    private static void WriteFString(MemoryStream ms, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            SocialAndGachaWire.WriteInt32(ms, 0);
            return;
        }
        if (value.All(ch => ch <= 0x7F))
        {
            var ascii = Encoding.ASCII.GetBytes(value);
            SocialAndGachaWire.WriteInt32(ms, ascii.Length + 1);
            ms.Write(ascii);
            ms.WriteByte(0);
            return;
        }
        var utf16 = Encoding.Unicode.GetBytes(value);
        SocialAndGachaWire.WriteInt32(ms, -(value.Length + 1));
        ms.Write(utf16);
        ms.WriteByte(0);
        ms.WriteByte(0);
    }

    private static void WriteTagHeader(MemoryStream ms, string name, string type, int size)
    {
        WriteFString(ms, name);
        WriteFString(ms, type);
        SocialAndGachaWire.WriteInt32(ms, 0); // UE5.4+ NumTypeNodes = 0
        SocialAndGachaWire.WriteInt32(ms, size);
        ms.WriteByte(0); // EPropertyTagFlags::None
    }

    private static void WriteTagInt32(MemoryStream ms, string name, int value)
    {
        WriteTagHeader(ms, name, "IntProperty", 4);
        SocialAndGachaWire.WriteInt32(ms, value);
    }

    private static void WriteTagFloat(MemoryStream ms, string name, float value)
    {
        WriteTagHeader(ms, name, "FloatProperty", 4);
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buf, value);
        ms.Write(buf);
    }

    private static void WriteTagName(MemoryStream ms, string name, string value)
    {
        var payload = SocialAndGachaWire.BuildBytes(p => WriteFString(p, value));
        WriteTagHeader(ms, name, "NameProperty", payload.Length);
        ms.Write(payload);
    }

    private static void WriteTagEmptyArray(MemoryStream ms, string name, string innerType)
    {
        WriteFString(ms, name);
        WriteFString(ms, "ArrayProperty");
        SocialAndGachaWire.WriteInt32(ms, 1); // 1 type node
        WriteFString(ms, innerType);
        SocialAndGachaWire.WriteInt32(ms, 0); // inner type has 0 type nodes
        SocialAndGachaWire.WriteInt32(ms, 4); // size = count int32
        ms.WriteByte(0); // flags
        SocialAndGachaWire.WriteInt32(ms, 0); // 0 elements
    }

    private static byte[] BuildFlatBuffer(Func<FbBuilder, int> buildRoot)
    {
        var builder = new FbBuilder();
        var root = buildRoot(builder);
        return builder.Finish(root);
    }

    private readonly struct FbField
    {
        public readonly byte Kind; // 1=u8, 4=i32, 8=i64, 9=offset
        public readonly long Value;
        private FbField(byte kind, long value) { Kind = kind; Value = value; }
        public static FbField U8(byte v) => new(1, v);
        public static FbField I32(int v) => new(4, v);
        public static FbField I64(long v) => new(8, v);
        public static FbField Offset(int off) => new(9, off);
        public int Size => Kind == 9 ? 4 : Kind;
    }

    /// <summary>Minimal bottom-up FlatBuffers builder matching standard flatc layout.</summary>
    private sealed class FbBuilder
    {
        private readonly List<byte> _buf = new(256);

        private int Offset => _buf.Count;

        private void Prep(int align, int additionalBytes)
        {
            var pad = (~(_buf.Count + additionalBytes) + 1) & (align - 1);
            for (var i = 0; i < pad; i++) _buf.Add(0);
        }

        private void PutByte(byte v) => _buf.Add(v);
        // Multi-byte integers are written MSB-first because Finish() reverses _buf into standard little-endian order.
        private void PutU16(ushort v) { _buf.Add((byte)(v >> 8)); _buf.Add((byte)v); }
        private void PutI32(int v)
        {
            var u = unchecked((uint)v);
            _buf.Add((byte)(u >> 24)); _buf.Add((byte)(u >> 16)); _buf.Add((byte)(u >> 8)); _buf.Add((byte)u);
        }
        private void PutI64(long v)
        {
            var u = unchecked((ulong)v);
            for (var i = 7; i >= 0; i--) _buf.Add((byte)(u >> (i * 8)));
        }

        // Write reversed (standard FlatBuffers grows downward toward index 0).
        public int CreateByteVector(ReadOnlySpan<byte> data)
        {
            Prep(4, data.Length + 4);
            for (var i = data.Length - 1; i >= 0; i--) PutByte(data[i]);
            PutI32(data.Length);
            return Offset;
        }

        // Standard FlatBuffers string: UTF-8 payload followed by a trailing '\0' outside the declared length.
        public int CreateString(string? value)
        {
            var utf8 = string.IsNullOrEmpty(value) ? [] : Encoding.UTF8.GetBytes(value);
            Prep(4, utf8.Length + 5);
            PutByte(0);
            for (var i = utf8.Length - 1; i >= 0; i--) PutByte(utf8[i]);
            PutI32(utf8.Length);
            return Offset;
        }

        public int CreateOffsetVector(ReadOnlySpan<int> offsets)
        {
            Prep(4, offsets.Length * 4 + 4);
            for (var i = offsets.Length - 1; i >= 0; i--)
            {
                Prep(4, 0);
                PutI32(Offset - offsets[i] + 4);
            }
            PutI32(offsets.Length);
            return Offset;
        }

        public int FinishTable(int slotCount, params (int Slot, FbField Field)[] fields)
        {
            var vtable = new ushort[slotCount];
            var start = Offset;
            for (var i = fields.Length - 1; i >= 0; i--)
            {
                var (slot, field) = fields[i];
                Prep(field.Size, 0);
                switch (field.Kind)
                {
                    case 1: PutByte((byte)field.Value); break;
                    case 4: PutI32((int)field.Value); break;
                    case 8: PutI64(field.Value); break;
                    case 9: PutI32(Offset - (int)field.Value + 4); break;
                }
                vtable[slot] = checked((ushort)(Offset - start));
            }
            Prep(4, 0);
            var tableStart = Offset + 4;
            PutI32(0); // patched below after writing vtable
            var objSize = checked((ushort)(tableStart - start));
            var vtableBytes = 4 + slotCount * 2;
            Prep(2, vtableBytes);
            for (var s = slotCount - 1; s >= 0; s--)
            {
                if (vtable[s] == 0) PutU16(0);
                else PutU16(checked((ushort)(objSize - vtable[s])));
            }
            PutU16(objSize);
            PutU16(checked((ushort)vtableBytes));
            var vtableStart = Offset;
            var soff = unchecked((uint)(vtableStart - tableStart));
            var patchPos = tableStart - 4;
            _buf[patchPos] = (byte)(soff >> 24);
            _buf[patchPos + 1] = (byte)(soff >> 16);
            _buf[patchPos + 2] = (byte)(soff >> 8);
            _buf[patchPos + 3] = (byte)soff;
            return tableStart;
        }

        public byte[] Finish(int rootTableOffset)
        {
            Prep(8, 4);
            var rel = Offset - rootTableOffset + 4;
            PutI32(rel);
            var arr = new byte[_buf.Count];
            for (var i = 0; i < _buf.Count; i++) arr[i] = _buf[_buf.Count - 1 - i];
            return arr;
        }
    }
}
