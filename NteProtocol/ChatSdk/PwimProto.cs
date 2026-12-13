using System.Buffers.Binary;
using System.Text;

namespace MintServer.NteProtocol.ChatSdk;

public enum PwimCmd : int
{
    Msg = 0,
    Login = 1,
    Logout = 2,
    Ack = 3,
    Sync = 4,
    Signal = 5,
    ChannelJoin = 6,
    ChannelQuit = 7,
    ChannelMsg = 8,
    ChannelJoinAck = 9,
    ChannelQuitAck = 10,
    ChannelMsgAck = 11,
    ChannelMsgRequest = 12,
    ChannelMsgList = 13,
    NoticeMsg = 14,
    NoticeMsgAck = 15,
    LogUploadAck = 16,
    ChannelPushMsgList = 17,
    KeepAlive = -99,
}

public enum PwimMessageType : int
{
    Notice = 0,
    Chat = 1,
    GroupChat = 2,
    Room = 3,
}

public enum PwimSubType : int
{
    Default = 0,
    Text = 1,
    Face = 2,
    Image = 3,
    Location = 4,
    Voice = 5,
    Video = 6,
    Files = 7,
    Event = 8,
    Through = 9,
    Announcement = 10,
    Diy = 100,
}

public enum PwimAckType : int
{
    ConnectAck = 0,
    LoginAck = 1,
    LogoutAck = 2,
    SendMsgAck = 3,
    InceptMsgAck = 4,
    SignalAck = 11,
}

public enum PwimAckCode : int
{
    Success = 0,
    TokenExpire = 1,
}

public sealed record PwimUser(
    string Uid = "",
    string Token = "",
    int AppId = 0,
    int LoginType = 0,
    int DeviceType = 3,
    string DeviceId = "",
    long Sequence = 0,
    string RequestId = "",
    string AppVersion = "",
    string SubAppId = "",
    int PbVersion = 2);

public sealed record PwimUserAck(
    string Uid = "",
    string DeviceId = "",
    string SessionKey = "",
    long ServerTime = 0,
    string RequestId = "",
    long UnReadMsgSize = 0,
    int UidSeq = 0);

public sealed record PwimMessageAck(
    long MsgId = 0,
    int Type = 0,
    string RequestId = "",
    long ServerTime = 0,
    long Sequence = 0,
    long Code = 0,
    string CodeMessage = "");

public sealed record PwimAck(
    int AppId = 0,
    string To = "",
    string DeviceId = "",
    PwimAckType Type = PwimAckType.ConnectAck,
    PwimAckCode StateCode = PwimAckCode.Success,
    PwimUserAck? UserAck = null,
    IReadOnlyList<PwimMessageAck>? MessageAck = null,
    string Uid = "",
    string SubAppId = "",
    string RequestId = "");

public sealed record PwimImMessage(
    int AppId = 0,
    string From = "",
    string To = "",
    string DeviceId = "",
    PwimMessageType Type = PwimMessageType.Chat,
    PwimSubType SubType = PwimSubType.Text,
    string Title = "",
    long MsgId = 0,
    string Content = "",
    byte[]? Data = null,
    long ServerTime = 0,
    long ServerSeq = 0,
    long ClientTime = 0,
    string ClientMsgId = "",
    long ClientSeq = 0,
    string RequestId = "",
    string Uid = "",
    string SubAppId = "");

public sealed record PwimMessageList(
    string To = "",
    string DeviceId = "",
    IReadOnlyList<PwimImMessage>? Messages = null,
    int AppId = 0,
    string SubAppId = "");

public sealed record PwimSyncTime(long ClientSendTime = 0, long ServerRecvTime = 0, long ServerSendTime = 0);

/// <summary>Zero-dependency Protobuf wire codec for mxcore_64.dll pwim_proto (wanmei-im.proto).</summary>
public static class PwimProto
{
    public const int MaximumFrameBytes = 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static ushort ComputeModbusCrc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    public static byte[] EncodeFrame(PwimCmd cmd, byte[] payload)
    {
        if (payload.Length > MaximumFrameBytes - 10)
            throw new InvalidDataException("ChatSDK frame exceeds maximum length.");
        var frame = new byte[10 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), 6 + payload.Length);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4, 4), (int)cmd);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(8, 2), ComputeModbusCrc16(payload));
        payload.CopyTo(frame.AsSpan(10));
        return frame;
    }

    public static (PwimCmd Cmd, byte[] Payload) DecodeFrameBody(ReadOnlySpan<byte> body)
    {
        if (body.Length < 6) throw new InvalidDataException("Truncated ChatSDK frame.");
        var cmd = (PwimCmd)BinaryPrimitives.ReadInt32BigEndian(body[..4]);
        var expectedCrc = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(4, 2));
        var payload = body[6..].ToArray();
        if (ComputeModbusCrc16(payload) != expectedCrc)
            throw new InvalidDataException("ChatSDK frame CRC mismatch.");
        return (cmd, payload);
    }

    public static byte[] EncodeUser(PwimUser value)
    {
        using var ms = new MemoryStream();
        WriteString(ms, 1, value.Uid);
        WriteString(ms, 2, value.Token);
        WriteVarintField(ms, 3, value.AppId);
        WriteVarintField(ms, 4, value.LoginType);
        WriteVarintField(ms, 5, value.DeviceType);
        WriteString(ms, 6, value.DeviceId);
        WriteVarintField(ms, 7, value.Sequence);
        WriteString(ms, 8, value.RequestId);
        WriteString(ms, 9, value.AppVersion);
        WriteString(ms, 12, value.SubAppId);
        WriteVarintField(ms, 13, value.PbVersion);
        return ms.ToArray();
    }

    public static PwimUser DecodeUser(ReadOnlySpan<byte> data)
    {
        string uid = "", token = "", deviceId = "", requestId = "", appVersion = "", subAppId = "";
        int appId = 0, loginType = 0, deviceType = 3, pbVersion = 2;
        long sequence = 0;
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 2): uid = ReadString(data, ref pos); break;
                case (2, 2): token = ReadString(data, ref pos); break;
                case (3, 0): appId = unchecked((int)ReadVarint(data, ref pos)); break;
                case (4, 0): loginType = unchecked((int)ReadVarint(data, ref pos)); break;
                case (5, 0): deviceType = unchecked((int)ReadVarint(data, ref pos)); break;
                case (6, 2): deviceId = ReadString(data, ref pos); break;
                case (7, 0): sequence = unchecked((long)ReadVarint(data, ref pos)); break;
                case (8, 2): requestId = ReadString(data, ref pos); break;
                case (9, 2): appVersion = ReadString(data, ref pos); break;
                case (12, 2): subAppId = ReadString(data, ref pos); break;
                case (13, 0): pbVersion = unchecked((int)ReadVarint(data, ref pos)); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(uid, token, appId, loginType, deviceType, deviceId, sequence, requestId, appVersion, subAppId, pbVersion);
    }

    public static byte[] EncodeUserAck(PwimUserAck value)
    {
        using var ms = new MemoryStream();
        WriteString(ms, 1, value.Uid);
        WriteString(ms, 2, value.DeviceId);
        WriteString(ms, 3, value.SessionKey);
        WriteVarintField(ms, 4, value.ServerTime);
        WriteString(ms, 5, value.RequestId);
        WriteVarintField(ms, 7, value.UnReadMsgSize);
        WriteVarintField(ms, 11, value.UidSeq);
        return ms.ToArray();
    }

    public static PwimUserAck DecodeUserAck(ReadOnlySpan<byte> data)
    {
        string uid = "", deviceId = "", sessionKey = "", requestId = "";
        long serverTime = 0, unread = 0;
        int uidSeq = 0;
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 2): uid = ReadString(data, ref pos); break;
                case (2, 2): deviceId = ReadString(data, ref pos); break;
                case (3, 2): sessionKey = ReadString(data, ref pos); break;
                case (4, 0): serverTime = unchecked((long)ReadVarint(data, ref pos)); break;
                case (5, 2): requestId = ReadString(data, ref pos); break;
                case (7, 0): unread = unchecked((long)ReadVarint(data, ref pos)); break;
                case (11, 0): uidSeq = unchecked((int)ReadVarint(data, ref pos)); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(uid, deviceId, sessionKey, serverTime, requestId, unread, uidSeq);
    }

    public static byte[] EncodeMessageAck(PwimMessageAck value)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 1, value.MsgId);
        WriteVarintField(ms, 2, value.Type);
        WriteString(ms, 3, value.RequestId);
        WriteVarintField(ms, 4, value.ServerTime);
        WriteVarintField(ms, 5, value.Sequence);
        WriteVarintField(ms, 6, value.Code);
        WriteString(ms, 7, value.CodeMessage);
        return ms.ToArray();
    }

    public static PwimMessageAck DecodeMessageAck(ReadOnlySpan<byte> data)
    {
        long msgId = 0, serverTime = 0, sequence = 0, code = 0;
        int type = 0;
        string requestId = "", codeMessage = "";
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 0): msgId = unchecked((long)ReadVarint(data, ref pos)); break;
                case (2, 0): type = unchecked((int)ReadVarint(data, ref pos)); break;
                case (3, 2): requestId = ReadString(data, ref pos); break;
                case (4, 0): serverTime = unchecked((long)ReadVarint(data, ref pos)); break;
                case (5, 0): sequence = unchecked((long)ReadVarint(data, ref pos)); break;
                case (6, 0): code = unchecked((long)ReadVarint(data, ref pos)); break;
                case (7, 2): codeMessage = ReadString(data, ref pos); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(msgId, type, requestId, serverTime, sequence, code, codeMessage);
    }

    public static byte[] EncodeAck(PwimAck value)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 1, value.AppId);
        WriteString(ms, 2, value.To);
        WriteString(ms, 3, value.DeviceId);
        WriteVarintField(ms, 4, (int)value.Type);
        WriteVarintField(ms, 5, (int)value.StateCode);
        if (value.UserAck != null) WriteBytes(ms, 6, EncodeUserAck(value.UserAck));
        if (value.MessageAck != null)
            foreach (var ack in value.MessageAck) WriteBytes(ms, 7, EncodeMessageAck(ack));
        WriteString(ms, 10, value.Uid);
        WriteString(ms, 11, value.SubAppId);
        WriteString(ms, 12, value.RequestId);
        return ms.ToArray();
    }

    public static PwimAck DecodeAck(ReadOnlySpan<byte> data)
    {
        int appId = 0;
        string to = "", deviceId = "", uid = "", subAppId = "", requestId = "";
        PwimAckType type = PwimAckType.ConnectAck;
        PwimAckCode stateCode = PwimAckCode.Success;
        PwimUserAck? userAck = null;
        List<PwimMessageAck>? msgAcks = null;
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 0): appId = unchecked((int)ReadVarint(data, ref pos)); break;
                case (2, 2): to = ReadString(data, ref pos); break;
                case (3, 2): deviceId = ReadString(data, ref pos); break;
                case (4, 0): type = (PwimAckType)unchecked((int)ReadVarint(data, ref pos)); break;
                case (5, 0): stateCode = (PwimAckCode)unchecked((int)ReadVarint(data, ref pos)); break;
                case (6, 2): userAck = DecodeUserAck(ReadBytes(data, ref pos)); break;
                case (7, 2): (msgAcks ??= []).Add(DecodeMessageAck(ReadBytes(data, ref pos))); break;
                case (10, 2): uid = ReadString(data, ref pos); break;
                case (11, 2): subAppId = ReadString(data, ref pos); break;
                case (12, 2): requestId = ReadString(data, ref pos); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(appId, to, deviceId, type, stateCode, userAck, msgAcks, uid, subAppId, requestId);
    }

    public static byte[] EncodeImMessage(PwimImMessage value)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 1, value.AppId);
        WriteString(ms, 2, value.From);
        WriteString(ms, 3, value.To);
        WriteString(ms, 4, value.DeviceId);
        WriteVarintField(ms, 5, (int)value.Type);
        WriteVarintField(ms, 6, (int)value.SubType);
        WriteString(ms, 7, value.Title);
        WriteVarintField(ms, 8, value.MsgId);
        WriteString(ms, 9, value.Content);
        if (value.Data is { Length: > 0 }) WriteBytes(ms, 10, value.Data);
        WriteVarintField(ms, 11, value.ServerTime);
        WriteVarintField(ms, 12, value.ServerSeq);
        WriteVarintField(ms, 13, value.ClientTime);
        WriteString(ms, 14, value.ClientMsgId);
        WriteVarintField(ms, 15, value.ClientSeq);
        WriteString(ms, 33, value.RequestId);
        WriteString(ms, 34, value.Uid);
        WriteString(ms, 35, value.SubAppId);
        return ms.ToArray();
    }

    public static PwimImMessage DecodeImMessage(ReadOnlySpan<byte> data)
    {
        int appId = 0;
        string from = "", to = "", deviceId = "", title = "", content = "", clientMsgId = "", requestId = "", uid = "", subAppId = "";
        PwimMessageType type = PwimMessageType.Chat;
        PwimSubType subType = PwimSubType.Text;
        long msgId = 0, serverTime = 0, serverSeq = 0, clientTime = 0, clientSeq = 0;
        byte[]? payload = null;
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 0): appId = unchecked((int)ReadVarint(data, ref pos)); break;
                case (2, 2): from = ReadString(data, ref pos); break;
                case (3, 2): to = ReadString(data, ref pos); break;
                case (4, 2): deviceId = ReadString(data, ref pos); break;
                case (5, 0): type = (PwimMessageType)unchecked((int)ReadVarint(data, ref pos)); break;
                case (6, 0): subType = (PwimSubType)unchecked((int)ReadVarint(data, ref pos)); break;
                case (7, 2): title = ReadString(data, ref pos); break;
                case (8, 0): msgId = unchecked((long)ReadVarint(data, ref pos)); break;
                case (9, 2): content = ReadString(data, ref pos); break;
                case (10, 2): payload = ReadBytes(data, ref pos).ToArray(); break;
                case (11, 0): serverTime = unchecked((long)ReadVarint(data, ref pos)); break;
                case (12, 0): serverSeq = unchecked((long)ReadVarint(data, ref pos)); break;
                case (13, 0): clientTime = unchecked((long)ReadVarint(data, ref pos)); break;
                case (14, 2): clientMsgId = ReadString(data, ref pos); break;
                case (15, 0): clientSeq = unchecked((long)ReadVarint(data, ref pos)); break;
                case (33, 2): requestId = ReadString(data, ref pos); break;
                case (34, 2): uid = ReadString(data, ref pos); break;
                case (35, 2): subAppId = ReadString(data, ref pos); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(appId, from, to, deviceId, type, subType, title, msgId, content, payload,
            serverTime, serverSeq, clientTime, clientMsgId, clientSeq, requestId, uid, subAppId);
    }

    public static byte[] EncodeMessageList(PwimMessageList value)
    {
        using var ms = new MemoryStream();
        WriteString(ms, 1, value.To);
        WriteString(ms, 2, value.DeviceId);
        if (value.Messages != null)
            foreach (var msg in value.Messages) WriteBytes(ms, 3, EncodeImMessage(msg));
        WriteVarintField(ms, 4, value.AppId);
        WriteString(ms, 5, value.SubAppId);
        return ms.ToArray();
    }

    public static PwimMessageList DecodeMessageList(ReadOnlySpan<byte> data)
    {
        string to = "", deviceId = "", subAppId = "";
        int appId = 0;
        List<PwimImMessage> msgs = [];
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 2): to = ReadString(data, ref pos); break;
                case (2, 2): deviceId = ReadString(data, ref pos); break;
                case (3, 2): msgs.Add(DecodeImMessage(ReadBytes(data, ref pos))); break;
                case (4, 0): appId = unchecked((int)ReadVarint(data, ref pos)); break;
                case (5, 2): subAppId = ReadString(data, ref pos); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(to, deviceId, msgs, appId, subAppId);
    }

    public static byte[] EncodeSyncTime(PwimSyncTime value)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 1, value.ClientSendTime);
        WriteVarintField(ms, 2, value.ServerRecvTime);
        WriteVarintField(ms, 3, value.ServerSendTime);
        return ms.ToArray();
    }

    public static PwimSyncTime DecodeSyncTime(ReadOnlySpan<byte> data)
    {
        long c = 0, r = 0, s = 0;
        var pos = 0;
        while (pos < data.Length)
        {
            var (field, wire) = ReadTag(data, ref pos);
            switch (field, wire)
            {
                case (1, 0): c = unchecked((long)ReadVarint(data, ref pos)); break;
                case (2, 0): r = unchecked((long)ReadVarint(data, ref pos)); break;
                case (3, 0): s = unchecked((long)ReadVarint(data, ref pos)); break;
                default: SkipField(data, wire, ref pos); break;
            }
        }
        return new(c, r, s);
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }

    private static void WriteVarintField(Stream stream, int fieldNumber, long value)
    {
        if (value == 0) return;
        WriteVarint(stream, (ulong)((fieldNumber << 3) | 0));
        WriteVarint(stream, unchecked((ulong)value));
    }

    private static void WriteString(Stream stream, int fieldNumber, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        WriteBytes(stream, fieldNumber, Utf8.GetBytes(value));
    }

    private static void WriteBytes(Stream stream, int fieldNumber, ReadOnlySpan<byte> value)
    {
        WriteVarint(stream, (ulong)((fieldNumber << 3) | 2));
        WriteVarint(stream, (ulong)value.Length);
        stream.Write(value);
    }

    private static (int Field, int Wire) ReadTag(ReadOnlySpan<byte> data, ref int pos)
    {
        var tag = ReadVarint(data, ref pos);
        var field = checked((int)(tag >> 3));
        if (field <= 0) throw new InvalidDataException("Invalid protobuf field number.");
        return (field, (int)(tag & 7));
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        var shift = 0;
        while (pos < data.Length && shift < 64)
        {
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        throw new InvalidDataException("Truncated or malformed protobuf varint.");
    }

    private static ReadOnlySpan<byte> ReadBytes(ReadOnlySpan<byte> data, ref int pos)
    {
        var len = checked((int)ReadVarint(data, ref pos));
        if (len < 0 || pos + len > data.Length) throw new InvalidDataException("Truncated protobuf length-delimited field.");
        var slice = data.Slice(pos, len);
        pos += len;
        return slice;
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos) => Utf8.GetString(ReadBytes(data, ref pos));

    private static void SkipField(ReadOnlySpan<byte> data, int wire, ref int pos)
    {
        switch (wire)
        {
            case 0: _ = ReadVarint(data, ref pos); break;
            case 1: if (pos + 8 > data.Length) throw new InvalidDataException("Truncated fixed64."); pos += 8; break;
            case 2: _ = ReadBytes(data, ref pos); break;
            case 5: if (pos + 4 > data.Length) throw new InvalidDataException("Truncated fixed32."); pos += 4; break;
            default: throw new InvalidDataException($"Unsupported protobuf wire type {wire}.");
        }
    }
}
