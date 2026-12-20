using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MintServer.Configuration;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

public sealed class GameSdkServer(MintServerConfiguration config, NativeAuthentication? authentication = null,
    NativeSdkCredentials? sdkCredentials = null, IAccountStore? database = null, GameAdmission? admission = null,
    GameSdkMapDelivery? mapDelivery = null, IPlayerStore? playerStore = null) : IDisposable
{
    private static readonly Logger Logger = new("MintServerSDK");
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(TcpClient Client, Task Worker)> _clients = [];
    private readonly TcpListener _listener = new(MintServerConfiguration.Endpoint(config.GameSdkAddress));
    private Task? _accept;

    public void Start()
    {
        if (config.NativeLoginEnabled && authentication == null)
        {
            throw new InvalidDataException("Native SDK login requires the shared local authentication service.");
        }
        _listener.Start();
        _accept = Accept();
    }

    private async Task Accept()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                client.NoDelay = true;
                _clients.Add((client, Run(client)));
                for (var i = _clients.Count - 1; i >= 0; i--)
                    if (_clients[i].Worker.IsCompleted) { await _clients[i].Worker; _clients.RemoveAt(i); }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (SocketException) when (_stop.IsCancellationRequested) { }
    }

    private async Task Run(TcpClient client)
    {
        using (client)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            using var writes = new SemaphoreSlim(1, 1);
            GameSdkMapDelivery.Subscription? subscription = null;
            Task? mapWriter = null;
            Task? customDataWriter = null;
            async Task Write(byte[] bytes)
            {
                await writes.WaitAsync(lifetime.Token);
                try { await client.GetStream().WriteAsync(bytes, lifetime.Token); }
                finally { writes.Release(); }
            }
            async Task SendMaps(GameSdkMapDelivery.Subscription updates)
            {
                try
                {
                    await foreach (var snapshot in updates.Reader.ReadAllAsync(lifetime.Token))
                        await Write(GameSdkPackets.Frame(MapRecordArchive.MessageId,
                            MapRecordArchive.Build(snapshot.RoleId, snapshot.Teleports, snapshot.Fog,
                                snapshot.IncludesMail ? snapshot.Mail.Select(mail => new MailRecord(mail.Id, mail.Title, mail.Subtitle, mail.Body, mail.Sender,
                                    mail.Attachments, mail.SentUtc, mail.ExpiresUtc, mail.Starred, mail.Read, mail.Claimed)).ToArray() : null)));
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch
                {
                    lifetime.Cancel();
                    client.Dispose(); // Wake the reader when its writer fails.
                    throw;
                }
            }
            async Task SendCustomData(GameSdkMapDelivery.Subscription updates)
            {
                try
                {
                    await foreach (var custom in updates.CustomDataReader.ReadAllAsync(lifetime.Token))
                    {
                        var envelope = SocialCustomDataArchive.WrapCustomDataEnvelope((CustomDataType)custom.DataType, custom.Payload);
                        await Write(GameSdkPackets.Frame((uint)GameSdkMessageId.GatewayServerCustomMsgData, envelope));
                        Logger.Debug($"Sent CustomData type={custom.DataType} ({custom.Payload.Length} bytes) via Gateway_ServerCustomMsgData.");
                    }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch
                {
                    lifetime.Cancel();
                    client.Dispose(); // Wake the reader when its writer fails.
                    throw;
                }
            }
            try
            {
                var stream = client.GetStream();
                var remote = (IPEndPoint)(client.Client.RemoteEndPoint ?? throw new IOException("Missing peer endpoint."));
                await Write(GameSdkPackets.Version(remote));
                var prefix = new byte[4];
                while (!_stop.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(prefix, _stop.Token);
                    var size = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
                    if (size is < 12 or > GameSdkPackets.MaximumPacketBytes) throw new InvalidDataException("Invalid GameSDK frame length.");
                    var frame = new byte[size];
                    await stream.ReadExactlyAsync(frame, _stop.Token);
                    var (id, payload) = GameSdkPackets.Parse(frame);
                    switch ((GameSdkMessageId)id)
                    {
                        case GameSdkMessageId.GatewayClientLoginReq:
                            var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled);
                            GameSdkPackets.ValidateLogin(payload, profile);
                            var accountId = ResolveAccountId(payload, remote.Address);
                            var saved = accountId == 0 ? null : playerStore?.LoadPlayer(accountId);
                            var uid = admission?.Issue(accountId, remote.Address);
                            if (mapDelivery != null && uid != null)
                            {
                                if (subscription != null) throw new InvalidDataException("GameSDK session already authenticated.");
                                subscription = mapDelivery.Bind(uid, remote.Address);
                            }
                            await Write(GameSdkPackets.Travel(config, uid,
                                uid == null ? null : checked((ulong)accountId), saved?.ActiveCharacter));
                            if (profile == MintServerProtocolProfiles.Client165)
                                Logger.Info($"{profile.ClientVersion} GameSDK 登录已处理，已向客户端发送进入游戏通知。");
                            if (subscription != null)
                            {
                                mapWriter = SendMaps(subscription);
                                customDataWriter = SendCustomData(subscription);
                            }
                            break;
                        case GameSdkMessageId.GatewayClientKeepAliveCmd: _ = new FlatTable(payload).UInt32(0); break;
                        default: Logger.Warn($"Unknown GameSDK message {id}"); break;
                    }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (lifetime.IsCancellationRequested) { }
            catch (IOException exception) { Logger.Debug($"GameSDK connection ended: {exception.Message}"); }
            catch (SocketException exception) { Logger.Debug($"GameSDK connection ended: {exception.Message}"); }
            catch (Exception exception) when (exception is InvalidDataException or OverflowException or ArgumentException)
            {
                Logger.Warn($"Invalid GameSDK request: {exception.Message}");
            }
            finally
            {
                lifetime.Cancel();
                subscription?.Dispose();
                if (mapWriter != null)
                {
                    try { await mapWriter; }
                    catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException
                        or InvalidDataException or OverflowException or ArgumentException)
                    { Logger.Debug($"GameSDK map writer ended: {exception.Message}"); }
                }
                if (customDataWriter != null)
                {
                    try { await customDataWriter; }
                    catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException
                        or InvalidDataException or OverflowException or ArgumentException)
                    { Logger.Debug($"GameSDK custom data writer ended: {exception.Message}"); }
                }
            }
        }
    }

    public void ThrowIfFailed()
    {
        if (_accept?.IsFaulted == true) _accept.GetAwaiter().GetResult();
    }

    private long ResolveAccountId(byte[] payload, IPAddress remoteAddress)
    {
        var login = new FlatTable(payload);
        var loginType = login.UInt32(3);
        var userId = login.String(1);
        var token = login.String(2);
        var isEmbeddedAccount = config.NativeAccountLoginEnabled && database != null && loginType is 0 or 1 or 3 && !string.IsNullOrWhiteSpace(userId);
        if (authentication != null)
        {
            if (loginType == 2 && userId != null && token != null)
            {
                if (authentication.AuthorizesGameSdk(userId, token))
                    return long.Parse(userId, System.Globalization.CultureInfo.InvariantCulture);
                if (sdkCredentials != null && sdkCredentials.TryAuthorizeOrBind(userId, token, remoteAddress, out var boundAccountId))
                    return boundAccountId;
            }
            else if (isEmbeddedAccount)
            {
                var embeddedId = database!.EnsureAccountLogin(userId!, token ?? "", config.NativeAccountAutoRegister,
                    config.NativeAccountAcceptAnyPassword, out var created);
                Logger.Info(created
                    ? $"Auto-registered SQLite account #{embeddedId} for embedded login."
                    : $"Authenticated existing SQLite account #{embeddedId} for embedded login.");
                return embeddedId;
            }
            var visibleId = userId is { Length: <= 32 } && userId.All(char.IsAsciiDigit) ? userId : "[non-numeric]";
            var identityHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId ?? ""))).ToLowerInvariant();
            throw new InvalidDataException($"Local native account session was not authenticated (type={loginType}, user={visibleId}, identity length={userId?.Length ?? 0}, identity SHA256={identityHash}, token length={token?.Length ?? 0}).");
        }
        if (database != null && admission != null)
        {
            if (isEmbeddedAccount)
            {
                var embeddedId = database.EnsureAccountLogin(userId!, token ?? "", config.NativeAccountAutoRegister,
                    config.NativeAccountAcceptAnyPassword, out var created);
                Logger.Info(created
                    ? $"Auto-registered SQLite account #{embeddedId} for embedded login."
                    : $"Authenticated existing SQLite account #{embeddedId} for embedded login.");
                return embeddedId;
            }
            return database.EnsureSandboxAccount(string.IsNullOrWhiteSpace(userId) ? "default" : $"{loginType}:{userId}");
        }
        return 0;
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        List<Exception> errors = [];
        try { _accept?.GetAwaiter().GetResult(); } catch (Exception exception) { errors.Add(exception); }
        foreach (var (client, _) in _clients) client.Dispose();
        foreach (var (_, worker) in _clients)
            try { worker.GetAwaiter().GetResult(); } catch (Exception exception) { errors.Add(exception); }
        _stop.Dispose();
        if (errors.Count > 0) throw new AggregateException("GameSDK shutdown failed.", errors);
    }
}
