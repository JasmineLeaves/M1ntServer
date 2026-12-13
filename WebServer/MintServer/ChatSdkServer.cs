using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.NteProtocol.ChatSdk;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

/// <summary>Independent ChatSDK server (REST routing/history + TCP pwim_proto push/messaging).</summary>
public sealed class ChatSdkServer : IDisposable
{
    private const long GmAccountId = 0;
    private static readonly Logger Logger = new("MintServerChatSDK");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly MintServerConfiguration _config;
    private readonly NativeAuthentication? _authentication;
    private readonly MintServerDatabase? _database;
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _tcpListener;
    private readonly HttpListener _httpListener = new();
    private readonly ConcurrentDictionary<long, ChatSession> _online = new();
    private readonly List<Task> _workers = [];
    private readonly object _workersGate = new();
    private Task? _tcpAccept;
    private Task? _httpAccept;
    private long _sequence;

    private sealed class ChatSession(long accountId, string deviceId, TcpClient client)
    {
        public long AccountId { get; } = accountId;
        public string DeviceId { get; } = deviceId;
        public TcpClient Client { get; } = client;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public async Task SendAsync(byte[] frame, CancellationToken ct)
        {
            await _writeLock.WaitAsync(ct);
            try { await Client.GetStream().WriteAsync(frame, ct); }
            finally { _writeLock.Release(); }
        }
    }

    public ChatSdkServer(MintServerConfiguration config, NativeAuthentication? authentication = null,
        MintServerDatabase? database = null)
    {
        _config = config;
        _authentication = authentication;
        _database = database;
        _tcpListener = new TcpListener(MintServerConfiguration.Endpoint(config.ChatSdkAddress));
        var httpEndpoint = MintServerConfiguration.Endpoint(config.ChatSdkHttpAddress);
        var host = httpEndpoint.Address.Equals(IPAddress.Any) ? "+" : httpEndpoint.Address.ToString();
        _httpListener.Prefixes.Add($"http://{host}:{httpEndpoint.Port}/");
    }

    public void Start()
    {
        _tcpListener.Start();
        _httpListener.Start();
        _tcpAccept = AcceptTcpAsync();
        _httpAccept = AcceptHttpAsync();
    }

    private async Task AcceptTcpAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _tcpListener.AcceptTcpClientAsync(_stop.Token);
                client.NoDelay = true;
                TrackWorker(RunTcpClientAsync(client));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (SocketException) when (_stop.IsCancellationRequested) { }
    }

    private async Task AcceptHttpAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var context = await _httpListener.GetContextAsync().WaitAsync(_stop.Token);
                TrackWorker(HandleHttpAsync(context));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (HttpListenerException) when (_stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
    }

    private void TrackWorker(Task worker)
    {
        lock (_workersGate)
        {
            _workers.RemoveAll(t => t.IsCompleted);
            _workers.Add(worker);
        }
    }

    private async Task RunTcpClientAsync(TcpClient client)
    {
        ChatSession? session = null;
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var lenBuf = new byte[4];
                while (!_stop.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(lenBuf, _stop.Token);
                    var bodyLen = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
                    if (bodyLen is < 6 or > PwimProto.MaximumFrameBytes)
                        throw new InvalidDataException($"Invalid ChatSDK frame length {bodyLen}.");
                    var body = new byte[bodyLen];
                    await stream.ReadExactlyAsync(body, _stop.Token);
                    var (cmd, payload) = PwimProto.DecodeFrameBody(body);

                    switch (cmd)
                    {
                        case PwimCmd.Login:
                        {
                            var user = PwimProto.DecodeUser(payload);
                            if (!TryAuthenticate(user.Uid, user.Token, out var accountId))
                            {
                                var failAck = new PwimAck(user.AppId, user.Uid, user.DeviceId,
                                    PwimAckType.LoginAck, PwimAckCode.TokenExpire, Uid: user.Uid, RequestId: user.RequestId);
                                await stream.WriteAsync(PwimProto.EncodeFrame(PwimCmd.Ack, PwimProto.EncodeAck(failAck)), _stop.Token);
                                return;
                            }
                            session = new ChatSession(accountId, user.DeviceId, client);
                            _online[accountId] = session;
                            var sessionKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            var ack = new PwimAck(
                                AppId: user.AppId,
                                To: user.Uid,
                                DeviceId: user.DeviceId,
                                Type: PwimAckType.LoginAck,
                                StateCode: PwimAckCode.Success,
                                UserAck: new PwimUserAck(user.Uid, user.DeviceId, sessionKey, nowMs, user.RequestId, 0, (int)(accountId & 0x7FFFFFFF)),
                                Uid: user.Uid,
                                SubAppId: user.SubAppId,
                                RequestId: user.RequestId);
                            await session.SendAsync(PwimProto.EncodeFrame(PwimCmd.Ack, PwimProto.EncodeAck(ack)), _stop.Token);
                            Logger.Debug($"ChatSDK TCP login accepted for uid={accountId}.");
                            break;
                        }

                        case PwimCmd.Msg:
                        {
                            if (session == null) throw new InvalidDataException("ChatSDK message sent before login.");
                            var incoming = PwimProto.DecodeImMessage(payload);
                            await HandleIncomingMessageAsync(session, incoming, _stop.Token);
                            break;
                        }

                        case PwimCmd.Sync:
                        {
                            var req = PwimProto.DecodeSyncTime(payload);
                            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            var reply = PwimProto.EncodeFrame(PwimCmd.Sync, PwimProto.EncodeSyncTime(new(req.ClientSendTime, nowMs, nowMs)));
                            if (session != null) await session.SendAsync(reply, _stop.Token);
                            else await stream.WriteAsync(reply, _stop.Token);
                            break;
                        }

                        case PwimCmd.KeepAlive:
                        {
                            var pong = PwimProto.EncodeFrame(PwimCmd.KeepAlive, []);
                            if (session != null) await session.SendAsync(pong, _stop.Token);
                            else await stream.WriteAsync(pong, _stop.Token);
                            break;
                        }

                        case PwimCmd.Logout:
                        {
                            if (session != null)
                            {
                                _online.TryRemove(new KeyValuePair<long, ChatSession>(session.AccountId, session));
                                var ack = new PwimAck(Type: PwimAckType.LogoutAck, StateCode: PwimAckCode.Success,
                                    Uid: session.AccountId.ToString());
                                await session.SendAsync(PwimProto.EncodeFrame(PwimCmd.Ack, PwimProto.EncodeAck(ack)), _stop.Token);
                            }
                            return;
                        }

                        default:
                            Logger.Debug($"Unhandled ChatSDK command {cmd}.");
                            break;
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (EndOfStreamException) { }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException)
            {
                Logger.Debug($"ChatSDK TCP connection closed: {ex.Message}");
            }
            finally
            {
                if (session != null)
                    _online.TryRemove(new KeyValuePair<long, ChatSession>(session.AccountId, session));
            }
        }
    }

    private async Task HandleIncomingMessageAsync(ChatSession sender, PwimImMessage incoming, CancellationToken ct)
    {
        if (!long.TryParse(incoming.To, out var recipientId) || recipientId < 0)
            throw new InvalidDataException("Invalid ChatSDK recipient UID.");

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var seq = Interlocked.Increment(ref _sequence);
        long msgId = seq;
        IReadOnlyList<ChatMessage>? persisted = null;

        if (_database != null)
        {
            var gmReply = recipientId == GmAccountId ? BuildGmReply(incoming.Content) : null;
            persisted = _database.Social.Send(sender.AccountId, recipientId, incoming.Content, gmReply);
            if (persisted.Count > 0) msgId = persisted[0].Id;
        }

        var ack = new PwimAck(
            AppId: incoming.AppId,
            To: sender.AccountId.ToString(),
            DeviceId: sender.DeviceId,
            Type: PwimAckType.SendMsgAck,
            StateCode: PwimAckCode.Success,
            MessageAck: [new PwimMessageAck(msgId, (int)incoming.Type, incoming.RequestId, nowMs, seq, 0, "ok")],
            Uid: sender.AccountId.ToString(),
            SubAppId: incoming.SubAppId,
            RequestId: incoming.RequestId);
        await sender.SendAsync(PwimProto.EncodeFrame(PwimCmd.Ack, PwimProto.EncodeAck(ack)), ct);

        if (recipientId == GmAccountId)
        {
            var replyText = persisted is { Count: >= 2 } ? persisted[1].Text : BuildGmReply(incoming.Content);
            var replyId = persisted is { Count: >= 2 } ? persisted[1].Id : Interlocked.Increment(ref _sequence);
            var gmMsg = new PwimImMessage(
                AppId: incoming.AppId,
                From: "0",
                To: sender.AccountId.ToString(),
                Type: PwimMessageType.Chat,
                SubType: PwimSubType.Text,
                MsgId: replyId,
                Content: replyText,
                ServerTime: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ServerSeq: Interlocked.Increment(ref _sequence),
                Uid: sender.AccountId.ToString(),
                SubAppId: incoming.SubAppId);
            var push = PwimProto.EncodeFrame(PwimCmd.Msg, PwimProto.EncodeMessageList(
                new PwimMessageList(sender.AccountId.ToString(), sender.DeviceId, [gmMsg], incoming.AppId, incoming.SubAppId)));
            await sender.SendAsync(push, ct);
        }
        else if (_online.TryGetValue(recipientId, out var target))
        {
            var delivered = incoming with
            {
                From = sender.AccountId.ToString(),
                To = recipientId.ToString(),
                MsgId = msgId,
                ServerTime = nowMs,
                ServerSeq = seq,
                Uid = recipientId.ToString()
            };
            var push = PwimProto.EncodeFrame(PwimCmd.Msg, PwimProto.EncodeMessageList(
                new PwimMessageList(recipientId.ToString(), target.DeviceId, [delivered], incoming.AppId, incoming.SubAppId)));
            await target.SendAsync(push, ct);
        }
    }

    private async Task HandleHttpAsync(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var query = ParseQuery(context.Request.Url?.Query);
            var body = await ReadBodyAsync(context.Request);
            Dictionary<string, string>? jsonBody = null;
            if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    jsonBody = [];
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        jsonBody[prop.Name] = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
                }
                catch (JsonException) { }
            }

            string Param(string key) =>
                (jsonBody != null && jsonBody.TryGetValue(key, out var jv) ? jv : null)
                ?? (query.TryGetValue(key, out var qv) ? qv : null)
                ?? "";

            object responsePayload = path switch
            {
                "/user/rest/route" => BuildRouteResponse(),
                "/user/rest/isonline" => BuildOnlineResponse(Param("uid")),
                "/user/rest/isonlineBatch" => BuildOnlineBatchResponse(Param("uids")),
                "/user/rest/userinfo" or "/user/rest/userinfos" => BuildUserInfoResponse(Param("uid")),
                "/user/rest/logout" => new { code = 0, msg = "ok" },
                "/user/rest/blacklistV2" => BuildBlacklistResponse(Param("uid")),
                "/msg/rest/historymsgs" or "/msg/rest/sessionhistorymsgs" or "/msg/rest/synchistorymsgs" or "/msg/rest/getunreadmsgs" =>
                    BuildHistoryResponse(Param("uid"), Param("targetId"), Param("limit")),
                "/session/rest/getsessionsV2" or "/session/rest/sessioninfo" => BuildSessionsResponse(Param("uid")),
                _ => new { code = 0, msg = "ok", path }
            };

            var bytes = JsonSerializer.SerializeToUtf8Bytes(responsePayload, JsonOptions);
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, _stop.Token);
            context.Response.OutputStream.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"ChatSDK HTTP error: {ex.Message}");
            try { context.Response.StatusCode = 500; context.Response.Close(); } catch { }
        }
    }

    private object BuildRouteResponse()
    {
        var ep = MintServerConfiguration.Endpoint(_config.ChatSdkAddress);
        var host = ep.Address.Equals(IPAddress.Any) ? "127.0.0.1" : ep.Address.ToString();
        return new
        {
            code = 0,
            msg = "ok",
            data = new
            {
                host,
                port = ep.Port,
                routers = new[] { $"{host}:{ep.Port}" },
                serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }
        };
    }

    private object BuildOnlineResponse(string uidText)
    {
        var online = long.TryParse(uidText, out var uid) && (uid == GmAccountId || _online.ContainsKey(uid));
        return new { code = 0, msg = "ok", data = new { uid = uidText, online } };
    }

    private object BuildOnlineBatchResponse(string uidsText)
    {
        var list = uidsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(u => new { uid = u, online = long.TryParse(u, out var id) && (id == GmAccountId || _online.ContainsKey(id)) })
            .ToArray();
        return new { code = 0, msg = "ok", data = list };
    }

    private object BuildUserInfoResponse(string uidText)
    {
        if (uidText == "0")
            return new { code = 0, msg = "ok", data = new { uid = "0", nickname = "GM", avatar = PlayerData.DefaultAvatarId, online = true } };
        if (_database != null && long.TryParse(uidText, out var uid))
        {
            try
            {
                var p = _database.Social.Profile(uid);
                return new { code = 0, msg = "ok", data = new { uid = p.Id.ToString(), nickname = p.Name, avatar = p.AvatarId, online = _online.ContainsKey(uid) } };
            }
            catch (InvalidOperationException) { }
        }
        return new { code = 0, msg = "ok", data = new { uid = uidText, nickname = uidText, avatar = PlayerData.DefaultAvatarId, online = false } };
    }

    private object BuildBlacklistResponse(string uidText)
    {
        if (_database != null && long.TryParse(uidText, out var uid))
        {
            var snap = _database.Social.Snapshot(uid);
            return new { code = 0, msg = "ok", data = snap.Blocked.Select(b => b.Id.ToString()).ToArray() };
        }
        return new { code = 0, msg = "ok", data = Array.Empty<string>() };
    }

    private object BuildHistoryResponse(string uidText, string targetText, string limitText)
    {
        if (_database != null && long.TryParse(uidText, out var uid) && long.TryParse(targetText, out var target))
        {
            var limit = int.TryParse(limitText, out var parsed) && parsed is > 0 and <= 200 ? parsed : 50;
            var history = _database.Social.History(uid, target, long.MaxValue, limit);
            return new
            {
                code = 0,
                msg = "ok",
                data = history.Select(m => new
                {
                    msgId = m.Id,
                    from = m.SenderId.ToString(),
                    to = m.RecipientId.ToString(),
                    content = m.Text,
                    serverTime = DateTimeOffset.TryParse(m.CreatedUtc, out var dt) ? dt.ToUnixTimeMilliseconds() : 0L
                }).ToArray()
            };
        }
        return new { code = 0, msg = "ok", data = Array.Empty<object>() };
    }

    private object BuildSessionsResponse(string uidText)
    {
        if (_database != null && long.TryParse(uidText, out var uid))
        {
            var snap = _database.Social.Snapshot(uid);
            var sessions = new[] { new { targetId = "0", name = "GM", online = true } }
                .Concat(snap.Friends.Select(f => new { targetId = f.Id.ToString(), name = f.Name, online = _online.ContainsKey(f.Id) }))
                .ToArray();
            return new { code = 0, msg = "ok", data = sessions };
        }
        return new { code = 0, msg = "ok", data = new[] { new { targetId = "0", name = "GM", online = true } } };
    }

    private bool TryAuthenticate(string uidText, string token, out long accountId)
    {
        accountId = 0;
        if (!long.TryParse(uidText, out var uid) || uid <= 0) return false;
        if (_config.NativeLoginEnabled && _authentication != null && !string.IsNullOrEmpty(token))
        {
            if (_authentication.AuthorizesGameSdk(uidText, token))
            {
                accountId = uid;
                return true;
            }
            if (!_config.NativeAccountAcceptAnyPassword) return false;
        }
        accountId = uid;
        return true;
    }

    private static string BuildGmReply(string text) => text.Trim().ToLowerInvariant() switch
    {
        "help" or "/help" or "帮助" => "我是 MintServer GM。已接入本地独立 ChatSDK 服务，消息已持久化保存；管理员指令请仍在服务端控制台执行。",
        _ when text.TrimStart().StartsWith("/account", StringComparison.OrdinalIgnoreCase)
            || text.TrimStart().StartsWith("account ", StringComparison.OrdinalIgnoreCase)
            || text.TrimStart().StartsWith("/create", StringComparison.OrdinalIgnoreCase) =>
            "创建账号只允许管理员从服务端控制台执行。私聊消息不会执行 GM 管理指令。",
        _ => "我是 MintServer GM 机器人。发送 /help 查看帮助。"
    };

    private static Dictionary<string, string> ParseQuery(string? query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return result;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            if (idx > 0)
                result[Uri.UnescapeDataString(part[..idx])] = Uri.UnescapeDataString(part[(idx + 1)..]);
        }
        return result;
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
    {
        if (!request.HasEntityBody) return "";
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _tcpListener.Stop(); } catch { }
        try { _httpListener.Stop(); _httpListener.Close(); } catch { }
        foreach (var session in _online.Values)
            try { session.Client.Dispose(); } catch { }
        _online.Clear();
        try { _tcpAccept?.Wait(1000); } catch { }
        try { _httpAccept?.Wait(1000); } catch { }
        _stop.Dispose();
    }
}
