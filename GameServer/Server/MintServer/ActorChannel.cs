using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.Util;

namespace MintServer.GameServer.Server.MintServer;

public sealed class ActorChannel(uint index, NetworkGuid actor, int incoming, int outgoing)
{
    private static readonly Logger Logger = new("MintServerActor");
    private readonly ChannelState _sequences = new(incoming, outgoing);
    private readonly Dictionary<NetworkGuid, FieldExport> _exports = [];
    private readonly HashSet<NetworkGuid> _mapped = [];
    private readonly HashSet<NetworkGuid> _initial = [];
    private bool _spawnSent;
    private bool _openSent;
    public NetworkGuid Actor { get; } = actor;
    public uint Index { get; } = index;
    public Queue<(NetworkGuid Object, uint Rpc, BitBuffer Data)> IncomingRpcs { get; } = new();

    public void Export(IReadOnlyList<(NetworkGuid Guid, string Path, bool NoLoad)> chain)
    {
        if (chain.Count == 0) return;
        if (!chain[0].NoLoad) _mapped.Add(chain[0].Guid);
        for (var i = 0; i < chain.Count; i++)
        {
            var (guid, path, noLoad) = chain[i];
            var flags = path.Length == 0 ? 2 : 1 | (noLoad ? 2 : 0);
            _exports[guid] = new(guid, i + 1 < chain.Count ? chain[i + 1].Guid : default,
                path, (byte)flags, i == 0);
        }
    }

    public void Receive(MintServerWorld world, Bunch raw)
    {
        var bunch = _sequences.Receive(raw);
        if (bunch == null) return;
        var reader = bunch.Data.Reader();
        if (bunch.HasMappedGuids)
        {
            var count = reader.Read(16);
            for (var i = 0UL; i < count; i++)
            {
                var dependency = new NetworkGuid(reader.Packed());
                if (!world.Objects.ContainsKey(dependency) && string.IsNullOrEmpty(world.Guids.Get(dependency).Path))
                    throw new InvalidDataException("Client action references an unmapped object.");
            }
        }
        while (reader.Remaining > 1)
        {
            var hasProperties = reader.Bit();
            var isActor = reader.Bit();
            var guid = isActor ? world.Actors[Actor].Archetype : new NetworkGuid(reader.Packed());
            var length = checked((int)reader.Packed());
            var payload = reader.Bits(length).Reader();
            if (hasProperties || !world.Objects.TryGetValue(guid, out var value) || value.Layout.MaximumIndex == 1)
            {
                Logger.Warn($"Ignored unsupported client replication block on channel {Index}.");
                continue;
            }
            while (payload.Remaining > 0)
            {
                var rpc = payload.Compressed(value.Layout.MaximumIndex + 1);
                var size = checked((int)payload.Packed());
                IncomingRpcs.Enqueue((guid, rpc, payload.Bits(size)));
            }
        }
    }

    public IReadOnlyList<Bunch> Tick(MintServerWorld world)
    {
        if (_spawnSent && !world.HasChanges(Actor)) return [];
        var data = new BitWriter();
        var mapped = _mapped.Count != 0;
        if (mapped)
        {
            data.Write(16, checked((ushort)_mapped.Count));
            foreach (var guid in _mapped) data.Packed(guid.Value);
            _mapped.Clear();
        }
        if (!_spawnSent) { ReplicationPackets.WriteSpawn(data, world.Actors[Actor]); _spawnSent = true; }
        WriteObjects(data, Actor, world);
        var output = ExportBunches();
        var reader = data.Buffer.Reader();
        while (reader.Remaining > 0)
        {
            var count = Math.Min(reader.Remaining, Bunch.MaximumDataBits);
            output.Add(new Bunch { HasMappedGuids = mapped, Data = reader.Bits(count) });
        }
        for (var i = 0; i < output.Count; i++)
        {
            output[i] = output[i] with
            {
                Reliable = true, Partial = output.Count > 1, PartialInitial = output.Count > 1 && i == 0,
                PartialFinal = output.Count > 1 && i == output.Count - 1,
                Control = !_openSent && i == 0, Open = !_openSent && i == 0,
                ChannelIndex = Index, Name = new(102, null), Sequence = _sequences.NextOutgoing()
            };
        }
        _openSent |= output.Count > 0;
        return output;
    }

    private void WriteObjects(BitWriter writer, NetworkGuid guid, MintServerWorld world)
    {
        var value = world.Objects[guid];
        var archetype = world.Actors[Actor].Archetype;
        if ((Actor != guid || guid == archetype) && (value.Layout.HasProperties || value.Rpcs.Count != 0 || guid.Dynamic))
        {
            ReplicationPackets.WriteObject(writer, guid, value, guid == archetype, _initial.Add(guid));
            value.Layout.Acknowledge(); value.Rpcs.Clear();
        }
        foreach (var child in value.Children) WriteObjects(writer, child, world);
    }

    private List<Bunch> ExportBunches()
    {
        List<Bunch> result = [];
        var pending = _exports.Values.Where(value => value.Encode).Select(value => value.Guid).ToList();
        while (pending.Count != 0)
        {
            List<NetworkGuid> group = [];
            BitBuffer buffer = default;
            foreach (var guid in pending)
            {
                group.Add(guid);
                var candidate = EncodeExports(group);
                if (candidate.Length > Bunch.MaximumDataBits)
                {
                    group.RemoveAt(group.Count - 1);
                    if (group.Count == 0) throw new InvalidDataException("Single GUID export exceeds the packet limit.");
                    break;
                }
                buffer = candidate;
            }
            result.Add(new Bunch { HasExports = true, Data = buffer });
            foreach (var guid in group) pending.Remove(guid);
        }
        _exports.Clear();
        return result;
    }

    private BitBuffer EncodeExports(IReadOnlyList<NetworkGuid> guids)
    {
        var writer = new BitWriter();
        writer.Bit(false); writer.U32((uint)guids.Count);
        foreach (var guid in guids) { writer.Packed(guid.Value); _exports[guid].Write(writer, _exports); }
        return writer.Buffer;
    }
}
