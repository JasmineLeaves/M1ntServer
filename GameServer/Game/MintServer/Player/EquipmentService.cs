using System.Text.Json;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class EquipmentState
{
    public Dictionary<string, string> EquippedForks { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> LockedEquipments { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> LockedForks { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class EquipmentService(PlayerPersistence persistence, GameAssets assets)
{
    internal const string FeatureKey = "equipment.state.v1";

    internal static void Grant(PlayerData data, GameAssets assets, EquipmentDefinition definition, long quantity)
    {
        var capacity = assets.Inventory.InstanceCapacity(definition.Container, definition.Type);
        var occupied = data.Inventory.Count(item => item.Container == definition.Container ||
            item.Container == InventoryCatalog.Backpack && assets.Equipment.Find(item.TemplateId)?.Container == definition.Container);
        if (quantity <= 0 || quantity > capacity - occupied)
            throw new InvalidDataException($"Invalid quantity or insufficient space in {definition.Container}.");
        for (var index = 0; index < quantity; index++)
        {
            var instanceId = data.NextItemId;
            data.NextItemId = checked(instanceId + 1);
            data.Inventory.Add(new() { InstanceId = instanceId, TemplateId = definition.Id, Container = definition.Container, Quantity = 1 });
        }
    }

    internal void Equip(CharacterItemId character, CharacterItemId fork, bool remove) => persistence.Update(data =>
    {
        if (!data.Characters.Any(c => c.Slot == character.Slot && c.Serial == character.Serial))
            throw new InvalidDataException("Character item is not owned.");
        var item = Resolve(data, fork, true);
        var state = Read(data);
        var key = Key(character);
        var value = Key(fork);
        if (remove)
        {
            if (state.EquippedForks.GetValueOrDefault(key) != value)
                throw new InvalidDataException("The selected fork is not equipped on this character.");
            state.EquippedForks.Remove(key);
        }
        else
        {
            foreach (var owner in state.EquippedForks.Where(pair => pair.Value == value).Select(pair => pair.Key).ToArray())
                state.EquippedForks.Remove(owner);
            state.EquippedForks[key] = value;
        }
        item.Container = "FORK";
        data.Features[FeatureKey] = JsonSerializer.SerializeToElement(state);
    });

    internal void SetLocked(CharacterItemId id, bool fork, bool locked) => persistence.Update(data =>
    {
        var item = Resolve(data, id, fork);
        var state = Read(data);
        var locks = fork ? state.LockedForks : state.LockedEquipments;
        if (locked) locks.Add(Key(id));
        else locks.Remove(Key(id));
        item.Locked = locked;
        item.Container = fork ? "FORK" : "EQUIP";
        data.Features[FeatureKey] = JsonSerializer.SerializeToElement(state);
    });

    private InventoryItemData Resolve(PlayerData data, CharacterItemId id, bool fork)
    {
        var item = data.Inventory.SingleOrDefault(row => CharacterCultivationService.InventoryIdentity(row.InstanceId) == id);
        if (item == null || item.Quantity != 1 || assets.Equipment.Find(item.TemplateId) is not { } definition
            || definition.IsFork != fork || item.Container != definition.Container && item.Container != InventoryCatalog.Backpack)
            throw new InvalidDataException("Missing, ambiguous or wrong-type equipment instance.");
        return item;
    }

    private static string Key(CharacterItemId id) => $"{id.Slot}:{id.Serial}";
    private static EquipmentState Read(PlayerData data)
    {
        if (!data.Features.TryGetValue(FeatureKey, out var value)) return new();
        return value.Deserialize<EquipmentState>() is { EquippedForks: not null, LockedEquipments: not null, LockedForks: not null } state
            ? state : throw new InvalidDataException("Invalid saved equipment state.");
    }
}
