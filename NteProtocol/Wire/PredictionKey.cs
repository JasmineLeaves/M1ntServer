namespace MintServer.NteProtocol.Wire;

/// <summary>Prediction keys for the observed EngineNetworkVersion 42 connection.</summary>
public readonly record struct CurrentPredictionKey(short Current, bool IsServerInitiated)
{
    public bool IsValid => Current > 0;

    public static CurrentPredictionKey Read(BitReader reader)
    {
        var hasKey = reader.Bit();
        var serverInitiated = reader.Bit();
        var current = hasKey ? unchecked((short)reader.Read(16)) : (short)0;
        if (hasKey && current <= 0)
        {
            throw new InvalidDataException("A present prediction key must be positive.");
        }
        return new(current, serverInitiated);
    }

    public void Write(BitWriter writer)
    {
        if (Current < 0)
        {
            throw new InvalidDataException("Prediction keys cannot be negative.");
        }
        // The native serializer omits Base and its presence bit from version 34.
        writer.Bit(IsValid);
        writer.Bit(IsServerInitiated);
        if (IsValid)
        {
            writer.Write(16, unchecked((ushort)Current));
        }
    }
}
