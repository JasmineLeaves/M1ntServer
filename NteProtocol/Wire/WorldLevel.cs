namespace MintServer.NteProtocol.Wire;

public sealed record WorldLevelRequest(int MessageType, IReadOnlyList<ParameterWrapperEntry> Arguments);

public static class WorldLevelWire
{
    public static WorldLevelRequest Read(BitReader reader)
    {
        // Non-bool RPC parameters use the native bHasParam bit. The second
        // parameter is FParameterWrapperArray and has its own presence bit.
        var messageType = reader.Bit() ? unchecked((int)reader.U32()) : 0;
        var arguments = SocialAndGachaWire.ReadWrapperArray(reader, maxCount: 8);
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerWorldLevelRPC.");
        return new(messageType, arguments);
    }
}
