using System.Collections.Frozen;
using System.Text.Json.Nodes;

namespace MintServer.GameData.Catalogs;

internal sealed record EquipmentDefinition(string Id, string Type, string Container)
{
    public bool IsFork => Type == "ITEM_TYPE_FORK";
}

// Only the verified static identity and single-instance limit are needed here.
// Unresolved attributes and exclusive bonuses do not determine ownership.
internal sealed class EquipmentCatalog
{
    private readonly FrozenDictionary<string, EquipmentDefinition> _items;
    private EquipmentCatalog(Dictionary<string, EquipmentDefinition> items) =>
        _items = items.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static EquipmentCatalog Empty { get; } = new([]);
    public EquipmentDefinition? Find(string id) => _items.GetValueOrDefault(id);
    public IReadOnlyList<EquipmentDefinition> All =>
        _items.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();

    public static EquipmentCatalog Read(JsonObject forks, JsonObject equipment)
    {
        var items = new Dictionary<string, EquipmentDefinition>(StringComparer.OrdinalIgnoreCase);
        Add(forks, "FORK", ["ITEM_TYPE_FORK"]);
        Add(equipment, "EQUIP", ["ITEM_TYPE_EQUIPMENT", "ITEM_TYPE_EQUIPMENT_CORE"]);
        return new(items);

        void Add(JsonObject rows, string container, string[] types)
        {
            foreach (var (id, row) in rows)
            {
                var type = row?["ItemType"]?["name"]?.GetValue<string>()?.Split("::")[^1];
                if (type == null || !types.Contains(type, StringComparer.Ordinal) || row?["MaxAmount"]?.GetValue<long>() != 1
                    || !items.TryAdd(id, new(id, type, container)))
                    throw new InvalidDataException($"Invalid or duplicate {container} item {id}.");
            }
        }
    }
}
