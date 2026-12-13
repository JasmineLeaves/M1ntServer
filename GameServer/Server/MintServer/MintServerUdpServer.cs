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
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.Util;

namespace MintServer.GameServer.Server.MintServer;

public sealed class MintServerUdpServer(MintServerConfiguration config, GameAssets assets, MintServerDatabase? database = null,
    GameAdmission? admission = null, GameSdkMapDelivery? mapDelivery = null) : IDisposable
{
    private static readonly Logger Logger = new("MintServerUDP");
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMilliseconds(50);
    private readonly StatelessHandshake _handshake = new(MintServerProtocolProfiles.Select(config.ProtocolProfile, config.NativeLoginEnabled));
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Dictionary<MintServerSessionId, MintServerSession> _sessions = [];
    private Thread? _receive;
    private volatile bool _stopping;
    private volatile Exception? _failure;
    private readonly Channel<QueuedCommand> _commands = Channel.CreateBounded<QueuedCommand>(
        new BoundedChannelOptions(64) { SingleReader = true, AllowSynchronousContinuations = false });
    private sealed record QueuedCommand(Func<IReadOnlyCollection<MintServerSession>, string> Execute, TaskCompletionSource<string> Completion);

    public Task<string> ExecuteCommandAsync(Func<IReadOnlyCollection<MintServerSession>, string> execute)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_receive == null || _stopping || !_commands.Writer.TryWrite(new(execute, completion)))
            completion.SetException(new InvalidOperationException("World command queue is full or the UDP server is stopped."));
        return completion.Task;
    }

    public void Start()
    {
        _socket.Bind(MintServerConfiguration.Endpoint(config.UdpAddress));
        _receive = new Thread(ReceiveLoop) { IsBackground = true, Name = "MintServer world/UDP" };
        _receive.Start();
    }

    private void ReceiveLoop()
    {
        var buffer = new byte[65535];
        var lastMaintenance = Stopwatch.GetTimestamp();
        try
        {
            while (!_stopping)
            {
                DrainCommands();
                if (_stopping) break;

                // Keep maintenance on the receive thread even when the socket stays readable.
                var elapsed = Stopwatch.GetElapsedTime(lastMaintenance);
                if (elapsed >= MaintenanceInterval)
                {
                    MaintainSessions();
                    lastMaintenance = Stopwatch.GetTimestamp();
                    elapsed = TimeSpan.Zero;
                }

                if (!_socket.Poll(MaintenanceInterval - elapsed, SelectMode.SelectRead)) continue;
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                int count;
                try
                {
                    count = _socket.ReceiveFrom(buffer, ref remote);
                }
                catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // A departed UDP peer may return an ICMP port error on the shared socket.
                    // Other sessions must keep running; idle cleanup owns their final checkpoint.
                    continue;
                }
                if (count is < 1 or > 1200) continue;
                try { Receive(buffer.AsSpan(0, count).ToArray(), (IPEndPoint)remote); }
                catch (Exception exception) when (exception is InvalidDataException or OverflowException or ArgumentException)
                {
                    Logger.Warn($"Invalid UDP packet from {remote}: {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (_stopping && exception is SocketException or ObjectDisposedException) { }
        catch (Exception exception) { _failure = exception; Logger.Error("MintServer receive loop failed", exception); }
        finally
        {
            _commands.Writer.TryComplete();
            while (_commands.Reader.TryRead(out var command))
                command.Completion.TrySetException(new InvalidOperationException("The UDP server stopped before executing the command."));
            foreach (var session in _sessions.Values) session.Dispose();
            _sessions.Clear();
        }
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

    private void Receive(byte[] data, IPEndPoint remote)
    {
        var reader = new BitReader(data);
        var id = new MintServerSessionId((byte)reader.Read(2), (byte)reader.Read(3), remote);
        if (reader.Bit())
        {
            var reply = _handshake.Receive(id, reader);
            if (reply == null) return;
            _socket.SendTo(reply.Data, remote);
            if (reply.ServerSequence is { } outgoing && reply.ClientSequence is { } incoming && !_sessions.ContainsKey(id))
            {
                var connection = new MintServerConnection(id, outgoing, incoming, bytes => _socket.SendTo(bytes, remote));
                var world = new MintServerWorld(assets, config, database, admission, new PlayerPacketProjection());
                world.AttachMapDelivery(mapDelivery);
                _sessions.Add(id, new MintServerSession(connection, world));
                Logger.Debug($"UDP handshake established for {id.Remote}; session={id.Session}, client={id.Client}.");
            }
            return;
        }
        if (data.Length <= 12 || !_sessions.TryGetValue(id, out var session)) return;
        // Two outer termination bits are emitted by the reference transport.
        var terminated = BitBuffer.FromTerminated(data);
        var payload = new BitReader(data, terminated.Length - 1) { Position = reader.Position };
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
        _socket.Dispose();
        _receive?.Join();
        ThrowIfFailed();
    }
}
