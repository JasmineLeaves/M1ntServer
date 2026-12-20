using System.Text.Json;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameServer.Game.MintServer.Domain;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed class UnlockedAppearanceState
{
    public List<string> Appearances { get; set; } = [];
    public List<string> Avatars { get; set; } = [];
}

public sealed record GiveAllSummary(
    int CharactersAdded,
    int OrdinaryItemsAdded,
    int OtherItemsAdded,
    int EquipmentAdded,
    int CharacterWeaponsAdded,
    int AirCurtainsAdded,
    int ForksAdded,
    int FoodItemsAdded,
    int CurrencyItemsAdded,
    int AppearancesAdded,
    int AvatarsAdded,
    int DiceSkinsAdded,
    bool GoldToppedUp,
    int SkippedCount)
{
    public string Format() =>
        $"已发放全部资源：角色 +{CharactersAdded}，普通背包物品 +{OrdinaryItemsAdded}，其他物品/券/外观物品 +{OtherItemsAdded}，" +
        $"装备/武器配件 +{EquipmentAdded}，时装/饰品/载具及滑翔皮肤解锁 +{AppearancesAdded}，头像 +{AvatarsAdded}，" +
        $"骰子皮肤 +{DiceSkinsAdded}，金币补满={(GoldToppedUp ? "是" : "否")}，跳过(已拥有或容器已满)={SkippedCount}。" +
        $"角色武器 +{CharacterWeaponsAdded}，空幕 +{AirCurtainsAdded}，弧盘 +{ForksAdded}，食物/烹饪物品 +{FoodItemsAdded}，货币/兑换券 +{CurrencyItemsAdded}。" +
        "注：新增角色与普通背包物品已排队同步至在线客户端；其余非普通物品、时装/饰品/头像解锁目前仅持久化保存在服务端存档。";
}

/// <summary>Server-owned item, character, equipment, and cosmetic grant operations.</summary>
public sealed class ItemGrantService(MintServerWorld world)
{
    public const string UnlockedAppearancesFeatureKey = "appearance.unlocked.v1";
    public const string CollectionContainer = "collection";
    public const long GiveAllGoldTarget = 99_999_999L;
    public const long GiveAllStackCap = 9_999L;

    public string GiveOne(string itemId, long quantity)
    {
        var persistence = RequirePersistence();
        if (string.IsNullOrWhiteSpace(itemId)) throw new ArgumentException("物品 ID 不能为空。");
        if (quantity <= 0) throw new ArgumentException("发放数量必须是正整数。");
        var normalized = itemId.Trim();

        if (string.Equals(normalized, InventoryCatalog.RecipeGold, StringComparison.OrdinalIgnoreCase))
        {
            persistence.Update(data => BackpackStacks.Credit(data, InventoryCatalog.RecipeGold, quantity, long.MaxValue));
            world.Mail.SyncInventory();
            return $"已发放金币 {InventoryCatalog.RecipeGold} x{quantity}（已保存）。";
        }

        if (FindCharacterKey(normalized) is { } charKey)
        {
            var def = world.Assets.Characters[charKey];
            var added = false;
            persistence.Update(data =>
            {
                if (data.Characters.Any(c => string.Equals(c.Key, charKey, StringComparison.OrdinalIgnoreCase)))
                    return;
                var nextSlot = data.Characters.Count == 0 ? 1u : checked(data.Characters.Max(c => c.Slot) + 1u);
                PlayerPersistence.AddOwnedCharacter(data, world.Assets, charKey, nextSlot);
                added = true;
            });
            if (!added) return $"角色 {def.CharacterId}（{charKey}）已拥有，未重复添加。";
            world.Events.Publish(new CharactersAcquiredEvent([charKey]));
            return $"已发放角色 {def.CharacterId}（{charKey}），已排队同步至客户端。";
        }

        if (world.Assets.Equipment.Find(normalized) is { } equipment)
        {
            persistence.Update(data => EquipmentService.Grant(data, world.Assets, equipment, quantity));
            return $"已发放装备/配件 {equipment.Id} x{quantity}（容器 {equipment.Container}，已保存在服务端）。";
        }

        if (world.Assets.Inventory.FindItem(normalized) is { } invItem)
        {
            var gachaCurrencies = BuildGachaCurrencySet();
            var cosmeticAdded = false;
            var targetContainer = invItem.Ordinary || gachaCurrencies.Contains(invItem.Id)
                ? InventoryCatalog.Backpack
                : CollectionContainer;
            persistence.Update(data =>
            {
                if (invItem.Ordinary)
                {
                    BackpackStacks.Add(data, world.Assets.Inventory, invItem.Id, InventoryCatalog.Backpack, quantity);
                }
                else if (targetContainer == InventoryCatalog.Backpack)
                {
                    BackpackStacks.Credit(data, invItem.Id, quantity, invItem.MaxAmount);
                }
                else
                {
                    CreditInContainer(data, targetContainer, invItem.Id, quantity, invItem.MaxAmount);
                }
                if (InventoryCatalog.IsCosmeticType(invItem.Type))
                {
                    var unlocked = ReadUnlocked(data);
                    if (unlocked.Appearances.Add(invItem.Id))
                    {
                        SaveUnlocked(data, unlocked);
                        cosmeticAdded = true;
                    }
                }
            });
            if (invItem.Ordinary)
            {
                world.Mail.SyncInventory();
                return $"已发放普通背包物品 {invItem.Id} x{quantity}，已排队同步至客户端。";
            }
            var suffix = cosmeticAdded ? "，并已写入外观解锁记录" : "";
            return $"已发放物品 {invItem.Id} x{quantity}（类型 {invItem.Type}，容器 {targetContainer}{suffix}，已保存在服务端）。";
        }

        if (world.Assets.Appearance.FindCanonicalId(normalized) is { } appearanceId)
        {
            var added = false;
            persistence.Update(data =>
            {
                var unlocked = ReadUnlocked(data);
                if (unlocked.Appearances.Add(appearanceId))
                {
                    SaveUnlocked(data, unlocked);
                    added = true;
                }
            });
            return added
                ? $"已解锁外观/皮肤 {appearanceId}（已保存在服务端）。"
                : $"外观/皮肤 {appearanceId} 已解锁，未重复添加。";
        }

        if (world.Assets.Gacha.DiceSkins.TryGetValue(normalized, out var diceSkin))
        {
            var added = false;
            persistence.Update(data =>
            {
                var gacha = ReadGacha(data);
                if (!gacha.UnlockedDiceSkins.Contains(diceSkin.SkinId, StringComparer.OrdinalIgnoreCase))
                {
                    gacha.UnlockedDiceSkins.Add(diceSkin.SkinId);
                    data.Features[GachaService.FeatureKey] = JsonSerializer.SerializeToElement(gacha);
                    added = true;
                }
            });
            return added
                ? $"已解锁骰子皮肤 {diceSkin.SkinId}（已保存在服务端）。"
                : $"骰子皮肤 {diceSkin.SkinId} 已解锁，未重复添加。";
        }

        var avatar = world.Assets.AvatarIds.FirstOrDefault(id => string.Equals(id, normalized, StringComparison.OrdinalIgnoreCase));
        if (avatar != null && !string.Equals(avatar, "None", StringComparison.OrdinalIgnoreCase))
        {
            var added = false;
            persistence.Update(data =>
            {
                var unlocked = ReadUnlocked(data);
                if (unlocked.Avatars.Add(avatar))
                {
                    SaveUnlocked(data, unlocked);
                    added = true;
                }
            });
            return added
                ? $"已解锁头像 {avatar}（已保存在服务端）。"
                : $"头像 {avatar} 已解锁，未重复添加。";
        }

        throw new ArgumentException($"未知物品/角色/皮肤/饰品 ID：{normalized}");
    }

    public GiveAllSummary GiveAll()
    {
        var persistence = RequirePersistence();
        var addedCharacters = new List<string>();
        var ordinaryAdded = 0;
        var otherAdded = 0;
        var equipAdded = 0;
        var characterWeaponsAdded = 0;
        var airCurtainsAdded = 0;
        var forksAdded = 0;
        var foodItemsAdded = 0;
        var currencyItemsAdded = 0;
        var appearancesAdded = 0;
        var avatarsAdded = 0;
        var diceSkinsAdded = 0;
        var goldToppedUp = false;
        var skipped = 0;

        persistence.Update(data =>
        {
            var backpackTotals = BuildContainerTotals(data, InventoryCatalog.Backpack);
            var collectionTotals = BuildContainerTotals(data, CollectionContainer);
            var gachaCurrencies = BuildGachaCurrencySet();

            // 1. Gold top-up.
            var goldCurrent = backpackTotals.GetValueOrDefault(InventoryCatalog.RecipeGold);
            if (goldCurrent < GiveAllGoldTarget)
            {
                BackpackStacks.Credit(data, InventoryCatalog.RecipeGold, GiveAllGoldTarget - goldCurrent, long.MaxValue);
                backpackTotals[InventoryCatalog.RecipeGold] = GiveAllGoldTarget;
                goldToppedUp = true;
                currencyItemsAdded++;
            }

            // 2. All public playable characters (with default weapon instances if captured).
            var ownedCharKeys = new HashSet<string>(data.Characters.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
            var nextSlot = data.Characters.Count == 0 ? 1u : checked(data.Characters.Max(c => c.Slot) + 1u);
            foreach (var character in world.Assets.Characters.Values
                         .Where(c => c.IsPublic)
                         .OrderBy(c => c.CharacterId, StringComparer.Ordinal)
                         .ThenBy(c => c.Key, StringComparer.Ordinal))
            {
                if (!ownedCharKeys.Add(character.Key))
                {
                    skipped++;
                    continue;
                }
                PlayerPersistence.AddOwnedCharacter(data, world.Assets, character.Key, nextSlot++);
                addedCharacters.Add(character.Key);
            }

            // Existing saves may contain characters created before default weapon
            // capture was available. Repair those associations without duplicating
            // an already valid instance.
            foreach (var character in data.Characters)
            {
                if (!world.Assets.Characters.TryGetValue(character.Key, out var definition)
                    || world.Assets.WeaponFor(character.Key) is not { } weapon)
                    continue;
                var weaponKey = definition.WeaponKey
                    ?? world.Assets.Weapons.FirstOrDefault(pair => pair.Value == weapon).Key;
                if (string.IsNullOrWhiteSpace(weaponKey)) continue;
                var current = character.WeaponId is { } currentId
                    ? data.Weapons.SingleOrDefault(row => row.InstanceId == currentId)
                    : null;
                if (current?.TemplateId == weaponKey) continue;
                var instanceId = data.NextItemId;
                data.NextItemId = checked(instanceId + 1);
                data.Weapons.Add(new() { InstanceId = instanceId, TemplateId = weaponKey });
                character.WeaponId = instanceId;
                characterWeaponsAdded++;
            }

            var unlocked = ReadUnlocked(data);
            var unlockedChanged = false;

            // 3. All InventoryCatalog items:
            //    - Ordinary items & gacha currencies go into "backpack" (keeping headroom under container limits).
            //    - Other non-ordinary items go into "collection" so crafting/mail/gacha never hit full backpack limits.
            if (world.Assets.Inventory.Available)
            {
                var containerCounts = BuildBackpackContainerCounts(data, world.Assets.Inventory);
                var orderedItems = world.Assets.Inventory.AllItems
                    .OrderByDescending(i => i.Ordinary)
                    .ThenBy(i => i.Id, StringComparer.Ordinal);
                foreach (var item in orderedItems)
                {
                    var targetQty = item.MaxAmount == 1 ? 1L : Math.Min(item.MaxAmount, GiveAllStackCap);
                    var useBackpack = item.Ordinary || gachaCurrencies.Contains(item.Id);
                    var isFood = InventoryCatalog.IsFoodType(item.Type)
                        || item.Id.StartsWith("food_", StringComparison.OrdinalIgnoreCase);
                    var isCurrency = InventoryCatalog.IsCurrencyType(item.Type) || gachaCurrencies.Contains(item.Id);
                    var totals = useBackpack ? backpackTotals : collectionTotals;
                    var currentQty = totals.GetValueOrDefault(item.Id);
                    if (currentQty < targetQty)
                    {
                        var delta = targetQty - currentQty;
                        if (item.Ordinary)
                        {
                            var container = world.Assets.Inventory.StackContainerForType(item.Type);
                            var capacity = world.Assets.Inventory.ContainerCapacity(container);
                            var hasRow = totals.ContainsKey(item.Id);
                            var occupied = containerCounts.GetValueOrDefault(container);
                            if (!hasRow && occupied >= capacity)
                            {
                                skipped++;
                            }
                            else
                            {
                                BackpackStacks.Add(data, world.Assets.Inventory, item.Id, InventoryCatalog.Backpack, delta);
                                totals[item.Id] = targetQty;
                                if (!hasRow) containerCounts[container] = occupied + 1;
                                ordinaryAdded++;
                                if (isFood) foodItemsAdded++;
                                if (isCurrency) currencyItemsAdded++;
                            }
                        }
                        else if (useBackpack)
                        {
                            BackpackStacks.Credit(data, item.Id, delta, item.MaxAmount);
                            totals[item.Id] = targetQty;
                            otherAdded++;
                            if (isFood) foodItemsAdded++;
                            if (isCurrency) currencyItemsAdded++;
                        }
                        else
                        {
                            CreditInContainer(data, CollectionContainer, item.Id, delta, item.MaxAmount);
                            totals[item.Id] = targetQty;
                            otherAdded++;
                            if (isFood) foodItemsAdded++;
                            if (isCurrency) currencyItemsAdded++;
                        }
                    }
                    else
                    {
                        skipped++;
                    }

                    if (InventoryCatalog.IsCosmeticType(item.Type) && unlocked.Appearances.Add(item.Id))
                    {
                        unlockedChanged = true;
                        appearancesAdded++;
                    }
                }
            }

            // 4. All Equipment and Fork definitions (one instance each if not already owned).
            if (world.Assets.Inventory.Available && world.Assets.Equipment.All.Count > 0)
            {
                var ownedEquipTemplates = new HashSet<string>(
                    data.Inventory.Where(i => world.Assets.Equipment.Find(i.TemplateId) != null).Select(i => i.TemplateId),
                    StringComparer.OrdinalIgnoreCase);
                var equipContainerCounts = BuildEquipContainerCounts(data, world.Assets);
                foreach (var def in world.Assets.Equipment.All)
                {
                    if (ownedEquipTemplates.Contains(def.Id))
                    {
                        skipped++;
                        continue;
                    }
                    var capacity = world.Assets.Inventory.InstanceCapacity(def.Container, def.Type);
                    var occupied = equipContainerCounts.GetValueOrDefault(def.Container);
                    if (occupied >= capacity)
                    {
                        skipped++;
                        continue;
                    }
                    EquipmentService.Grant(data, world.Assets, def, 1);
                    ownedEquipTemplates.Add(def.Id);
                    equipContainerCounts[def.Container] = occupied + 1;
                    equipAdded++;
                    if (def.IsFork) forksAdded++;
                    else airCurtainsAdded++;
                }
            }

            // 5. All CharacterAppearances (character fashions + other appearances/glides/etc.).
            foreach (var id in world.Assets.Appearance.AllAppearanceIds)
            {
                if (unlocked.Appearances.Add(id))
                {
                    unlockedChanged = true;
                    appearancesAdded++;
                }
            }

            // 6. All Avatars.
            foreach (var avatar in world.Assets.AvatarIds)
            {
                if (string.IsNullOrWhiteSpace(avatar) || string.Equals(avatar, "None", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (unlocked.Avatars.Add(avatar))
                {
                    unlockedChanged = true;
                    avatarsAdded++;
                }
            }

            if (unlockedChanged) SaveUnlocked(data, unlocked);

            // 7. All DiceSkins in gacha.v1.
            if (world.Assets.Gacha.DiceSkins.Count > 0)
            {
                var gacha = ReadGacha(data);
                var existingDice = new HashSet<string>(gacha.UnlockedDiceSkins, StringComparer.OrdinalIgnoreCase);
                var gachaChanged = false;
                foreach (var skin in world.Assets.Gacha.DiceSkins.Values.OrderBy(s => s.SkinId, StringComparer.Ordinal))
                {
                    if (existingDice.Add(skin.SkinId))
                    {
                        gacha.UnlockedDiceSkins.Add(skin.SkinId);
                        diceSkinsAdded++;
                        gachaChanged = true;
                    }
                }
                if (gachaChanged)
                    data.Features[GachaService.FeatureKey] = JsonSerializer.SerializeToElement(gacha);
            }
        });

        if (addedCharacters.Count > 0)
            world.Events.Publish(new CharactersAcquiredEvent(addedCharacters));
        world.Mail.SyncInventory();

        return new(
            addedCharacters.Count,
            ordinaryAdded,
            otherAdded,
            equipAdded,
            characterWeaponsAdded,
            airCurtainsAdded,
            forksAdded,
            foodItemsAdded,
            currencyItemsAdded,
            appearancesAdded,
            avatarsAdded,
            diceSkinsAdded,
            goldToppedUp,
            skipped);
    }

    private PlayerPersistence RequirePersistence() => world.Player.Persistence
        ?? throw new InvalidOperationException("发放指令需要已登录的持久化账号。");

    private string? FindCharacterKey(string itemId)
    {
        if (world.Assets.Characters.ContainsKey(itemId)) return itemId;
        foreach (var (key, def) in world.Assets.Characters)
        {
            if (string.Equals(key, itemId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(def.CharacterId, itemId, StringComparison.OrdinalIgnoreCase))
                return key;
        }
        return null;
    }

    private HashSet<string> BuildGachaCurrencySet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ExchangeTicket" };
        var gacha = world.Assets.Gacha;
        if (!string.IsNullOrWhiteSpace(gacha.GashaponBase.CurrencyId)) set.Add(gacha.GashaponBase.CurrencyId);
        if (!string.IsNullOrWhiteSpace(gacha.GashaponBase.ReplacementId)) set.Add(gacha.GashaponBase.ReplacementId);
        foreach (var module in gacha.Modules.Values)
        {
            if (module.MainCostItem != null) set.Add(module.MainCostItem.ItemId);
            if (module.SuperCostItem != null) set.Add(module.SuperCostItem.ItemId);
        }
        foreach (var box in gacha.BlindBoxes.Values)
        {
            foreach (var step in box.PaySteps) set.Add(step.ItemId);
        }
        return set;
    }

    private static void CreditInContainer(PlayerData data, string container, string id, long quantity, long maximum)
    {
        if (quantity <= 0 || quantity > maximum) throw new InvalidDataException($"Invalid credit quantity for {id}.");
        var matches = data.Inventory
            .Where(item => item.Container == container && string.Equals(item.TemplateId, id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.InstanceId)
            .ToArray();
        if (matches.Length > 0)
        {
            var total = matches.Aggregate(quantity, (sum, item) => checked(sum + item.Quantity));
            if (total > maximum) throw new InvalidDataException($"Adding {id} would exceed its stack limit ({maximum}).");
            matches[0].Quantity = checked(matches[0].Quantity + quantity);
            return;
        }
        var instanceId = data.NextItemId;
        data.NextItemId = checked(instanceId + 1);
        data.Inventory.Add(new() { InstanceId = instanceId, Container = container, TemplateId = id, Quantity = quantity });
    }

    private static Dictionary<string, long> BuildContainerTotals(PlayerData data, string container)
    {
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.Inventory)
        {
            if (item.Container != container) continue;
            totals[item.TemplateId] = totals.GetValueOrDefault(item.TemplateId) + item.Quantity;
        }
        return totals;
    }

    private static Dictionary<string, int> BuildBackpackContainerCounts(PlayerData data, InventoryCatalog catalog)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in data.Inventory)
        {
            if (item.Container != InventoryCatalog.Backpack) continue;
            if (catalog.FindItem(item.TemplateId) is { Ordinary: true } def)
            {
                var container = catalog.StackContainerForType(def.Type);
                counts[container] = counts.GetValueOrDefault(container) + 1;
            }
        }
        return counts;
    }

    private static Dictionary<string, int> BuildEquipContainerCounts(PlayerData data, GameData.Loaders.GameAssets assets)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in data.Inventory)
        {
            if (assets.Equipment.Find(item.TemplateId) is { } def
                && (item.Container == def.Container || item.Container == InventoryCatalog.Backpack))
            {
                counts[def.Container] = counts.GetValueOrDefault(def.Container) + 1;
            }
        }
        return counts;
    }

    private static (HashSet<string> Appearances, HashSet<string> Avatars) ReadUnlocked(PlayerData data)
    {
        if (!data.Features.TryGetValue(UnlockedAppearancesFeatureKey, out var el))
            return (new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        var parsed = el.Deserialize<UnlockedAppearanceState>() ?? new();
        return (
            new(parsed.Appearances ?? [], StringComparer.OrdinalIgnoreCase),
            new(parsed.Avatars ?? [], StringComparer.OrdinalIgnoreCase));
    }

    private static void SaveUnlocked(PlayerData data, (HashSet<string> Appearances, HashSet<string> Avatars) unlocked)
    {
        data.Features[UnlockedAppearancesFeatureKey] = JsonSerializer.SerializeToElement(new UnlockedAppearanceState
        {
            Appearances = unlocked.Appearances.Order(StringComparer.Ordinal).ToList(),
            Avatars = unlocked.Avatars.Order(StringComparer.Ordinal).ToList(),
        });
    }

    private static PersistentGachaState ReadGacha(PlayerData data)
    {
        if (data.Features.TryGetValue(GachaService.FeatureKey, out var el))
            return el.Deserialize<PersistentGachaState>() ?? new();
        return new();
    }
}
