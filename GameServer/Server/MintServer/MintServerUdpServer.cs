using System.Buffers;
using System.Numerics;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using MintServer.Configuration;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.Util;

namespace MintServer.GameServer.Server.MintServer;

public sealed class MintServerUdpServer(MintServerConfiguration config, GameAssets assets, IPlayerStore? database = null,
    GameAdmission? admission = null, GameSdkMapDelivery? mapDelivery = null) : IDisposable
{
    private static readonly Logger Logger = new("MintServerUDP");
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMilliseconds(50);
    private readonly StatelessHandshake _handshake = new(MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled));
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly AutoResetEvent _worldWake = new(false);
    private readonly Channel<QueuedDatagram> _packets = Channel.CreateBounded<QueuedDatagram>(
        new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false });
    private readonly Dictionary<MintServerSessionId, MintServerSession> _sessions = [];
    private readonly GameWorld _gameWorld = new(assets, config);
    private Thread? _receive;
    private Thread? _io;
    private volatile bool _stopping;
    private volatile Exception? _failure;
    private readonly Channel<QueuedCommand> _commands = Channel.CreateBounded<QueuedCommand>(
        new BoundedChannelOptions(64) { SingleReader = true, AllowSynchronousContinuations = false });
    private sealed record QueuedCommand(Func<IReadOnlyCollection<MintServerSession>, string> Execute, TaskCompletionSource<string> Completion);
    private sealed record QueuedDatagram(byte[] Buffer, int Count, IPEndPoint Remote);

    public Task<string> ExecuteCommandAsync(Func<IReadOnlyCollection<MintServerSession>, string> execute)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_receive == null || _stopping || !_commands.Writer.TryWrite(new(execute, completion)))
            completion.SetException(new InvalidOperationException("World command queue is full or the UDP server is stopped."));
        else _worldWake.Set();
        return completion.Task;
    }

    public void Start()
    {
        RpcDispatcher.ValidateRoutes();
        _socket.Bind(MintServerConfiguration.Endpoint(config.UdpAddress));
        _receive = new Thread(WorldLoop) { IsBackground = true, Name = "MintServer world loop" };
        _io = new Thread(IoLoop) { IsBackground = true, Name = "MintServer UDP I/O" };
        _receive.Start();
        _io.Start();
    }

    private void IoLoop()
    {
        try
        {
            while (!_stopping)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(65535);
                var queued = false;
                try
                {
                    EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    int count;
                    try
                    {
                        count = _socket.ReceiveFrom(buffer, 0, 65535, SocketFlags.None, ref remote);
                    }
                    catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        continue;
                    }
                    if (count is < 1 or > 1200 || remote is not IPEndPoint endpoint) continue;
                    if (_packets.Writer.TryWrite(new(buffer, count, endpoint)))
                    {
                        queued = true;
                        _worldWake.Set();
                    }
                }
                finally
                {
                    if (!queued) ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
        catch (Exception exception) when (_stopping && exception is (SocketException or ObjectDisposedException)) { }
        catch (Exception exception)
        {
            _failure = exception;
            Logger.Error("MintServer UDP I/O loop failed", exception);
            _stopping = true;
            _worldWake.Set();
        }
        finally
        {
            _packets.Writer.TryComplete();
            _worldWake.Set();
        }
    }

    private void WorldLoop()
    {
        var lastMaintenance = Stopwatch.GetTimestamp();
        try
        {
            while (!_stopping)
            {
                DrainCommands();
                var processed = 0;
                while (processed < 256 && _packets.Reader.TryRead(out var packet))
                {
                    try
                    {
                        Receive(packet.Buffer, packet.Count, packet.Remote);
                    }
                    catch (Exception exception) when (exception is InvalidDataException or OverflowException or ArgumentException)
                    {
                        Logger.Warn($"Invalid UDP packet from {packet.Remote}: {exception.Message}");
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(packet.Buffer);
                    }
                    processed++;
                    if (Stopwatch.GetElapsedTime(lastMaintenance) >= MaintenanceInterval)
                    {
                        MaintainSessions();
                        lastMaintenance = Stopwatch.GetTimestamp();
                    }
                }

                if (_stopping) break;
                if (Stopwatch.GetElapsedTime(lastMaintenance) >= MaintenanceInterval)
                {
                    MaintainSessions();
                    lastMaintenance = Stopwatch.GetTimestamp();
                }
                if (_packets.Reader.TryPeek(out _) || _commands.Reader.TryPeek(out _)) continue;

                var untilMaintenance = MaintenanceInterval - Stopwatch.GetElapsedTime(lastMaintenance);
                var timeout = Math.Clamp((int)Math.Ceiling(untilMaintenance.TotalMilliseconds), 1, 50);
                _worldWake.WaitOne(timeout);
            }
        }
        catch (Exception exception)
        {
            _failure = exception;
            Logger.Error("MintServer world loop failed", exception);
            _stopping = true;
            _socket.Dispose();
        }
        finally
        {
            _commands.Writer.TryComplete();
            while (_commands.Reader.TryRead(out var command))
                command.Completion.TrySetException(new InvalidOperationException("The UDP server stopped before executing the command."));
            ReturnPendingPackets();
            foreach (var session in _sessions.Values) session.Dispose();
            _sessions.Clear();
            _worldWake.Set();
        }
    }

    private void ReturnPendingPackets()
    {
        while (_packets.Reader.TryRead(out var packet))
            ArrayPool<byte>.Shared.Return(packet.Buffer);
    }
    private void MaintainSessions()
    {
        foreach (var session in _sessions.Values)
        {
            var teleportExpired = session.World.Player.ExpireTeleport();
            // This also runs without incoming packets, so the final stationary sample is saved.
            session.World.Player.CheckpointPosition();
            var combatChanged = session.World.TickCombat();
            var recordsChanged = session.TickRecords();
            if (teleportExpired || combatChanged || recordsChanged)
            {
                session.Tick();
                session.Connection.Flush();
            }
        }
        var threshold = DateTimeOffset.UtcNow.AddSeconds(-config.SessionIdleSeconds);
        foreach (var id in _sessions.Where(pair => pair.Value.Connection.LastReceive < threshold).Select(pair => pair.Key).ToArray())
        {
            _sessions[id].Dispose();
            _sessions.Remove(id);
        }
    }

    private void DrainCommands()
    {
        while (_commands.Reader.TryRead(out var command))
        {
            try
            {
                var result = command.Execute(_sessions.Values.ToArray());
                foreach (var session in _sessions.Values)
                {
                    session.Tick();
                    session.Connection.Flush();
                }
                command.Completion.TrySetResult(result);
            }
            catch (Exception exception)
            {
                command.Completion.TrySetException(exception);
            }
        }
    }

    private void Receive(byte[] data, int count, IPEndPoint remote)
    {
        var reader = new BitReader(data, checked(count * 8));
        var id = new MintServerSessionId((byte)reader.Read(2), (byte)reader.Read(3), remote);
        if (reader.Bit())
        {
            var reply = _handshake.Receive(id, reader);
            if (reply == null) return;
            _socket.SendTo(reply.Data, remote);
            if (reply.ServerSequence is { } outgoing && reply.ClientSequence is { } incoming && !_sessions.ContainsKey(id))
            {
                var connection = new MintServerConnection(id, outgoing, incoming, bytes => _socket.SendTo(bytes, remote));
                var world = new MintServerWorld(assets, config, database, admission, new PlayerPacketProjection(), _gameWorld);
                world.AttachMapDelivery(mapDelivery);
                _sessions.Add(id, new MintServerSession(connection, world, _sessions.Values));
                Logger.Debug($"UDP handshake established for {id.Remote}; session={id.Session}, client={id.Client}.");
            }
            return;
        }
        if (count <= 12 || !_sessions.TryGetValue(id, out var session)) return;
        // Two outer termination bits are emitted by the reference transport.
        var terminator = data[count - 1];
        if (terminator == 0) throw new InvalidDataException("Missing Unreal termination bit.");
        var terminatedLength = checked((count - 1) * 8 + BitOperations.Log2((uint)terminator));
        var payload = new BitReader(data, terminatedLength - 1) { Position = reader.Position };
        session.Receive(payload);
        session.Tick();
        if (session.CloseRequested)
        {
            session.Dispose();
            _sessions.Remove(id);
            return;
        }
        session.Connection.Flush();
    }

    public void ThrowIfFailed()
    {
        if (_failure is { } failure) throw new IOException("MintServer UDP service failed.", failure);
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _commands.Writer.TryComplete();
        _worldWake.Set();
        _socket.Dispose();
        _io?.Join();
        _receive?.Join();
        _worldWake.Dispose();
        ThrowIfFailed();
    }
}
