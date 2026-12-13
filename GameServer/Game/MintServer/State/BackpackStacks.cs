using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Assets;

namespace MintServer.GameServer.Game.MintServer.State;

// All mutations operate on a detached, uncommitted player snapshot.
internal static class BackpackStacks
{
    public static void Add(PlayerData data, InventoryCatalog catalog, string id, string container, long quantity)
    {
        var rule = catalog.ValidateStack(id, container, quantity);
        if (IncreaseExisting(data, id, quantity, rule.MaxAmount)) return;

        var occupied = data.Inventory.Count(item => item.Container == InventoryCatalog.Backpack
            && catalog.BelongsTo(item.TemplateId, rule.Container));
        if (occupied >= rule.Capacity)
            throw new InvalidDataException($"Inventory container {rule.Container} is full ({rule.Capacity}).");
        Create(data, id, quantity);
    }

    public static void Credit(PlayerData data, string id, long quantity, long maximum)
    {
        if (quantity <= 0 || quantity > maximum) throw new InvalidDataException($"Invalid credit quantity for {id}.");
        if (!IncreaseExisting(data, id, quantity, maximum)) Create(data, id, quantity);
    }

    private static bool IncreaseExisting(PlayerData data, string id, long quantity, long maximum)
    {
        var matches = Find(data, id).ToArray();
        if (matches.Length == 0) return false;
        var total = matches.Aggregate(quantity, (sum, item) => checked(sum + item.Quantity));
        if (total > maximum)
            throw new InvalidDataException($"Adding {id} would exceed its stack limit ({maximum}).");
        matches[0].Quantity = checked(matches[0].Quantity + quantity);
        return true;
    }

    private static void Create(PlayerData data, string id, long quantity)
    {
        var instanceId = data.NextItemId;
        data.NextItemId = checked(instanceId + 1);
        data.Inventory.Add(new() { InstanceId = instanceId, TemplateId = id, Quantity = quantity });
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
