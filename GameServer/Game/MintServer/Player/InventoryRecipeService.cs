using System.Text.Json;
using System.Text.Json.Serialization;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed class InventoryRecipeService(PlayerPersistence persistence, InventoryCatalog catalog)
{
    internal const string FeatureKey = "inventory.recipes.v1";
    private const int MaximumReceipts = 10000;
    private sealed record InventoryRequest(bool Decompose, string ItemId, [property: JsonPropertyName("Batches")] long Quantity)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsGrant { get; init; }
    }

    public bool Execute(bool decompose, string itemId, int batches, string operationId)
    {
        return Apply(operationId, new(decompose, itemId, batches), data => Craft(data, decompose, itemId, batches));
    }

    // Reliable bunches are deduplicated by ChannelState. The recipe wire format has no operation ID.
    internal void ExecuteRpc(bool decompose, string itemId, int batches) =>
        persistence.Update(data => Craft(data, decompose, itemId, batches));

    private void Craft(PlayerData data, bool decompose, string itemId, int batches)
    {
        if (batches <= 0) throw new InvalidDataException("Recipe batch count must be positive.");
        var pieces = catalog.Recipe(decompose, itemId);
        if (decompose)
        {
            BackpackStacks.Spend(data, itemId, batches);
            foreach (var piece in pieces)
                BackpackStacks.Add(data, catalog, piece.TemplateId, InventoryCatalog.Backpack, checked(piece.Quantity * batches));
        }
        else
        {
            foreach (var piece in pieces)
                BackpackStacks.Spend(data, piece.TemplateId, checked(piece.Quantity * batches));
            BackpackStacks.Add(data, catalog, itemId, InventoryCatalog.Backpack, batches);
        }
    }

    public bool Grant(string itemId, long quantity, string operationId)
    {
        if (quantity <= 0) throw new InvalidDataException("Inventory grant amount must be positive.");
        var isGold = string.Equals(itemId, InventoryCatalog.RecipeGold, StringComparison.OrdinalIgnoreCase);
        if (isGold) itemId = InventoryCatalog.RecipeGold;
        return Apply(operationId, new(false, itemId, quantity) { IsGrant = true }, data =>
        {
            if (isGold) BackpackStacks.Credit(data, itemId, quantity, long.MaxValue);
            else BackpackStacks.Add(data, catalog, itemId, InventoryCatalog.Backpack, quantity);
        });
    }

    private bool Apply(string operationId, InventoryRequest request, Action<PlayerData> change)
    {
        ActivityCatalog.ValidateId(operationId);
        var current = persistence.Current;
        var receipts = current.Features.TryGetValue(FeatureKey, out var saved)
            ? saved.Deserialize<Dictionary<string, InventoryRequest>>() ?? throw new InvalidDataException("Missing inventory operation receipts.")
            : new(StringComparer.Ordinal);
        if (receipts.TryGetValue(operationId, out var previous))
        {
            if (previous != request) throw new InvalidOperationException("Inventory operation ID already belongs to another request.");
            return false;
        }
        if (receipts.Count >= MaximumReceipts) throw new InvalidOperationException("Inventory operation journal is full.");

        persistence.Update(data =>
        {
            change(data);
            receipts.Add(operationId, request);
            data.Features[FeatureKey] = JsonSerializer.SerializeToElement(receipts);
        });
        return true;
    }
}
