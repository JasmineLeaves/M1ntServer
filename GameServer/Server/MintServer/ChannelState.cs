using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.MintServer;

public sealed class ChannelState(int incoming, int outgoing)
{
    private int _incoming = incoming;
    private int _outgoing = outgoing;
    private readonly Dictionary<int, Bunch> _partials = [];
    public int NextOutgoing() => _outgoing = (_outgoing + 1) & 1023;

    public Bunch? Receive(Bunch bunch)
    {
        if (bunch.Data.Length == 0 || bunch.HasExports) return null;
        if (!bunch.Reliable) return bunch.Partial ? null : bunch;
        var delta = (bunch.Sequence - _incoming) & 1023;
        if (delta is 0 or >= 512) return null;
        if (!bunch.Partial) { _incoming = bunch.Sequence; return bunch; }
        if (_partials.Count >= 512 && !_partials.ContainsKey(bunch.Sequence))
            throw new InvalidDataException("Too many pending partial bunches.");
        _partials[bunch.Sequence] = bunch;
        foreach (var first in _partials.Values.Where(value => value.PartialInitial).OrderBy(value => (value.Sequence - _incoming) & 1023))
        {
            var sequence = first.Sequence;
            var data = new BitWriter();
            List<int> used = [];
            for (var i = 0; i < 512 && _partials.TryGetValue(sequence, out var part); i++, sequence = (sequence + 1) & 1023)
            {
                used.Add(sequence); data.Bits(part.Data);
                if (!part.PartialFinal) continue;
                foreach (var key in used) _partials.Remove(key);
                _incoming = sequence;
                return first with { Partial = false, Data = data.Buffer, Sequence = sequence };
            }
        }
        return null;
    }
}
