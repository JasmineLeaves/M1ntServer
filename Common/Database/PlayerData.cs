using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintServer.Database;

/// <summary>Durable domain values only; session GUIDs and replication queues are never saved.</summary>
public sealed class PlayerData
{
    public const string DefaultAvatarId = "1019";

    public long AccountId { get; set; }
    public long Revision { get; set; }
    public string Name { get; set; } = "MintServer";
    public uint Level { get; set; } = 60;
    public long Experience { get; set; }
    public uint MaximumWorldLevel { get; set; }
    public uint WorldLevel { get; set; }
    public string Signature { get; set; } = "github.com/xibei1204/M1ntServer";
    public string AvatarId { get; set; } = DefaultAvatarId;
    public string ActiveCharacter { get; set; } = "";
    public long NextItemId { get; set; } = 2;
    public double[] Position { get; set; } = [-79551.5, 158422.4, 4939.1];
    public string? PositionMap { get; set; }
    public string? PositionScene { get; set; }
    public List<CharacterData> Characters { get; set; } = [];
    public List<PlayerFormationData> Formations { get; set; } = [];
    public int CurrentFormationIndex { get; set; }
    public List<WeaponData> Weapons { get; set; } = [];
    public List<InventoryItemData> Inventory { get; set; } = [];
    public Dictionary<string, JsonElement> Features { get; set; } = new(StringComparer.Ordinal);
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed class PlayerFormationData
{
    public string Name { get; set; } = "";
    public string UgcId { get; set; } = "";
    public bool Persistent { get; set; }
    public long PersistentOrder { get; set; }
    public List<string?> CharacterKeys { get; set; } = [];
}

public sealed class CharacterData
{
    public const string LegacyDefaultFashionId = "DefaultFashion";

    public string Key { get; set; } = "";
    public uint Slot { get; set; }
    public uint Serial { get; set; } = 1;
    public uint Level { get; set; } = 1;
    public uint BreakthroughLevel { get; set; }
    public uint AwakenLevel { get; set; }
    public Dictionary<string, uint> SkillLevels { get; set; } = new(StringComparer.Ordinal);
    public List<string> AwakenEffects { get; set; } = [];
    public List<uint> ClaimedBreakthroughRewards { get; set; } = [];
    public long Experience { get; set; }
    public long? WeaponId { get; set; }
    public string FashionId { get; set; } = LegacyDefaultFashionId;
    public int DyeId { get; set; } = -1;
    public Dictionary<string, int> FashionDyes { get; set; } = new(StringComparer.Ordinal);
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed class WeaponData
{
    public long InstanceId { get; set; }
    public string TemplateId { get; set; } = "";
    public uint Level { get; set; } = 1;
    public long Experience { get; set; }
    public bool Locked { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed class InventoryItemData
{
    public string Container { get; set; } = "backpack";
    public long InstanceId { get; set; }
    public string TemplateId { get; set; } = "";
    public long Quantity { get; set; }
    public bool Locked { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed record AccountData(long UserId, string Kind, string Identity, string Salt, string PasswordHash, int Iterations);
public sealed record SdkCredentialData(long UserId, string ClientSha256, string IdentitySha256, string TokenSha256);
