namespace MintServer.NteProtocol.Wire;

public readonly record struct CurrentPackedMovement(float Timestamp, UnrealVector Location, byte MovementMode)
{
    private const int MaximumPayloadBits = 4096;
    public UnrealRotation Rotation { get; init; }
    public UnrealVector Velocity { get; init; }
    public UnrealVector Acceleration { get; init; }
    public UnrealRotation ControlRotation { get; init; }
    public byte CompressedFlags { get; init; }
    public NetworkGuid MovementBase { get; init; }
    public UnrealName? BaseBone { get; init; }

    public static CurrentPackedMovement Read(BitReader reader)
    {
        if (!reader.Bit())
        {
            throw new InvalidDataException("Packed move parameter is absent.");
        }
        var length = reader.Packed();
        if (length == 0 || length > MaximumPayloadBits || length != reader.Remaining)
        {
            throw new InvalidDataException("Invalid packed move bit count.");
        }
        var move = ReadMove(reader);
        if (reader.Bit())
        {
            _ = reader.Bit(); // Dual hybrid root motion.
            _ = ReadMove(reader);
        }
        if (reader.Bit())
        {
            _ = ReadMove(reader);
        }
        _ = reader.Bit(); // Disable combined scoped move.
        if (reader.Remaining != 0)
        {
            throw new InvalidDataException("Unsupported packed move extension.");
        }
        return move;
    }

    private static CurrentPackedMovement ReadMove(BitReader reader)
    {
        // FHTCharacterNetworkMoveData::Serialize (HTGame 0x7f290f0) prepends saved rotation
        // and quantized velocity before calling FCharacterNetworkMoveData::Serialize (0x40e3b20).
        var savedRotation = reader.Rotation();
        var velocity = reader.PackedVector(10);
        var time = reader.F32();
        var acceleration = reader.PackedVector(10);
        var location = reader.PackedVector(100);
        var rotation = reader.Rotation();
        var flags = reader.Bit() ? (byte)reader.Read(8) : (byte)0;
        var hasBase = reader.Bit();
        var movementBase = hasBase ? new NetworkGuid(reader.Packed()) : default;
        UnrealName? bone = null;
        if (reader.Bit())
        {
            // Keep the suffix instead of silently treating Bone_1 as Bone.
            if (reader.Bit()) bone = new UnrealName(reader.Packed(), null);
            else
            {
                var name = reader.String();
                if (reader.U32() != 0 || name.Length is 0 or > 128)
                    throw new InvalidDataException("Unsupported movement base bone name.");
                bone = UnrealName.Custom(name);
            }
        }
        var mode = reader.Bit() ? (byte)reader.Read(8) : (byte)1;
        if (!float.IsFinite(time) || time <= 0 || !IsFinite(velocity) || !IsFinite(acceleration) || !IsFinite(location)
            || bone != null && !movementBase.Valid)
        {
            throw new InvalidDataException("Invalid packed move timestamp or vector.");
        }
        return new(time, location, mode)
        {
            Rotation = savedRotation, Velocity = velocity,
            Acceleration = acceleration, ControlRotation = rotation, CompressedFlags = flags, MovementBase = movementBase, BaseBone = bone
        };
    }

    private static bool IsFinite(UnrealVector vector) =>
        double.IsFinite(vector.X) && double.IsFinite(vector.Y) && double.IsFinite(vector.Z);
}
