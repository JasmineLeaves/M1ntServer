using System.Numerics;
using System.Text;

namespace MintServer.NteProtocol.Wire;

/// <summary>Little-endian, least-significant-bit first Unreal wire encoding.</summary>
public sealed class BitReader(byte[] data, int? bitLength = null)
{
    public int Position { get; set; }
    public int Length { get; } = bitLength ?? checked(data.Length * 8);
    public int Remaining => Length - Position;

    public ulong Read(int count)
    {
        if (count is < 0 or > 64 || Position < 0 || count > Remaining)
            throw new InvalidDataException("Truncated Unreal bit stream.");
        ulong value = 0;
        for (var i = 0; i < count; i++, Position++)
            value |= (ulong)((data[Position / 8] >> (Position % 8)) & 1) << i;
        return value;
    }

    public bool Bit() => Read(1) != 0;
    public uint U32() => (uint)Read(32);
    public double F64() => BitConverter.UInt64BitsToDouble(Read(64));
    public float F32() => BitConverter.UInt32BitsToSingle((uint)Read(32));
    public byte[] Bytes(int count)
    {
        if (count < 0 || count > Remaining / 8) throw new InvalidDataException("Truncated byte array.");
        var value = new byte[count];
        for (var i = 0; i < count; i++) value[i] = (byte)Read(8);
        return value;
    }

    public BitBuffer Bits(int count)
    {
        if (count < 0 || count > Remaining) throw new InvalidDataException("Truncated bit array.");
        var writer = new BitWriter();
        for (var i = 0; i < count; i++) writer.Bit(Bit());
        return writer.Buffer;
    }

    public uint Packed()
    {
        uint result = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var more = Bit();
            var part = (uint)Read(7);
            if (shift == 28 && part > 15) throw new InvalidDataException("Packed integer overflow.");
            result |= part << shift;
            if (!more) return result;
        }
        throw new InvalidDataException("Unterminated packed integer.");
    }

    public uint Compressed(uint maximum)
    {
        uint value = 0;
        for (uint mask = 1; mask != 0 && (ulong)value + mask < maximum; mask <<= 1)
            if (Bit()) value |= mask;
        return value;
    }

    public string String()
    {
        var length = unchecked((int)U32());
        if (length == int.MinValue) throw new InvalidDataException("Invalid FString length.");
        if (length < 0)
        {
            // This matches fadia-rs' UCS2 reader, including its big-endian words.
            return Encoding.BigEndianUnicode.GetString(Bytes(checked(-length * 2)));
        }
        var bytes = Bytes(length);
        return Encoding.UTF8.GetString(bytes.AsSpan(0, Math.Max(0, bytes.Length - 1)));
    }

    public UnrealName Name()
    {
        if (Bit()) return new UnrealName(Packed(), null);
        var value = String();
        var number = U32();
        if (number != 0) value += "_" + (number - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new UnrealName(0, value);
    }

    public UnrealVector Vector() => new(F64(), F64(), F64());
    public UnrealVector PackedVector(int scale)
    {
        var header = (int)Read(7);
        var count = header & 63;
        if (count == 0) return (header & 64) != 0 ? Vector() : new(F32(), F32(), F32());
        var sign = 1L << (count - 1);
        double Component() => unchecked(((long)Read(count) ^ sign) - sign) / ((header & 64) != 0 ? (double)scale : 1);
        return new(Component(), Component(), Component());
    }

    public UnrealRotation Rotation()
    {
        double Axis() => Bit() ? Read(16) * 360.0 / 65536 : 0;
        return new(Axis(), Axis(), Axis());
    }
}

public sealed class BitWriter
{
    private readonly List<byte> _data = [];
    public int Position { get; private set; }
    public BitBuffer Buffer => new(_data.ToArray(), Position);

    public void Write(int count, ulong value)
    {
        if (count is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(count));
        for (var i = 0; i < count; i++, Position++)
        {
            if (Position % 8 == 0) _data.Add(0);
            if (((value >> i) & 1) != 0) _data[Position / 8] |= (byte)(1 << (Position % 8));
        }
    }

    public void Bit(bool value) => Write(1, value ? 1UL : 0);
    public void U32(uint value) => Write(32, value);
    public void F32(float value) => Write(32, BitConverter.SingleToUInt32Bits(value));
    public void F64(double value) => Write(64, BitConverter.DoubleToUInt64Bits(value));
    public void Bytes(ReadOnlySpan<byte> data) { foreach (var value in data) Write(8, value); }
    public void Bits(BitBuffer value)
    {
        var reader = value.Reader();
        while (reader.Remaining > 0) Bit(reader.Bit());
    }

    public void Packed(uint value)
    {
        do
        {
            var next = value >> 7;
            Bit(next != 0);
            Write(7, value & 127);
            value = next;
        } while (value != 0);
    }

    public void Compressed(uint value, uint maximum)
    {
        if (value >= maximum) throw new ArgumentOutOfRangeException(nameof(value));
        uint current = 0;
        for (uint mask = 1; mask != 0 && (ulong)current + mask < maximum; mask <<= 1)
        {
            var set = (value & mask) != 0;
            Bit(set);
            if (set) current += mask;
        }
    }

    public void String(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        U32(checked((uint)bytes.Length + 1));
        Bytes(bytes);
        Write(8, 0);
    }

    public void Name(UnrealName name)
    {
        Bit(name.Text == null);
        if (name.Text == null) Packed(name.Index);
        else
        {
            var text = name.Text;
            var split = text.LastIndexOf('_');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (split > 8 && text.StartsWith("Fashion_", StringComparison.Ordinal)
                && uint.TryParse(text.AsSpan(split + 1), System.Globalization.NumberStyles.None, culture, out var n)
                && n < int.MaxValue && text[(split + 1)..] == n.ToString(culture))
            {
                String(text[..split]);
                U32(n + 1);
                return;
            }
            String(text);
            U32(0);
        }
    }

    public void Vector(UnrealVector value) { F64(value.X); F64(value.Y); F64(value.Z); }
    public void PackedVector(UnrealVector value, int scale)
    {
        var scaled = new UnrealVector(value.X * scale, value.Y * scale, value.Z * scale);
        if (Math.Max(Math.Abs(scaled.X), Math.Max(Math.Abs(scaled.Y), Math.Abs(scaled.Z))) >= Math.Pow(2, 62))
        {
            Write(7, 64);
            Vector(value);
            return;
        }
        // fadia-rs folds abs_min from zero, so scaled values are always selected.
        static long Round(double v) => (long)(v + Math.CopySign(0.5, v));
        var x = Round(scaled.X);
        var y = Round(scaled.Y);
        var z = Round(scaled.Z);
        static int Size(long v) => 65 - BitOperations.LeadingZeroCount((ulong)(v ^ (v >> 63)));
        var count = Math.Max(Size(x), Math.Max(Size(y), Size(z)));
        Write(7, (ulong)(64 | count));
        Write(count, unchecked((ulong)x));
        Write(count, unchecked((ulong)y));
        Write(count, unchecked((ulong)z));
    }

    public void Rotation(UnrealRotation rotation)
    {
        void Axis(double angle)
        {
            var value = unchecked((ushort)(long)Math.Floor(angle * 65536 / 360 + 0.5));
            Bit(value != 0);
            if (value != 0) Write(16, value);
        }
        Axis(rotation.Pitch); Axis(rotation.Yaw); Axis(rotation.Roll);
    }

    public byte[] Terminate() { Bit(true); return _data.ToArray(); }
}

public readonly record struct BitBuffer(byte[] Data, int Length)
{
    public BitReader Reader() => new(Data, Length);
    public static BitBuffer FromTerminated(byte[] data)
    {
        if (data.Length == 0) return new(data, 0);
        if (data[^1] == 0) throw new InvalidDataException("Missing Unreal termination bit.");
        return new(data, checked((data.Length - 1) * 8 + BitOperations.Log2(data[^1])));
    }
}

public readonly record struct UnrealName(uint Index, string? Text)
{
    public static UnrealName Custom(string value) => new(0, value);
}

public readonly record struct UnrealVector(double X, double Y, double Z);
public readonly record struct UnrealRotation(double Pitch, double Yaw, double Roll)
{
    public bool ShouldSerialize => Math.Abs(Pitch) >= 0.1 || Math.Abs(Yaw) >= 0.1 || Math.Abs(Roll) >= 0.1;
}
