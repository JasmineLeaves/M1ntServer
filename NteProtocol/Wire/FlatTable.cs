using System.Buffers.Binary;
using System.Text;

namespace MintServer.NteProtocol.Wire;

/// <summary>Bounded FlatBuffers table codec for mintserver's checked-in data.fbs schema.</summary>
public sealed class FlatTable
{
    private readonly byte[] _data;
    private readonly int _table;
    private readonly int _vtable;
    private readonly int _vtableLength;
    private readonly int _objectLength;

    public FlatTable(byte[] data)
    {
        _data = data;
        _table = checked((int)Read32(0));
        _vtable = checked(_table - (int)Read32(_table));
        _vtableLength = Read16(_vtable);
        _objectLength = Read16(_vtable + 2);
        if (_vtableLength < 4 || (_vtableLength & 1) != 0 || _objectLength < 4)
            throw new InvalidDataException("Invalid FlatBuffers table sizes.");
        Bounds(_vtable, _vtableLength);
        Bounds(_table, _objectLength);
    }

    private void Bounds(int offset, int size)
    {
        if (offset < 0 || size < 0 || offset > _data.Length - size)
            throw new InvalidDataException("Truncated FlatBuffers table.");
    }
    private uint Read32(int offset) { Bounds(offset, 4); return BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset)); }
    private ushort Read16(int offset) { Bounds(offset, 2); return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset)); }
    private int Field(int index, int size)
    {
        if (index < 0 || 4L + index * 2L + 2 > _vtableLength) return 0;
        var relative = Read16(_vtable + 4 + index * 2);
        if (relative == 0) return 0;
        if (relative < 4 || relative > _objectLength - size) throw new InvalidDataException("Invalid FlatBuffers field.");
        return _table + relative;
    }
    public uint UInt32(int index) => Field(index, 4) is var offset && offset != 0 ? Read32(offset) : 0;
    public ulong UInt64(int index)
    {
        var offset = Field(index, 8);
        return offset == 0 ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(offset));
    }
    public string? String(int index)
    {
        var offset = Field(index, 4);
        if (offset == 0) return null;
        var pointer = Read32(offset);
        if (pointer < 4) throw new InvalidDataException("Invalid FlatBuffers string pointer.");
        var start = checked(offset + (int)pointer);
        var length = checked((int)Read32(start));
        Bounds(start + 4, checked(length + 1));
        if (_data[start + 4 + length] != 0) throw new InvalidDataException("Unterminated FlatBuffers string.");
        return new UTF8Encoding(false, true).GetString(_data, start + 4, length);
    }

    public static byte[] Build(params object?[] fields)
    {
        static int Align(int value, int alignment) => checked((value + alignment - 1) & -alignment);
        var offsets = new int[fields.Length];
        var objectSize = 4;
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i] == null) continue;
            var size = fields[i] switch { ulong or long => 8, byte or bool => 1, _ => 4 };
            objectSize = Align(objectSize, size);
            offsets[i] = objectSize;
            objectSize += size;
        }
        objectSize = Align(objectSize, 8);
        var vtableLength = checked(4 + fields.Length * 2);
        var table = Align(4 + vtableLength, 8);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(new byte[table + objectSize]);
        output.Position = 0; writer.Write(table);
        output.Position = 4; writer.Write(checked((ushort)vtableLength)); writer.Write(checked((ushort)objectSize));
        foreach (var offset in offsets) writer.Write(checked((ushort)offset));
        output.Position = table; writer.Write(table - 4);
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i] == null) continue;
            output.Position = table + offsets[i];
            switch (fields[i])
            {
                case byte[] bytes:
                    var vectorEnd = Align(checked((int)output.Length), 4);
                    writer.Write(checked((uint)(vectorEnd - output.Position)));
                    output.Position = vectorEnd;
                    writer.Write(bytes.Length); writer.Write(bytes);
                    break;
                case string text:
                    var end = Align(checked((int)output.Length), 4);
                    writer.Write(checked((uint)(end - output.Position)));
                    output.Position = end;
                    var textBytes = Encoding.UTF8.GetBytes(text);
                    writer.Write(textBytes.Length); writer.Write(textBytes); writer.Write((byte)0);
                    break;
                case uint v: writer.Write(v); break;
                case int v: writer.Write(v); break;
                case ulong v: writer.Write(v); break;
                case long v: writer.Write(v); break;
                case byte v: writer.Write(v); break;
                case bool v: writer.Write(v); break;
                default: throw new ArgumentException("Unsupported FlatBuffers field type.");
            }
        }
        return output.ToArray();
    }
}
