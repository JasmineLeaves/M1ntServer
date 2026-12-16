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

public static class FriendRpcType
{
    public const int SyncList = 46;
    public const int RequestResult = 48;
    public const int BlockResult = 49;
    public const int RemarkUpdate = 50;
    public const int OnlineState = 51;
    public const int RemoveOrReject = 53;
    public const int RefreshList = 54;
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
}

public enum AppearanceMsgSToC : byte
{
    BuyRsp = 0,
    EquipRsp = 1,
    UnlockFashionDye = 2,
    UnlockDecorationRsp = 3,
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

    private const int MaximumBinaryDataBytes = 1024 * 1024;

    private static bool HasCustomTypeName(ParameterWrapperType type) =>
        type is ParameterWrapperType.Array or ParameterWrapperType.ObjectArray or ParameterWrapperType.Custom;

    public static IReadOnlyList<ParameterWrapperEntry> ReadWrapperArray(BitReader reader, int maxCount = 32)
    {
        if (!reader.Bit()) return [];
        // Real 1.5.14 client (fadia-rs appearance.rs p28a capture): FParameterWrapperArray
        // count is a 32-bit int; reading u16 misaligns every wrapper that follows.
        var count = checked((int)reader.U32());
        if (count > maxCount) throw new InvalidDataException($"ParameterWrapperArray exceeds {maxCount} items.");
        var items = new ParameterWrapperEntry[count];
        for (var i = 0; i < count; i++)
        {
            // Verified against 1.5.14 FParameterWrapper::NetSerialize (RVA 0x6bdc130):
            // uint8 ParamType; optional FName when ParamType in {36, 37, 38}; int32-length TArray<uint8> BinaryData.
            var type = (ParameterWrapperType)reader.Read(8);
            string? customName = HasCustomTypeName(type) ? reader.Name().Text : null;
            var len = unchecked((int)reader.U32());
            if (len < 0 || len > MaximumBinaryDataBytes)
                throw new InvalidDataException($"ParameterWrapper binary data length {len} out of range.");
            var data = reader.Bytes(len);
            items[i] = new(type, customName, data);
        }
        // The real 1.5.14 client sends no trailing ReadParameterIndex after the wrappers.
        return items;
    }

    public static void WriteWrapperArray(BitWriter writer, IReadOnlyList<ParameterWrapperEntry> items)
    {
        writer.Bit(true);
        writer.U32(checked((uint)items.Count));
        foreach (var item in items)
        {
            writer.Write(8, (ulong)item.Type);
            if (HasCustomTypeName(item.Type))
                writer.Name(string.IsNullOrEmpty(item.CustomTypeName) ? new(0, null) : UnrealName.Custom(item.CustomTypeName));
            writer.U32(checked((uint)item.BinaryData.Length));
            writer.Bytes(item.BinaryData);
        }
        // No trailing ReadParameterIndex in the 1.5.14 FParameterWrapperArray.
    }

    public static HottaRpcEnvelope ReadHottaRpcMessage(BitReader reader)
    {
        var items = ReadWrapperArray(reader);
        var type = unchecked((int)reader.U32());
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in FHottaRpcMessage.");
        return new(items, type);
    }

    public static void WriteHottaRpcMessage(BitWriter writer, HottaRpcEnvelope message)
    {
        WriteWrapperArray(writer, message.Parameters);
        writer.U32(unchecked((uint)message.MessageType));
    }

    public static ParameterWrapperEntry WrapBool(bool value) =>
        new(ParameterWrapperType.Bool, null, BuildBytes(ms => WriteInt32(ms, value ? 1 : 0)));

    public static ParameterWrapperEntry WrapInt32(int value) =>
        new(ParameterWrapperType.Int32, null, BuildBytes(ms => WriteInt32(ms, value)));

    public static ParameterWrapperEntry WrapInt64(long value) =>
        new(ParameterWrapperType.Int64, null, BuildBytes(ms => WriteInt64(ms, value)));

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
