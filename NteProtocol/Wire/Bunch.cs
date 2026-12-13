namespace MintServer.NteProtocol.Wire;

public sealed record Bunch
{
    public const int MaximumDataBits = 7616;
    public bool Control { get; init; }
    public bool Open { get; init; }
    public bool Close { get; init; }
    public uint CloseReason { get; init; }
    public bool ReplicationPaused { get; init; }
    public bool Reliable { get; init; }
    public uint ChannelIndex { get; init; }
    public bool HasExports { get; init; }
    public bool HasMappedGuids { get; init; }
    public bool Partial { get; init; }
    public int Sequence { get; init; }
    public bool PartialInitial { get; init; }
    public bool PartialFinal { get; init; }
    public UnrealName Name { get; init; }
    public BitBuffer Data { get; init; } = new([], 0);

    public void Encode(BitWriter writer)
    {
        writer.Bit(Control);
        if (Control)
        {
            writer.Bit(Open); writer.Bit(Close);
            if (Close) writer.Write(4, CloseReason);
        }
        writer.Bit(ReplicationPaused); writer.Bit(Reliable);
        writer.Packed(ChannelIndex);
        writer.Bit(HasExports); writer.Bit(HasMappedGuids); writer.Bit(Partial);
        if (Reliable) writer.Write(10, (uint)Sequence);
        if (Partial) { writer.Bit(PartialInitial); writer.Bit(false); writer.Bit(PartialFinal); }
        if (Reliable || Open) writer.Name(Name);
        if (Data.Length > 8191) throw new InvalidDataException("Bunch requires fragmentation.");
        writer.Write(13, (uint)Data.Length);
        writer.Bits(Data);
    }

    public static Bunch Decode(BitReader reader, int packetId)
    {
        var control = reader.Bit();
        var open = control && reader.Bit();
        var close = control && reader.Bit();
        var reason = close ? (uint)reader.Read(4) : 0;
        var paused = reader.Bit();
        var reliable = reader.Bit();
        var index = reader.Packed();
        var exports = reader.Bit();
        var mapped = reader.Bit();
        var partial = reader.Bit();
        var sequence = reliable ? (int)reader.Read(10) : partial ? packetId : 0;
        var initial = partial && reader.Bit();
        if (partial && reader.Bit()) throw new InvalidDataException("Custom partial exports are unsupported by fadia-rs.");
        var final = partial && reader.Bit();
        var name = reliable || open ? reader.Name() : default;
        var bits = (int)reader.Read(13);
        return new Bunch
        {
            Control = control, Open = open, Close = close, CloseReason = reason,
            ReplicationPaused = paused, Reliable = reliable, ChannelIndex = index,
            HasExports = exports, HasMappedGuids = mapped, Partial = partial, Sequence = sequence,
            PartialInitial = initial, PartialFinal = final, Name = name, Data = reader.Bits(bits)
        };
    }
}
