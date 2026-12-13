using System.Buffers.Binary;
using System.Text;

namespace MintServer.NteProtocol.Wire;

public enum MailOperation { Delete = 2, Star = 3, Unstar = 4, Read = 5, Claim = 6, ClaimAll = 7, DeleteRead = 8 }
public sealed record MailRequest(MailOperation Operation, string? Id);

/// <summary>Reflected FHottaRpcMessage and its native FString parameter archive.</summary>
public static class MailWire
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(false, false, true);

    public static MailRequest Read(BitReader reader)
    {
        if (!reader.Bit()) throw new InvalidDataException("Missing mail message.");
        var count = reader.Read(16);
        if (count > 1) throw new InvalidDataException("Unexpected mail parameter count.");
        string? id = null;
        if (count == 1)
        {
            if (reader.Read(6) != 14) throw new InvalidDataException("Mail ID must be a String wrapper.");
            var name = reader.Name();
            if (name.Text != null || name.Index != 0) throw new InvalidDataException("Unexpected mail custom type.");
            var length = checked((int)reader.Read(16));
            if (length is < 5 or > 262) throw new InvalidDataException("Mail ID archive exceeds its bound.");
            id = ReadString(reader.Bytes(length));
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128
                || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
                throw new InvalidDataException("Invalid mail ID.");
        }
        if (reader.U32() != 0) throw new InvalidDataException("Mail read index must be zero.");
        var operation = (MailOperation)reader.U32();
        if (!Enum.IsDefined(operation) || (operation is MailOperation.ClaimAll or MailOperation.DeleteRead) != (count == 0))
            throw new InvalidDataException("Unknown mail operation or invalid parameters.");
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing mail data.");
        return new(operation, id);
    }

    private static string ReadString(byte[] bytes)
    {
        var count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (count is 0 or int.MinValue || Math.Abs((long)count) > 129)
            throw new InvalidDataException("Invalid mail FString length.");
        var wide = count < 0;
        var size = checked(Math.Abs(count) * (wide ? 2 : 1));
        if (bytes.Length != size + 4 || bytes[^1] != 0 || (wide && bytes[^2] != 0))
            throw new InvalidDataException("Invalid mail FString terminator or size.");
        try
        {
            var value = (wide ? StrictUtf16 : StrictUtf8).GetString(bytes, 4, size - (wide ? 2 : 1));
            if (value.Contains('\0')) throw new InvalidDataException("Embedded mail ID terminator.");
            return value;
        }
        catch (DecoderFallbackException exception) { throw new InvalidDataException("Invalid mail ID encoding.", exception); }
    }
}
