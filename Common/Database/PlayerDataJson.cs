using System.Text;
using System.Text.Json;

namespace MintServer.Database;

/// <summary>Shared JSON snapshot behavior for detached player records and the persistence adapter.</summary>
public static class PlayerDataJson
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static PlayerData Copy(PlayerData data)
    {
        var json = JsonSerializer.Serialize(data, Options);
        if (Encoding.UTF8.GetByteCount(json) > 16 * 1024 * 1024)
            throw new InvalidDataException("Saved record exceeds its size limit.");
        return JsonSerializer.Deserialize<PlayerData>(json, Options)
            ?? throw new InvalidDataException("Empty saved record.");
    }
}