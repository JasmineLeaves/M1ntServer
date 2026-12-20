using System.Diagnostics;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

/// <summary>Only the world thread publishes committed mail and ordinary inventory snapshots.</summary>
public sealed class MailService(MintServerWorld world)
{
    private const int MaximumQueuedStackUpdates = 32;
    private IReadOnlyList<GameMailRecord> _snapshot = [];
    private readonly Dictionary<long, InventoryItemData> _knownItems = [];
    private bool _inventoryPending;
    private long? _lastPoll;
    public IReadOnlyList<GameMailRecord> Snapshot => _snapshot;

    public bool Refresh()
    {
        if (world.Profile.UsesReferenceLayouts) return false;
        var candidate = world.Player.Activities?.MailSnapshot() ?? [];
        var changed = !_snapshot.SequenceEqual(candidate);
        if (changed)
        {
            world.Maps.Initialize();
            _snapshot = candidate;
            world.Maps.QueueSync();
        }
        changed |= SyncInventory();
        _lastPoll = Stopwatch.GetTimestamp();
        return changed;
    }

    public bool Tick()
    {
        return _lastPoll is { } last && Stopwatch.GetElapsedTime(last).TotalSeconds < 1
            ? _inventoryPending && SyncInventory()
            : Refresh();
    }

    public ActivityResult Execute(MailRequest request)
    {
        var service = world.Player.Activities ?? throw new InvalidOperationException("Mail rules are disabled.");
        var id = request.Id ?? "";
        if (request.Operation is not (MailOperation.ClaimAll or MailOperation.DeleteRead) && string.IsNullOrEmpty(id))
            throw new InvalidDataException("Missing mail ID.");
        var result = request.Operation switch
        {
            MailOperation.Delete => service.DeleteMail(id),
            MailOperation.Star => service.StarMail(id, true),
            MailOperation.Unstar => service.StarMail(id, false),
            MailOperation.Read => service.ReadMail(id),
            MailOperation.Claim => service.ClaimMail(id),
            MailOperation.ClaimAll => service.ClaimAllMail(),
            MailOperation.DeleteRead => service.DeleteReadMail(),
            _ => throw new InvalidDataException("Unknown mail operation.")
        };
        Refresh();
        return result;
    }

    public bool SyncInventory()
    {
        if (world.Profile.UsesReferenceLayouts || !world.Player.PossessionAcknowledged || !world.Player.InventoryGuid.Valid) return false;
        var catalog = world.Assets.Inventory;
        var items = new Dictionary<long, InventoryItemData>();
        foreach (var item in world.Player.SavedData?.Inventory ?? [])
        {
            if (item.Container != InventoryCatalog.Backpack) continue;
            // Fons is the server's durable currency identity. It is a native
            // inventory item for the HUD, but it is intentionally absent from
            // the ordinary-stack catalog because recipes charge it specially.
            var id = string.Equals(item.TemplateId, InventoryCatalog.RecipeGold, StringComparison.OrdinalIgnoreCase)
                ? InventoryCatalog.RecipeGold : catalog.OrdinarySavedItemId(item.TemplateId);
            if (id == null)
                continue;
            item.TemplateId = id;
            items.Add(item.InstanceId, item);
        }
        var controller = world.ActorObject(world.ActorObject(world.Player.PawnGuid).Layout.Get<NetworkGuid>("controller"));
        var queuedBefore = controller.Rpcs.Count;
        _inventoryPending = false;
        // A recipe can reuse the slot freed by an exhausted input. Send its
        // removal before an ADD for the newly created stack.
        foreach (var (id, old) in _knownItems.ToArray())
        {
            if (items.ContainsKey(id)) continue;
            if (!Queue(new InventoryItemData
            {
                InstanceId = old.InstanceId, TemplateId = old.TemplateId, Container = old.Container, Quantity = 0
            }, setAmount: true)) return controller.Rpcs.Count != queuedBefore;
            _knownItems.Remove(id);
        }
        foreach (var (id, item) in items)
        {
            var wasKnown = _knownItems.TryGetValue(id, out var previous);
            if (previous?.Quantity == item.Quantity) continue;
            if (!Queue(item, wasKnown)) break;
            _knownItems[id] = item;
        }
        return controller.Rpcs.Count != queuedBefore;

        bool Queue(InventoryItemData item, bool setAmount)
        {
            // Bound the partial bunch produced by large claims and reconnect snapshots.
            if (controller.Rpcs.Count >= MaximumQueuedStackUpdates)
            {
                _inventoryPending = true;
                return false;
            }
            controller.Rpcs.Add(world.PacketProjection.InventoryStackItem(world.Player.InventoryGuid, item, setAmount, world.Profile));
            return true;
        }
    }
}
