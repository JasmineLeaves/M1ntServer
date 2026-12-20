using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using MintServer.NteProtocol;

namespace MintServer.GameData.Catalogs;

internal sealed record InventoryItemDefinition(string Type, long MaxAmount, bool Ordinary = false);
internal sealed record InventoryContainerDefinition(int Capacity, bool CanRepeat, string[] Types);
internal sealed record InventoryRecipePiece(string TemplateId, long Quantity);

public sealed class InventoryCatalog
{
    internal const string Backpack = "backpack";
    internal const string RecipeGold = "gold";
    private const string CatalogFile = "InventoryCatalog.json";

    private readonly FrozenDictionary<string, InventoryItemDefinition> _items;
    private readonly FrozenDictionary<string, string> _savedItemIds;
    private readonly FrozenDictionary<string, InventoryContainerDefinition> _containers;
    private readonly FrozenDictionary<string, string> _stackContainers;
    private readonly FrozenDictionary<string, InventoryRecipePiece[]> _compose;
    private readonly FrozenDictionary<string, InventoryRecipePiece[]> _decompose;

    public static InventoryCatalog Empty { get; } = new([], [], [], []);
    public bool Available => _items.Count != 0;
    internal IEnumerable<string> ComposeIds => _compose.Where(row => row.Value.Length != 0).Select(row => row.Key);
    internal IReadOnlyList<(string Id, string Type, long MaxAmount, bool Ordinary)> AllItems =>
        _items.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (pair.Key, pair.Value.Type, pair.Value.MaxAmount, pair.Value.Ordinary))
            .ToArray();

    internal static bool IsCosmeticType(string type) => type is
        "ITEM_TYPE_FASHION" or "ITEM_TYPE_DECORATION" or "ITEM_TYPE_GUN_SKIN"
        or "ITEM_TYPE_GLIDE" or "ITEM_TYPE_VEHICLE_SKIN";

    internal static bool IsFoodType(string type) => type is
        "ITEM_TYPE_COOK_FOOD" or "ITEM_TYPE_COOK_MATERIAL" or "ITEM_TYPE_COOK_BOOK";

    internal static bool IsCurrencyType(string type) => type is
        "ITEM_TYPE_CAPITAL" or "ITEM_TYPE_SHOP_POINT" or "ITEM_TYPE_EXCHANGE_TICKET"
        or "ITEM_TYPE_DISCOUNT_CARD";

    private sealed record PackageSource(string File, string Package, string Sha256, int Rows);
    private sealed record Resource(string Format, string ModuleSha256, PackageSource[] Sources,
        Dictionary<string, InventoryItemDefinition> Items, Dictionary<string, InventoryContainerDefinition> Containers,
        Dictionary<string, InventoryRecipePiece[]> Compose, Dictionary<string, InventoryRecipePiece[]> Decompose);

    internal InventoryCatalog(Dictionary<string, InventoryItemDefinition> items,
        Dictionary<string, InventoryContainerDefinition> containers, Dictionary<string, InventoryRecipePiece[]> compose,
        Dictionary<string, InventoryRecipePiece[]> decompose)
    {
        if (items.Any(row => string.IsNullOrWhiteSpace(row.Key) || row.Value == null
                || string.IsNullOrWhiteSpace(row.Value.Type) || row.Value.MaxAmount <= 0)
            || items.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count
            || containers.Any(row => string.IsNullOrWhiteSpace(row.Key) || row.Value == null
                || row.Value.Capacity <= 0 || row.Value.Types == null || row.Value.Types.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidDataException("Invalid inventory item or container definitions.");

        _items = items.ToFrozenDictionary(StringComparer.Ordinal);
        _savedItemIds = items.Keys.ToFrozenDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        _containers = containers.ToFrozenDictionary(StringComparer.Ordinal);
        var stackContainers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in items.Values.Where(item => item.Ordinary).Select(item => item.Type).Distinct(StringComparer.Ordinal))
        {
            var matches = containers.Where(row => row.Value.Types.Contains(type, StringComparer.Ordinal)).ToArray();
            if (matches.Length != 1 || matches[0].Value.CanRepeat)
                throw new InvalidDataException($"Ordinary inventory type {type} requires one single-stack container.");
            stackContainers.Add(type, matches[0].Key);
        }
        _stackContainers = stackContainers.ToFrozenDictionary(StringComparer.Ordinal);
        _compose = ReadRecipes(compose, allowGoldFee: true);
        _decompose = ReadRecipes(decompose, allowGoldFee: false);
    }

    public static InventoryCatalog Load(string directory, string? expectedClientSha256 = null)
    {
        var path = Path.Combine(directory, CatalogFile);
        if (!File.Exists(path)) return Empty;
        try
        {
            var data = JsonSerializer.Deserialize<Resource>(File.ReadAllBytes(path), new JsonSerializerOptions
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            });
            bool hashOk = expectedClientSha256 != null
                ? data?.ModuleSha256 == expectedClientSha256
                : MintServerProtocolProfiles.IsKnownClientSha256(data?.ModuleSha256);
            if (data == null || data.Format != "MintServerInventory-v1"
                || !hashOk
                || data.Sources is not { Length: > 0 } || data.Sources.Any(row => row == null
                    || string.IsNullOrWhiteSpace(row.File) || row.Package?.StartsWith("/Game/", StringComparison.Ordinal) != true
                    || row.Sha256 is not { Length: 64 } || row.Sha256.Any(character => !Uri.IsHexDigit(character)) || row.Rows <= 0)
                || data.Items is not { Count: > 0 } || data.Containers is not { Count: > 0 }
                || data.Compose is not { Count: > 0 } || data.Decompose is not { Count: > 0 })
                throw new InvalidDataException($"Inventory catalog has no matching client build or package provenance: {path}");
            return new(data.Items, data.Containers, data.Compose, data.Decompose);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid inventory catalog: {path}", exception);
        }
    }

    internal (string Container, long MaxAmount, int Capacity) ValidateStack(string templateId, string container, long quantity)
    {
        if (!Available) throw new InvalidDataException($"Reward stacks require {CatalogFile} in the resource directory.");
        if (!_items.TryGetValue(templateId, out var item) || !item.Ordinary)
            throw new InvalidDataException($"Inventory item {templateId} has no supported ordinary stack definition.");
        var nativeContainer = _stackContainers[item.Type];
        if (container != Backpack && container != nativeContainer)
            throw new InvalidDataException($"Inventory item {templateId} belongs to {nativeContainer}, not {container}.");
        if (quantity <= 0 || quantity > item.MaxAmount)
            throw new InvalidDataException($"Inventory amount for {templateId} must be between 1 and {item.MaxAmount}.");
        return (nativeContainer, item.MaxAmount, _containers[nativeContainer].Capacity);
    }

    internal int InstanceCapacity(string container, string type) =>
        _containers.TryGetValue(container, out var definition) && definition.CanRepeat && definition.Types.Contains(type, StringComparer.Ordinal)
            ? definition.Capacity : throw new InvalidDataException($"No instance container for {type}.");

    internal bool BelongsTo(string templateId, string container) =>
        _savedItemIds.TryGetValue(templateId, out var id) && _containers[container].Types.Contains(_items[id].Type, StringComparer.Ordinal);

    internal (string Id, long Maximum)? SavedItemLimit(string templateId) =>
        _savedItemIds.TryGetValue(templateId, out var id) ? (id, _items[id].MaxAmount) : null;

    internal (string Id, string Type, long MaxAmount, bool Ordinary)? FindItem(string templateId) =>
        _savedItemIds.TryGetValue(templateId, out var id)
            ? (id, _items[id].Type, _items[id].MaxAmount, _items[id].Ordinary)
            : null;

    internal string StackContainerForType(string type) => _stackContainers[type];
    internal int ContainerCapacity(string container) => _containers[container].Capacity;

    internal bool IsOrdinaryStack(string templateId) => _items.TryGetValue(templateId, out var item) && item.Ordinary;

    internal string? OrdinarySavedItemId(string templateId) =>
        _savedItemIds.TryGetValue(templateId, out var id) && _items[id].Ordinary ? id : null;

    internal IReadOnlyList<InventoryRecipePiece> Recipe(bool decompose, string itemId)
    {
        var recipes = decompose ? _decompose : _compose;
        return recipes.TryGetValue(itemId, out var pieces) && pieces.Length > 0 ? pieces
            : throw new InvalidDataException($"No executable inventory recipe for {itemId}.");
    }

    private FrozenDictionary<string, InventoryRecipePiece[]> ReadRecipes(Dictionary<string, InventoryRecipePiece[]> rows, bool allowGoldFee)
    {
        foreach (var (id, pieces) in rows)
        {
            if (!_items.ContainsKey(id) || pieces == null) throw new InvalidDataException($"Invalid inventory recipe {id}.");
            if (pieces.Length == 0) continue;
            ValidateStack(id, Backpack, 1);
            var ingredients = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
            foreach (var piece in pieces)
            {
                if (piece == null || string.IsNullOrWhiteSpace(piece.TemplateId) || !ingredients.Add(piece.TemplateId) || piece.Quantity <= 0)
                    throw new InvalidDataException($"Invalid inventory recipe piece for {id}.");
                if (allowGoldFee && piece.TemplateId == RecipeGold) continue;
                ValidateStack(piece.TemplateId, Backpack, piece.Quantity);
            }
        }
        return rows.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
