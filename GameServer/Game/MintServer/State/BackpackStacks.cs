using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;

namespace MintServer.GameServer.Game.MintServer.State;

// All mutations operate on a detached, uncommitted player snapshot.
internal static class BackpackStacks
{
    public static long Add(PlayerData data, InventoryCatalog catalog, string id, string container, long quantity)
    {
        var rule = catalog.ValidateStack(id, container, quantity);
        if (IncreaseExisting(data, id, quantity, rule.MaxAmount) is { } existing) return existing;

        var occupied = data.Inventory.Count(item => item.Container == InventoryCatalog.Backpack
            && catalog.BelongsTo(item.TemplateId, rule.Container));
        if (occupied >= rule.Capacity)
            throw new InvalidDataException($"Inventory container {rule.Container} is full ({rule.Capacity}).");
        return Create(data, id, quantity);
    }

    public static long Credit(PlayerData data, string id, long quantity, long maximum)
    {
        if (quantity <= 0 || quantity > maximum) throw new InvalidDataException($"Invalid credit quantity for {id}.");
        return IncreaseExisting(data, id, quantity, maximum) ?? Create(data, id, quantity);
    }

    private static long? IncreaseExisting(PlayerData data, string id, long quantity, long maximum)
    {
        var matches = Find(data, id).ToArray();
        if (matches.Length == 0) return null;
        var total = matches.Aggregate(quantity, (sum, item) => checked(sum + item.Quantity));
        if (total > maximum)
            throw new InvalidDataException($"Adding {id} would exceed its stack limit ({maximum}).");
        matches[0].Quantity = checked(matches[0].Quantity + quantity);
        return matches[0].InstanceId;
    }

    private static long Create(PlayerData data, string id, long quantity)
    {
        var instanceId = data.NextItemId;
        data.NextItemId = checked(instanceId + 1);
        data.Inventory.Add(new() { InstanceId = instanceId, TemplateId = id, Quantity = quantity });
        return instanceId;
    }

    public static void Spend(PlayerData data, string id, long quantity)
    {
        if (quantity <= 0) throw new InvalidDataException("Inventory cost must be positive.");
        foreach (var item in Find(data, id).Where(item => !item.Locked).ToArray())
        {
            var removed = Math.Min(item.Quantity, quantity);
            item.Quantity -= removed;
            quantity -= removed;
            if (item.Quantity == 0) data.Inventory.Remove(item);
            if (quantity == 0) return;
        }
        throw new InvalidDataException($"Insufficient unlocked inventory for {id}.");
    }

    private static IOrderedEnumerable<InventoryItemData> Find(PlayerData data, string id) => data.Inventory
        .Where(item => item.Container == InventoryCatalog.Backpack && string.Equals(item.TemplateId, id, StringComparison.OrdinalIgnoreCase))
        .OrderBy(item => item.InstanceId);
}
