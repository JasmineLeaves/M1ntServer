namespace MintServer.NteProtocol.Wire;

/// <summary>14-bit packet sequence and 256-bit cumulative delivery history.</summary>
public sealed class PacketNotify
{
    private readonly Queue<(int Out, int In)> _records = new();
    private readonly uint[] _history = new uint[8];
    private int _inSequence;
    private int _inAck;
    private int _inAckAck;
    private int _outSequence;
    private int _outAck;
    private int _waiting;
    private int _writtenInAck;

    public PacketNotify(int incoming, int outgoing)
    {
        _inSequence = _inAck = _inAckAck = incoming & 16383;
        _outSequence = outgoing & 16383;
        _outAck = _waiting = (outgoing - 1) & 16383;
    }

    public static int Difference(int a, int b) => (a - b) & 16383;
    public static bool Newer(int a, int b) => Difference(a, b) is > 0 and < 8192;
    public int PendingRecords => _records.Count;
    public int OutgoingSequence => _outSequence;
    public int HistoryLength => _inAck == _inAckAck || Newer(_inAck, _inAckAck)
        ? Math.Min(Difference(_inAck, _inAckAck), 256) : 256;

    public NotificationHeader ReadHeader(BitReader reader)
    {
        var header = reader.U32();
        var count = (int)(header & 15) + 1;
        if (count > 8) throw new InvalidDataException("Unsupported packet history length.");
        var history = new uint[count];
        for (var i = 0; i < count; i++) history[i] = reader.U32();
        return new((int)(header >> 18), (int)((header >> 4) & 16383), history);
    }

    public int SequenceDelta(NotificationHeader header) => Newer(header.Sequence, _inSequence)
        && (header.Ack == _outAck || Newer(header.Ack, _outAck)) && Newer(_outSequence, header.Ack)
        ? Difference(header.Sequence, _inSequence) : 0;

    public void Receive(NotificationHeader header)
    {
        if (Newer(header.Ack, _outAck))
        {
            var newAckAck = _inAckAck;
            while (_records.TryPeek(out var record) && (record.Out == header.Ack || Newer(header.Ack, record.Out)))
            {
                _records.Dequeue();
                if (record.Out == header.Ack) { newAckAck = record.In; break; }
            }
            if ((header.History[0] & 1) != 0 && Newer(newAckAck, _inAckAck)) _inAckAck = newAckAck;
            _outAck = header.Ack;
            if (Newer(_outAck, _waiting)) _waiting = _outAck;
        }
        if (!Newer(_waiting, _outAck) && !(header.Sequence == _inAckAck ||
            Newer(header.Sequence, _inAckAck) && Difference(header.Sequence, _inAckAck) <= 256))
        {
            var hasAck = Enumerable.Range(0, HistoryLength).Any(i => (_history[i / 32] & (1U << (i % 32))) != 0);
            if (hasAck) _waiting = _outSequence;
            else _inAckAck = (header.Sequence - 1) & 16383;
        }
        _inSequence = header.Sequence;
        Acknowledge(header.Sequence);
    }

    public void Acknowledge(int sequence)
    {
        while (Newer(sequence, _inAck))
        {
            _inAck = (_inAck + 1) & 16383;
            uint carry = _inAck == sequence ? 1U : 0;
            for (var i = 0; i < _history.Length; i++)
            {
                var next = _history[i] >> 31;
                _history[i] = (_history[i] << 1) | carry;
                carry = next;
            }
        }
    }

    public void WriteHeader(BitWriter writer)
    {
        var words = Math.Clamp((HistoryLength + 31) / 32, 1, 8);
        writer.U32((uint)(_outSequence << 18 | _inAck << 4 | (words - 1)));
        for (var i = 0; i < words; i++) writer.U32(_history[i]);
        _writtenInAck = _inAck;
    }

    public void Commit()
    {
        _records.Enqueue((_outSequence, _writtenInAck));
        _outSequence = (_outSequence + 1) & 16383;
    }
}

public sealed record NotificationHeader(int Sequence, int Ack, uint[] History);
