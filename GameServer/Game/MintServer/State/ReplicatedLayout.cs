using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.State;

public sealed class ReplicatedField(string name, string kind, uint handle, uint index)
{
    public string Name { get; } = name;
    public string Kind { get; } = kind;
    public uint Handle { get; } = handle;
    public uint Index { get; } = index;
    public object Value { get; private set; } = Default(kind);
    public bool Changed { get; private set; }

    public void Set(object value, bool changed = true)
    {
        if (Equals(Value, value)) return;
        Value = value;
        Changed |= changed;
    }
    public void MarkChanged() => Changed = true;
    public void Acknowledge()
    {
        Changed = false;
        if (Value is AbilityArray abilities) abilities.Changed = false;
    }
    public bool HasChanges => Changed || Value is AbilityArray { Changed: true };

    private static object Default(string kind) => kind switch
    {
        "PropertyBool" => false,
        "PropertyString" => "",
        "PropertyObject" or "PropertyWeakObject" => new NetworkGuid(),
        "PropertyName" => UnrealName.Custom(""),
        "PropertyVector" or "PropertyVectorQuantize100" => new UnrealVector(),
        "PropertyF32" => 0F,
        "PropertyF64" => 0D,
        "PropertyI64" => 0L,
        "PlayerUniqueID" => "",
        "PropertyArray<PropertyObject>" => Array.Empty<NetworkGuid>(),
        "PropertyArray<PropertyName>" => Array.Empty<UnrealName>(),
        "PropertyArray<CampPlanNameData>" => Array.Empty<CampPlanNameValue>(),
        "FastArraySerializer<GameplayAbilitySpec>" or "FastArraySerializerClassic<GameplayAbilitySpec>" => new AbilityArray(),
        "GameplayTagContainer" => true,
        _ => 0UL
    };
}

public sealed class AbilityArray
{
    public List<ReplicatedLayout> Items { get; } = [];
    public bool Changed { get; set; }
    public uint ArrayReplicationKey { get; private set; }
    public void Add(ReplicatedLayout item) { Items.Add(item); MarkChanged(); }
    public void MarkChanged() { ArrayReplicationKey = unchecked(ArrayReplicationKey + 1); Changed = true; }
}

public sealed class ReplicatedLayout(string name, uint maximumIndex, ReplicatedField[] fields)
{
    private readonly Dictionary<string, ReplicatedField> _byName = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
    public string Name { get; } = name;
    public uint MaximumIndex { get; } = maximumIndex;
    public IReadOnlyList<ReplicatedField> Fields { get; } = fields;
    public List<NetworkGuid> RequiredExports { get; } = [];
    public bool HasProperties => Fields.Any(property => property.Handle != 0);
    public bool PropertiesChanged => Fields.Any(property => property.Handle != 0 && property.HasChanges);
    public bool Changed => Fields.Any(property => property.HasChanges);
    public ReplicatedField this[string field] => _byName[field];
    public void Set(string field, object value) => this[field].Set(value);
    public void Initialize(string field, object value) => this[field].Set(value, changed: false);
    public T Get<T>(string field) => (T)this[field].Value;
    public void Acknowledge() { foreach (var field in Fields) field.Acknowledge(); }
}

public sealed class ReplicatedObject(ReplicatedLayout layout)
{
    public ReplicatedLayout Layout { get; } = layout;
    public List<NetworkGuid> Children { get; } = [];
    public List<(uint Index, BitBuffer Data)> Rpcs { get; } = [];
}

public sealed class WorldActor(NetworkGuid guid, NetworkGuid archetype, UnrealVector position)
{
    public NetworkGuid Guid { get; } = guid;
    public NetworkGuid Archetype { get; } = archetype;
    public UnrealVector Position { get; set; } = position;
    public UnrealRotation Rotation { get; set; }
    public bool ControlsPlayer { get; set; }
    public bool? PlayerStateChannelOpenFlag { get; set; }
}

public readonly record struct CampPlanNameValue(UnrealName RoomId, int PlanIndex, string PlanName);
