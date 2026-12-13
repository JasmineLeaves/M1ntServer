namespace MintServer.NteProtocol.Wire;

public readonly record struct NetworkGuid(uint Value)
{
    public bool Valid => Value != 0;
    public bool Dynamic => Value != 0 && (Value & 1) == 0;
    public bool Static => (Value & 1) != 0;
}

public sealed class NetworkGuidCache(string map)
{
    private uint _staticIndex = 1;
    private uint _dynamicIndex = 1;
    private readonly Dictionary<NetworkGuid, (string Path, bool NoLoad)> _objects = [];
    private readonly Dictionary<string, NetworkGuid> _staticPaths = new(StringComparer.Ordinal);
    private readonly string _mapName = map.Split('/')[^1];

    public NetworkGuid Dynamic(string path = "")
    {
        var guid = new NetworkGuid(++_dynamicIndex << 1);
        _objects.Add(guid, (path, true));
        return guid;
    }

    public NetworkGuid Static(string path)
    {
        if (_staticPaths.TryGetValue(path, out var existing)) return existing;
        var guid = new NetworkGuid((++_staticIndex << 1) | 1);
        _objects.Add(guid, (path, path.Contains(_mapName, StringComparison.Ordinal)));
        _staticPaths.Add(path, guid);
        return guid;
    }

    public (string Path, bool NoLoad) Get(NetworkGuid guid) => _objects.GetValueOrDefault(guid);
}

public sealed record FieldExport(NetworkGuid Guid, NetworkGuid Outer, string Path, byte Flags, bool Encode)
{
    public void Write(BitWriter writer, IReadOnlyDictionary<NetworkGuid, FieldExport> fields, int depth = 0)
    {
        if (depth > 64) throw new InvalidDataException("Recursive GUID export.");
        writer.Write(8, Flags);
        if ((Flags & 1) == 0) return;
        writer.Packed(Outer.Value);
        if (Outer.Valid && fields.TryGetValue(Outer, out var parent)) parent.Write(writer, fields, depth + 1);
        writer.String(Path);
        if ((Flags & 4) != 0) writer.U32(0);
    }
}
