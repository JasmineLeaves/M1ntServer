using MintServer.NteProtocol.Wire;
using MintServer.NteProtocol.Unreal;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.Packet.Recv;

namespace MintServer.GameServer.Server.MintServer;

public sealed class MintServerConnection
{
    private readonly PacketNotify _notify;
    private readonly ChannelState _control;
    private readonly int _initialIncoming;
    private readonly int _initialOutgoing;
    private readonly Queue<(BitBuffer Data, bool TrackDelivery)> _send = new();
    private readonly HashSet<int> _deliveryPackets = [];
    private readonly Action<byte[]> _output;
    public MintServerSessionId Id { get; }
    public SortedDictionary<uint, ActorChannel> Channels { get; } = [];
    public NetworkGuid Controller { get; set; }
    public bool HasPendingSends => _send.Count > 0;
    public string? UniqueId { get; set; }
    public uint NetSpeed { get; set; }
    public DateTimeOffset LastReceive { get; set; } = DateTimeOffset.UtcNow;

    public MintServerConnection(MintServerSessionId id, int outgoing, int incoming, Action<byte[]> output)
    {
        Id = id;
        _notify = new(incoming, outgoing);
        _initialIncoming = incoming & 1023; _initialOutgoing = outgoing & 1023;
        _control = new(_initialIncoming, _initialOutgoing);
        _output = output;
    }

    public bool Receive(MintServerSession session, BitReader reader)
    {
        LastReceive = DateTimeOffset.UtcNow;
        var header = _notify.ReadHeader(reader);
        if (_notify.SequenceDelta(header) == 0) return false;
        _notify.Receive(header);
        if (reader.Bit()) { _ = reader.Read(10); _ = reader.Bit(); }
        while (reader.Remaining > 0)
        {
            var bunch = Bunch.Decode(reader, header.Sequence);
            if (bunch.ChannelIndex == 0)
            {
                var complete = _control.Receive(bunch);
                if (complete != null) ControlDispatcher.Dispatch(session, complete.Data.Reader());
            }
            else if (Channels.TryGetValue(bunch.ChannelIndex, out var channel)) channel.Receive(session.World, bunch);
        }
        return ConfirmTrackedDelivery(header);
    }

    private bool ConfirmTrackedDelivery(NotificationHeader header)
    {
        if (_deliveryPackets.Count == 0) return false;

        // A partial bunch needs every fragment. A gap in ACK history leaves the batch unconfirmed.
        foreach (var sequence in _deliveryPackets)
        {
            if (PacketNotify.Newer(sequence, header.Ack)) continue;
            var offset = PacketNotify.Difference(header.Ack, sequence);
            if (offset / 32 >= header.History.Length || (header.History[offset / 32] & (1U << (offset % 32))) == 0)
            {
                _deliveryPackets.Clear();
                return false;
            }
        }
        _deliveryPackets.RemoveWhere(sequence => !PacketNotify.Newer(sequence, header.Ack));
        return _deliveryPackets.Count == 0;
    }

    public void DispatchIncomingRpcs(MintServerSession session)
    {
        foreach (var channel in Channels.Values.ToArray())
        {
            while (channel.IncomingRpcs.TryDequeue(out var rpc))
            {
                RpcDispatcher.Dispatch(session, channel.Actor, rpc.Object, rpc.Rpc, rpc.Data.Reader());
            }
        }
    }

    public void Open(uint index, NetworkGuid actor, MintServerWorld world)
    {
        var channel = new ActorChannel(index, actor, _initialIncoming, _initialOutgoing);
        Channels.Add(index, channel);
        world.ExportForChannel(actor, channel);
    }

    public void SendControl(ControlMessageId type, Action<BitWriter>? build = null)
    {
        var writer = new BitWriter();
        writer.Write(8, (byte)type); build?.Invoke(writer);
        Queue(new Bunch { Reliable = true, ChannelIndex = 0, Sequence = _control.NextOutgoing(),
            Name = new(255, null), Data = writer.Buffer });
    }

    public void Queue(Bunch bunch, bool trackDelivery = false)
    {
        var writer = new BitWriter(); bunch.Encode(writer); _send.Enqueue((writer.Buffer, trackDelivery));
    }

    public void Flush()
    {
        var burst = 0;
        do
        {
            var writer = new BitWriter();
            writer.Write(2, Id.Session); writer.Write(3, Id.Client); writer.Bit(false);
            var sequence = _notify.OutgoingSequence;
            _notify.WriteHeader(writer); _notify.Commit();
            writer.Bit(true); writer.Write(10, 0); writer.Bit(true); writer.Write(8, 0);
            if (_send.TryDequeue(out var queued))
            {
                writer.Bits(queued.Data);
                if (queued.TrackDelivery) _deliveryPackets.Add(sequence);
            }
            // fadia-rs terminates the outgoing packet twice; the receiver drops both.
            writer.Bit(true);
            _output(writer.Terminate());
            // 1.5.14 onboarding bursts (inventory + 190/300x111 + state deltas) can
            // overflow the client's UDP receive buffer and lose reliable bunches
            // (observed: Channel[5] Seq 320 missing, ready delta 330 queued forever).
            // fadia-rs paces its join stream; keep 4 packets per millisecond here.
            if (++burst % 4 == 0 && _send.Count > 0) System.Threading.Thread.Sleep(1);
        } while (_send.Count > 0);
    }
}
