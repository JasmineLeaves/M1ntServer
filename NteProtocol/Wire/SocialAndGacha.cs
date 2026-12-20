using System.Buffers.Binary;
using System.Text;

namespace MintServer.NteProtocol.Wire;

public enum ParameterWrapperType : byte
{
    None = 0,
    Bool = 1,
    AnsiChar = 2,
    WideChar = 3,
    Int8 = 4,
    Int16 = 5,
    Int32 = 6,
    Int64 = 7,
    UInt8 = 8,
    UInt16 = 9,
    UInt32 = 10,
    UInt64 = 11,
    Float = 12,
    Double = 13,
    String = 14,
    Name = 15,
    Text = 16,
    Enum = 31,
    Nullptr = 32,
    AnsiString = 33,
    WideString = 34,
    Object = 35,
    Array = 36,
    ObjectArray = 37,
    Custom = 38,
}

public enum GashaponMsgCToS : int
{
    Raffle = 0,
    Recycle = 1,
    OpenMainUiOver = 2,
}

public enum GashaponMsgSToC : int
{
    SynRaffleResult = 0,
    SynConfirmSwitch = 1,
    ActiveGashaponMessage = 2,
    SynRaffleFailedResult = 3,
}

public enum GashaponLotteryMsgCTS : byte
{
    LotteryReq = 0,
    LotteryRecordPageInfoReq = 1,
    LotteryRecordReq = 2,
    LotteryRecordSkipAnim = 3,
}

public enum GashaponLotteryMsgSTC : byte
{
    LotteryRec = 0,
    LotteryRecordPageInfoRec = 1,
    LotteryRecordRec = 2,
}

public enum MonopolyRpcMsgCToS : byte
{
    PreRollDiceRequest = 0,
    RollDiceRequest = 1,
    ValidationDiceRequest = 2,
    NextRoundRequest = 3,
    MonopolyEndRequest = 4,
    LotteryRecordRequest = 5,
    LotteryPageInfoRequest = 6,
    SendChooseSsrRequest = 7,
    SaveActivityRecordRequest = 8,
    ClearActivityRecordRequest = 9,
    RefreshPoolRedPointRequest = 10,
    CloseActivityRecordRequest = 11,
    SetCurDiceSkinRequest = 12,
}

public enum MonopolyRpcMsgSToC : byte
{
    PreRollDiceResponse = 0,
    RollDiceResponse = 1,
    RewardResultResponse = 2,
    ValidationDiceResponse = 3,
    DiceRecordResponse = 4,
    NextRoundResponse = 5,
    LotteryRecordResponse = 6,
    LotteryPageInfoResponse = 7,
    SendChooseSsrResponse = 8,
    CloseActivityRecordResponse = 9,
    RollDiceFailedResponse = 10,
    UpdateGiftData = 11,
    UnlockDiceSkinResponse = 12,
    SetCurDiceSkinResponse = 13,
}

public enum EFriendState : byte
{
    Stranger = 0,
    Apply = 1,
    BeApply = 2,
    Reject = 3,
    Friend = 4,
    Delete = 5,
    Blacklist = 6,
    InBlacklist = 7,
    RecentContacts = 8,
    PlayStation = 9,
    PlayStationBlacklist = 10,
    Recommend = 11,
}

/// <summary>Client-to-server Server_Friend_RPC message types verified on 1.6.5 live captures.</summary>
public static class ServerFriendRpcType
{
    public const int RefreshList = 51;
    public const int SendRequest = 52;
    public const int ReplyRequest = 53;
    public const int RemoveFriend = 54;
    public const int RecommendList = 59;
}

/// <summary>Server-to-client Client_Friend_RPC message types verified on 1.6.5 captures and client switch 0x81e38f0.</summary>
public static class ClientFriendRpcType
{
    public const int RefreshDelegate = 46;
    public const int RequestReply = 48;
    public const int RemoveResult = 49;
    public const int RemarkUpdate = 50;
    public const int OnlineState = 51;
    public const int RecommendRefresh = 54;
}

/// <summary>Client-to-server Server_UserCache_RPC message types verified on 1.6.5 live captures.</summary>
public static class ServerUserCacheRpcType
{
    public const int ReadData = 72;
    public const int ReadTypeDetail = 100;
    public const int ReadTypeIncomingRequest = 103;
}

public enum EditPlayerInfoCToS : int
{
    QueryCurAvatarInfo = 0,
    SetCurAvatarInfo = 1,
    SetCurAvatarFrameInfo = 2,
    SetCurPlayerInfoShow = 3,
    EditPlayerInfoSign = 4,
    EditPlayerInfoBirthday = 5,
    UpdateAvartaFrameUnlockInfo = 6,
    ChangeBirthDayShow = 7,
    SetLetterSetting = 8,
    ChangeRoleInfoShow = 9,
    SetShowInfoSetting = 10,
    SetFriendSetting = 11,
    SetBirthdaySetting = 12,
    SetHouseSetting = 13,
    SetVehicleSetting = 14,
    SetShowPlayerListSetting = 15,
    QueryCurBusinessCardInfo = 16,
    SetCurBusinessCardInfo = 17,
    QueryCurMedalInfo = 18,
    SetCurMedalInfo = 19,
    SetCurTitleSystemInfo = 20,
    QueryCurTitleSystemInfo = 21,
    ClearCurTitleSystemInfo = 22,
    GMSetBirthday = 23,
}

public enum EditPlayerInfoSToC : int
{
    SynAllAvatarInfo = 0,
    UpdateCurAvatarInfo = 1,
    UpdateCurAvatarFrameInfo = 2,
    UpdatePlayerInfoShow = 3,
    UpdateAvartaUnlockInfo = 4,
    UpdateAvartaFrameUnlockInfo = 5,
    UpdatePlayerInfoSign = 6,
    UpdatePlayerInfoBirthday = 7,
    UpdateBirthDayShow = 8,
    UpdateRoleInfoShow = 9,
    UpdatePlayerName = 10,
    SynAllBusinessCardInfo = 11,
    UpdateCurBusinessInfo = 12,
    SynAllMedalInfo = 13,
    SynDisplayRealEstate = 14,
    SynAllTitleSystemInfo = 15,
    UpdateCurTitleSystemInfo = 16,
    SynMedalIds = 17,
}

public enum AppearanceMsgCToS : byte
{
    BuyReq = 0,
    EquipReq = 1,
    EquipDyeReq = 2,
    EquipFashionMask = 3,
    FashionAlternateReq = 4,
    FashionAlternateExcludeReq = 5,
    EquipDecorationReq = 6,
    RandomDecorationEmojiReq = 7,
    GunSkinEquipReq = 8,
}

public enum AppearanceMsgSToC : byte
{
    BuyRsp = 0,
    EquipRsp = 1,
    UnlockFashionDye = 2,
    UnlockDecorationRsp = 3,
    UnlockAppearanceLikeRsp = 4,
    GunSkinEquipSync = 5,
}

public sealed record ParameterWrapperEntry(ParameterWrapperType Type, string? CustomTypeName, byte[] BinaryData);

public sealed record HottaRpcEnvelope(IReadOnlyList<ParameterWrapperEntry> Parameters, int MessageType);

public sealed record GashaponLotteryRecordWire(
    string ItemId,
    int DiceNum,
    sbyte GashaponType,
    long Time,
    string LotteryId,
    bool SaveGame);

/// <summary>Shared codecs for FParameterWrapperArray, FHottaRpcMessage, FText, Gacha/Monopoly, and Chat/Emoji RPCs.</summary>
public static class SocialAndGachaWire
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(false, false, true);

    private const int MaximumWrapperCount = 1024;
    private const int MaximumBinaryDataBytes = 1024 * 1024;

    private static bool HasCustomTypeName(ParameterWrapperType type) =>
        type is ParameterWrapperType.Array or ParameterWrapperType.ObjectArray or ParameterWrapperType.Custom;

    private static ParameterWrapperEntry ReadWrapperItem(BitReader reader)
    {
        // Verified against 1.5.14 (0x6bdc130) and 1.6.5 (0x6c10180) FParameterWrapper::NetSerialize:
        // uint8 ParamType; optional FName when ParamType in {36, 37, 38};
        // ParamType == 35 -> PackedGuid; ParamType == 37 -> uint32 count + PackedGuids;
        // else uint32-length TArray<uint8> BinaryData.
        var type = (ParameterWrapperType)reader.Read(8);
        string? customName = HasCustomTypeName(type) ? reader.Name().Text : null;
        byte[] data;
        if (type == ParameterWrapperType.Object)
        {
            data = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, reader.Packed());
        }
        else if (type == ParameterWrapperType.ObjectArray)
        {
            var objectCount = reader.U32();
            if (objectCount > MaximumWrapperCount)
                throw new InvalidDataException($"ParameterWrapper object array count {objectCount} out of range.");
            data = new byte[checked(4 + (int)objectCount * 4)];
            BinaryPrimitives.WriteUInt32LittleEndian(data, objectCount);
            for (var j = 0; j < (int)objectCount; j++)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4 + j * 4, 4), reader.Packed());
        }
        else
        {
            var len = unchecked((int)reader.U32());
            if (len < 0 || len > MaximumBinaryDataBytes)
                throw new InvalidDataException($"ParameterWrapper binary data length {len} out of range.");
            data = len == 0 ? [] : reader.Bytes(len);
        }
        return new(type, customName, data);
    }

    private static void WriteWrapperItem(BitWriter writer, ParameterWrapperEntry item)
    {
        writer.Write(8, (ulong)item.Type);
        if (HasCustomTypeName(item.Type))
            writer.Name(string.IsNullOrEmpty(item.CustomTypeName) ? new(0, null) : UnrealName.Custom(item.CustomTypeName));
        if (item.Type == ParameterWrapperType.Object)
        {
            if (item.BinaryData.Length != 4)
                throw new InvalidDataException("Object ParameterWrapper requires a 4-byte NetGUID.");
            writer.Packed(BinaryPrimitives.ReadUInt32LittleEndian(item.BinaryData));
        }
        else if (item.Type == ParameterWrapperType.ObjectArray)
        {
            if (item.BinaryData.Length < 4)
                throw new InvalidDataException("ObjectArray ParameterWrapper is truncated.");
            var objectCount = BinaryPrimitives.ReadUInt32LittleEndian(item.BinaryData);
            if (objectCount > MaximumWrapperCount || item.BinaryData.Length != checked(4 + (int)objectCount * 4))
                throw new InvalidDataException("ObjectArray ParameterWrapper length mismatch.");
            writer.U32(objectCount);
            for (var j = 0; j < (int)objectCount; j++)
                writer.Packed(BinaryPrimitives.ReadUInt32LittleEndian(item.BinaryData.AsSpan(4 + j * 4, 4)));
        }
        else
        {
            writer.U32(checked((uint)item.BinaryData.Length));
            writer.Bytes(item.BinaryData);
        }
    }

    public static IReadOnlyList<ParameterWrapperEntry> ReadWrapperArray(BitReader reader, int maxCount = 32)
    {
        if (!reader.Bit()) return [];
        if (maxCount is < 0 or > MaximumWrapperCount) maxCount = MaximumWrapperCount;
        // Verified against 1.5.14 (0x6bdc7c0..0x6bdc8f6) and 1.6.5 (0x6c10810..0x6c10946)
        // FParameterWrapperArray::NetSerialize: uint32 count (max 0x400), no ReadParameterIndex.
        var count = reader.U32();
        if (count > (uint)maxCount) throw new InvalidDataException($"ParameterWrapperArray exceeds {maxCount} items.");
        var items = new ParameterWrapperEntry[checked((int)count)];
        for (var i = 0; i < items.Length; i++)
            items[i] = ReadWrapperItem(reader);
        return items;
    }

    public static void WriteWrapperArray(BitWriter writer, IReadOnlyList<ParameterWrapperEntry> items,
        bool includePresence = true)
    {
        if (items.Count > MaximumWrapperCount)
            throw new InvalidDataException($"ParameterWrapperArray exceeds {MaximumWrapperCount} items.");
        if (includePresence) writer.Bit(true);
        writer.U32(checked((uint)items.Count));
        foreach (var item in items)
            WriteWrapperItem(writer, item);
    }

    public static HottaRpcEnvelope ReadHottaRpcMessage(BitReader reader, int maxCount = 32)
    {
        // 1.6.5 struct_ops: HottaRpcMessage has capabilities 0x2004 (no WithNetSerializer),
        // inheriting ParameterWrappers (TArray<FParameterWrapper>) + ReadParameterIndex (int32), then Type (int32).
        if (!reader.Bit()) return new([], 0);
        if (maxCount is < 0 or > MaximumWrapperCount) maxCount = MaximumWrapperCount;
        var count = checked((int)reader.Read(16));
        if (count > maxCount) throw new InvalidDataException($"HottaRpcMessage exceeds {maxCount} items.");
        var items = new ParameterWrapperEntry[count];
        for (var i = 0; i < count; i++)
            items[i] = ReadWrapperItem(reader);
        _ = reader.U32(); // ReadParameterIndex
        var type = unchecked((int)reader.U32());
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in FHottaRpcMessage.");
        return new(items, type);
    }

    public static void WriteHottaRpcMessage(BitWriter writer, HottaRpcEnvelope message)
    {
        if (message.Parameters.Count > MaximumWrapperCount)
            throw new InvalidDataException($"HottaRpcMessage exceeds {MaximumWrapperCount} items.");
        writer.Bit(true);
        writer.Write(16, checked((ushort)message.Parameters.Count));
        foreach (var item in message.Parameters)
            WriteWrapperItem(writer, item);
        writer.U32(0); // ReadParameterIndex
        writer.U32(unchecked((uint)message.MessageType));
    }

    public static ParameterWrapperEntry WrapBool(bool value) =>
        new(ParameterWrapperType.Bool, null, BuildBytes(ms => WriteInt32(ms, value ? 1 : 0)));

    public static ParameterWrapperEntry WrapInt32(int value) =>
        new(ParameterWrapperType.Int32, null, BuildBytes(ms => WriteInt32(ms, value)));

    public static ParameterWrapperEntry WrapInt64(long value) =>
        new(ParameterWrapperType.Int64, null, BuildBytes(ms => WriteInt64(ms, value)));

    public static ParameterWrapperEntry WrapUInt64(ulong value) =>
        new(ParameterWrapperType.UInt64, null, BuildBytes(ms => WriteInt64(ms, unchecked((long)value))));

    public static ParameterWrapperEntry WrapEnum(int value) =>
        new(ParameterWrapperType.Enum, null, BuildBytes(ms => WriteInt32(ms, value)));

    public static ParameterWrapperEntry WrapString(string value) =>
        new(ParameterWrapperType.String, null, BuildBytes(ms => WriteArchiveString(ms, value)));

    public static ParameterWrapperEntry WrapName(string value) =>
        new(ParameterWrapperType.Name, null, BuildBytes(ms => WriteArchiveString(ms, value)));

    public static ParameterWrapperEntry WrapNameArray(IReadOnlyList<string> values) =>
        new(ParameterWrapperType.Array, "FName", BuildBytes(ms =>
        {
            WriteInt32(ms, values.Count);
            foreach (var v in values) WriteArchiveString(ms, v);
        }));

    public static ParameterWrapperEntry WrapGashaponRecordArray(IReadOnlyList<GashaponLotteryRecordWire> records) =>
        new(ParameterWrapperType.Array, "FGashaponLotteryRecordData", BuildBytes(ms =>
        {
            WriteInt32(ms, records.Count);
            foreach (var rec in records)
            {
                WriteArchiveString(ms, rec.ItemId);
                WriteInt32(ms, rec.DiceNum);
                ms.WriteByte(unchecked((byte)rec.GashaponType));
                WriteInt64(ms, rec.Time);
                WriteArchiveString(ms, rec.LotteryId);
                ms.WriteByte(rec.SaveGame ? (byte)1 : (byte)0);
            }
        }));

    public static bool UnwrapBool(ParameterWrapperEntry entry)
    {
        if (entry.Type != ParameterWrapperType.Bool)
            throw new InvalidDataException($"Expected Bool wrapper, got {entry.Type}.");
        return entry.BinaryData.Length switch
        {
            1 => entry.BinaryData[0] != 0,
            4 => BinaryPrimitives.ReadInt32LittleEndian(entry.BinaryData) != 0,
            _ => throw new InvalidDataException("Invalid Bool payload size.")
        };
    }

    public static int UnwrapInt32(ParameterWrapperEntry entry)
    {
        if (entry.Type is not (ParameterWrapperType.Int32 or ParameterWrapperType.UInt32 or ParameterWrapperType.Enum)
            || entry.BinaryData.Length != 4)
            throw new InvalidDataException($"Expected Int32 wrapper, got {entry.Type}.");
        return BinaryPrimitives.ReadInt32LittleEndian(entry.BinaryData);
    }

    public static long UnwrapInt64(ParameterWrapperEntry entry)
    {
        return (entry.Type, entry.BinaryData.Length) switch
        {
            (ParameterWrapperType.Int32, 4) => BinaryPrimitives.ReadInt32LittleEndian(entry.BinaryData),
            (ParameterWrapperType.Int64, 8) => BinaryPrimitives.ReadInt64LittleEndian(entry.BinaryData),
            (ParameterWrapperType.UInt32, 4) => BinaryPrimitives.ReadUInt32LittleEndian(entry.BinaryData),
            (ParameterWrapperType.UInt64, 8) => checked((long)BinaryPrimitives.ReadUInt64LittleEndian(entry.BinaryData)),
            _ => throw new InvalidDataException($"Invalid integer wrapper: {entry.Type}.")
        };
    }

    public static string UnwrapNameOrString(ParameterWrapperEntry entry)
    {
        if (entry.Type is not (ParameterWrapperType.Name or ParameterWrapperType.String))
            throw new InvalidDataException($"Expected Name/String wrapper, got {entry.Type}.");
        var pos = 0;
        var value = ReadArchiveString(entry.BinaryData, ref pos);
        if (pos != entry.BinaryData.Length) throw new InvalidDataException("Trailing bytes in Name/String wrapper.");
        return value;
    }

    public static IReadOnlyList<(string ItemId, long Quantity)> UnwrapCycleItems(ParameterWrapperEntry entry)
    {
        if (entry.Type != ParameterWrapperType.Array)
            throw new InvalidDataException($"Expected Array wrapper for recycle items, got {entry.Type}.");
        var span = entry.BinaryData;
        var pos = 0;
        var count = ReadInt32(span, ref pos);
        if (count is < 0 or > 256) throw new InvalidDataException("Invalid recycle item count.");
        var result = new List<(string ItemId, long Quantity)>(count);
        for (var i = 0; i < count; i++)
        {
            string? itemId = null;
            long? num = null;
            while (true)
            {
                var propName = ReadArchiveString(span, ref pos);
                if (propName == "None") break;
                var propType = ReadArchiveString(span, ref pos);
                var propSize = ReadInt32(span, ref pos);
                _ = ReadInt32(span, ref pos); // ArrayIndex
                SkipPropertyTagMeta(span, ref pos, propType);
                if (pos >= span.Length) throw new InvalidDataException("Truncated recycle property tag.");
                if (span[pos++] != 0) pos += 16;
                if (propSize < 0 || propSize > span.Length - pos)
                    throw new InvalidDataException("Invalid recycle property size.");
                var end = pos + propSize;
                if (propName == "CycleItemID")
                {
                    if (itemId != null || propType != "NameProperty") throw new InvalidDataException("Invalid recycle item ID.");
                    itemId = ReadArchiveString(span, ref pos);
                    if (pos != end) throw new InvalidDataException("Invalid recycle item ID length.");
                }
                else if (propName == "Num")
                {
                    if (num != null) throw new InvalidDataException("Duplicate recycle quantity.");
                    num = (propType, propSize) switch
                    {
                        ("Int64Property", 8) => BinaryPrimitives.ReadInt64LittleEndian(span.AsSpan(pos, 8)),
                        ("IntProperty", 4) => BinaryPrimitives.ReadInt32LittleEndian(span.AsSpan(pos, 4)),
                        _ => throw new InvalidDataException("Invalid recycle quantity type or length.")
                    };
                }
                pos = end;
            }
            if (string.IsNullOrWhiteSpace(itemId) || itemId.Any(char.IsControl) || num is null or <= 0)
                throw new InvalidDataException("Invalid recycle item or quantity.");
            result.Add((itemId, num.Value));
        }
        if (pos != span.Length) throw new InvalidDataException("Trailing data in recycle list.");
        return result;
    }

    public static string ReadText(BitReader reader)
    {
        _ = reader.U32(); // Flags
        var historyType = unchecked((sbyte)reader.Read(8));
        if (historyType == -1)
        {
            var hasInvariant = reader.U32() != 0;
            return hasInvariant ? reader.String() : "";
        }
        if (historyType == 0)
        {
            _ = reader.String(); // Namespace
            _ = reader.String(); // Key
            return reader.String(); // SourceString
        }
        throw new InvalidDataException($"Unsupported FText history type {historyType}.");
    }

    public static void WriteText(BitWriter writer, string value)
    {
        writer.U32(2); // ETextFlag::CultureInvariant
        writer.Write(8, 0xFF); // ETextHistoryType::None
        if (string.IsNullOrEmpty(value))
        {
            writer.U32(0);
            return;
        }
        writer.U32(1);
        writer.String(value);
    }

    public static string ReadChatEmojiMessage(BitReader reader)
    {
        if (!reader.Bit()) throw new InvalidDataException("Missing chat emoji text.");
        var text = ReadText(reader);
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerSendChatEmojiMessage.");
        return text;
    }

    public static void WriteClientChatEmojiMessage(BitWriter writer, bool unlocked, string text)
    {
        writer.Bit(unlocked); // Top-level bool has no presence bit in UE RPC layout.
        writer.Bit(true);
        WriteText(writer, text);
    }

    public static IReadOnlyList<string> ReadSaveChatEmojis(BitReader reader)
    {
        if (!reader.Bit()) return [];
        var count = checked((int)reader.Read(16));
        if (count > 256) throw new InvalidDataException("Saved emoji array exceeds limit.");
        var names = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name().Text;
            if (!string.IsNullOrWhiteSpace(name) && name != "None")
                names.Add(name);
        }
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerUpdateSaveChatEmojis.");
        return names;
    }

    public static void WriteSaveChatEmojis(BitWriter writer, IReadOnlyList<string> emojis)
    {
        writer.Bit(true);
        writer.Write(16, checked((ushort)emojis.Count));
        foreach (var emoji in emojis)
            writer.Name(UnrealName.Custom(emoji));
    }

    public static byte[] BuildBytes(Action<MemoryStream> write)
    {
        using var ms = new MemoryStream();
        write(ms);
        return ms.ToArray();
    }

    public static void WriteInt32(MemoryStream ms, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        ms.Write(buf);
    }

    public static void WriteInt64(MemoryStream ms, long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        ms.Write(buf);
    }

    public static void WriteArchiveString(MemoryStream ms, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteInt32(ms, 0);
            return;
        }
        var utf8 = Encoding.UTF8.GetBytes(value);
        WriteInt32(ms, checked(utf8.Length + 1));
        ms.Write(utf8);
        ms.WriteByte(0);
    }

    public static int ReadInt32(byte[] data, ref int pos)
    {
        if (pos + 4 > data.Length) throw new InvalidDataException("Truncated archive int32.");
        var val = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4;
        return val;
    }

    public static string ReadArchiveString(byte[] data, ref int pos)
    {
        var count = ReadInt32(data, ref pos);
        if (count == 0) return "";
        if (count == int.MinValue || Math.Abs((long)count) > 4096)
            throw new InvalidDataException("Invalid archive FString length.");
        var wide = count < 0;
        var byteLen = checked(Math.Abs(count) * (wide ? 2 : 1));
        if (pos + byteLen > data.Length) throw new InvalidDataException("Truncated archive FString.");
        var str = (wide ? StrictUtf16 : StrictUtf8).GetString(data, pos, byteLen - (wide ? 2 : 1));
        pos += byteLen;
        return str;
    }

    public static void WriteTaggedStructEnd(MemoryStream ms) => WriteArchiveString(ms, "None");

    public static void WriteTaggedName(MemoryStream ms, string name, string value)
    {
        var payload = BuildBytes(p => WriteArchiveString(p, value));
        WriteTaggedHeader(ms, name, "NameProperty", payload.Length);
        ms.Write(payload);
    }

    public static void WriteTaggedInt32(MemoryStream ms, string name, int value)
    {
        WriteTaggedHeader(ms, name, "IntProperty", 4);
        WriteInt32(ms, value);
    }

    public static void WriteTaggedInt64(MemoryStream ms, string name, long value)
    {
        WriteTaggedHeader(ms, name, "Int64Property", 8);
        WriteInt64(ms, value);
    }

    public static void WriteTaggedBool(MemoryStream ms, string name, bool value)
    {
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, "BoolProperty");
        WriteInt32(ms, 0);
        WriteInt32(ms, 0);
        ms.WriteByte(value ? (byte)1 : (byte)0);
        ms.WriteByte(0); // HasPropertyGuid = false
    }

    public static void WriteTaggedEnumByte(MemoryStream ms, string name, string enumType, byte value)
    {
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, "ByteProperty");
        WriteInt32(ms, 1);
        WriteInt32(ms, 0);
        WriteArchiveString(ms, enumType);
        ms.WriteByte(0); // HasPropertyGuid = false
        ms.WriteByte(value);
    }

    public static void WriteTaggedNameArray(MemoryStream ms, string name, IReadOnlyList<string> values)
    {
        var payload = BuildBytes(p =>
        {
            WriteInt32(p, values.Count);
            foreach (var v in values) WriteArchiveString(p, v);
        });
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, "ArrayProperty");
        WriteInt32(ms, payload.Length);
        WriteInt32(ms, 0);
        WriteArchiveString(ms, "NameProperty");
        ms.WriteByte(0);
        ms.Write(payload);
    }

    public static void WriteTaggedStruct(MemoryStream ms, string name, string structName, Action<MemoryStream> writeBody)
    {
        var payload = BuildBytes(p =>
        {
            writeBody(p);
            WriteTaggedStructEnd(p);
        });
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, "StructProperty");
        WriteInt32(ms, payload.Length);
        WriteInt32(ms, 0);
        WriteArchiveString(ms, structName);
        Span<byte> guid = stackalloc byte[16];
        ms.Write(guid);
        ms.WriteByte(0);
        ms.Write(payload);
    }

    public static void WriteTaggedStructArray(MemoryStream ms, string name, string structName,
        IReadOnlyList<Action<MemoryStream>> elements)
    {
        var elementsPayload = BuildBytes(ep =>
        {
            foreach (var el in elements)
            {
                el(ep);
                WriteTaggedStructEnd(ep);
            }
        });
        var fullPayload = BuildBytes(fp =>
        {
            WriteInt32(fp, elements.Count);
            WriteArchiveString(fp, name);
            WriteArchiveString(fp, "StructProperty");
            WriteInt32(fp, elementsPayload.Length);
            WriteInt32(fp, 0);
            WriteArchiveString(fp, structName);
            Span<byte> guid = stackalloc byte[16];
            fp.Write(guid);
            fp.WriteByte(0);
            fp.Write(elementsPayload);
        });
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, "ArrayProperty");
        WriteInt32(ms, fullPayload.Length);
        WriteInt32(ms, 0);
        WriteArchiveString(ms, "StructProperty");
        ms.WriteByte(0);
        ms.Write(fullPayload);
    }

    private static void WriteTaggedHeader(MemoryStream ms, string name, string type, int size)
    {
        WriteArchiveString(ms, name);
        WriteArchiveString(ms, type);
        WriteInt32(ms, size);
        WriteInt32(ms, 0);
        ms.WriteByte(0);
    }

    private static void SkipPropertyTagMeta(byte[] span, ref int pos, string propType)
    {
        switch (propType)
        {
            case "StructProperty":
                _ = ReadArchiveString(span, ref pos);
                pos += 16;
                break;
            case "ByteProperty":
                _ = ReadArchiveString(span, ref pos);
                break;
            case "BoolProperty":
                pos += 1;
                break;
            case "ArrayProperty":
            case "SetProperty":
                _ = ReadArchiveString(span, ref pos);
                break;
            case "MapProperty":
                _ = ReadArchiveString(span, ref pos);
                _ = ReadArchiveString(span, ref pos);
                break;
            case "EnumProperty":
                _ = ReadArchiveString(span, ref pos);
                break;
        }
    }
}
