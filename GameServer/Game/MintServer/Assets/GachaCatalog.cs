using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed record GachaItemAmount(string ItemId, long Quantity);

public sealed record MonopolyCellDropDefinition(string CellType, byte CellClass, string DropId);

public sealed record LotteryGiftRequirement(string DropId, int NeedMaxCount);

public sealed record LotteryModuleDefinition(
    string ModuleId,
    string AssetName,
    bool IsActivityPool,
    string PoolTypeId,
    GachaItemAmount? MainCostItem,
    GachaItemAmount? SuperCostItem,
    int PoolGuaranteeCount,
    int PoolUpgradeCount,
    string GuaranteeDropId,
    string DiceExtraDropId,
    IReadOnlyList<string> CharacterIds,
    IReadOnlyList<string> SkinIds,
    IReadOnlyList<string> ForkIds,
    IReadOnlyList<string> NormalIds,
    IReadOnlyList<MonopolyCellDropDefinition> DropDatas,
    IReadOnlyList<LotteryGiftRequirement> GiftDatas);

public sealed record GashaponBaseConfig(
    string CurrencyId,
    int OneCurrencyNum,
    int TenCurrencyNum,
    string ReplacementId,
    int ReplacementFraction);

public sealed record GashaponPoolDefinition(string PoolId, string DropId, string MinItemQuality);

public sealed record BlindBoxPayStep(string ItemId, int MinCount, int MaxCount, long Price);

public sealed record BlindBoxGiftDefinition(
    string ItemId,
    long ItemAmount,
    IReadOnlyList<int> WeightList,
    int GiftAmount,
    bool Rare);

public sealed record BlindBoxPoolDefinition(
    string BoxId,
    byte LotteryType,
    IReadOnlyList<BlindBoxGiftDefinition> Gifts,
    IReadOnlyList<BlindBoxPayStep> PaySteps);

public sealed record DiceSkinDefinition(string SkinId, bool IsDefault, bool AutoUnlock);

public sealed record DropGroupEntry(string SequenceId, double Weight, int MinLevel, int MaxLevel);

public sealed record DropSequenceItem(string ItemId, long Quantity, double Weight);

/// <summary>Catalog of offline-extracted Gacha, Monopoly, Blind-box, Dice skin, and Drop tables.</summary>
public sealed class GachaCatalog
{
    private const string CatalogFile = "GachaCatalog.json";

    public static GachaCatalog Empty { get; } = new(
        FrozenDictionary<string, LotteryModuleDefinition>.Empty,
        [],
        new("DSDshop_RaffleTickets", 1, 10, "fons", 4000),
        FrozenDictionary<string, GashaponPoolDefinition>.Empty,
        FrozenDictionary<string, BlindBoxPoolDefinition>.Empty,
        FrozenDictionary<string, DiceSkinDefinition>.Empty,
        FrozenDictionary<string, IReadOnlyList<DropGroupEntry>>.Empty,
        FrozenDictionary<string, IReadOnlyList<DropSequenceItem>>.Empty);

    public FrozenDictionary<string, LotteryModuleDefinition> Modules { get; }
    public IReadOnlyList<string> OrderedModuleIds { get; }
    public GashaponBaseConfig GashaponBase { get; }
    public FrozenDictionary<string, GashaponPoolDefinition> GashaponPools { get; }
    public FrozenDictionary<string, BlindBoxPoolDefinition> BlindBoxes { get; }
    internal FrozenSet<string> GashaponPrizeIds { get; }
    public FrozenDictionary<string, DiceSkinDefinition> DiceSkins { get; }
    public FrozenDictionary<string, IReadOnlyList<DropGroupEntry>> DropGroups { get; }
    public FrozenDictionary<string, IReadOnlyList<DropSequenceItem>> DropSequences { get; }
    public bool Available => Modules.Count > 0 || GashaponPools.Count > 0 || BlindBoxes.Count > 0;

    private GachaCatalog(
        FrozenDictionary<string, LotteryModuleDefinition> modules,
        IReadOnlyList<string> orderedModuleIds,
        GashaponBaseConfig gashaponBase,
        FrozenDictionary<string, GashaponPoolDefinition> gashaponPools,
        FrozenDictionary<string, BlindBoxPoolDefinition> blindBoxes,
        FrozenDictionary<string, DiceSkinDefinition> diceSkins,
        FrozenDictionary<string, IReadOnlyList<DropGroupEntry>> dropGroups,
        FrozenDictionary<string, IReadOnlyList<DropSequenceItem>> dropSequences)
    {
        Modules = modules;
        OrderedModuleIds = orderedModuleIds;
        GashaponBase = gashaponBase;
        GashaponPools = gashaponPools;
        BlindBoxes = blindBoxes;
        DiceSkins = diceSkins;
        DropGroups = dropGroups;
        DropSequences = dropSequences;
        GashaponPrizeIds = gashaponPools.Values
            .SelectMany(pool => dropGroups.TryGetValue(pool.DropId, out var groups)
                ? groups.Select(group => group.SequenceId) : [pool.DropId])
            .SelectMany(sequence => dropSequences.GetValueOrDefault(sequence) ?? [])
            .Select(item => item.ItemId).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public static GachaCatalog Load(string directory)
    {
        var path = Path.Combine(directory, CatalogFile);
        if (!File.Exists(path)) return Empty;

        var root = GameAssets.ReadCatalog(path) as JsonObject
            ?? throw new InvalidDataException($"Invalid Gacha catalog: {path}");
        if (root["Format"]?.GetValue<string>() != "MintServerGacha-v1"
            || (root["BuildSha256"]?.GetValue<string>() is { } sha && !MintServerProtocolProfiles.IsKnownClientSha256(sha)))
        {
            throw new InvalidDataException($"Invalid or unrecognized Gacha catalog header: {path}");
        }

        var manager = root["LotteryManager"] as JsonObject ?? new JsonObject();
        var rawModules = root["LotteryModules"] as JsonObject ?? new JsonObject();
        var tables = root["Tables"] as JsonObject ?? new JsonObject();

        var modules = ReadModules(manager, rawModules, out var orderedModuleIds);
        var gashaponBase = ReadGashaponBase(tables["DT_GashaponBaseDataConfig"] as JsonObject);
        var gashaponPools = ReadGashaponPools(tables["DT_GashaponPoolDataConfig"] as JsonObject);
        var blindBoxes = ReadBlindBoxes(
            tables["DT_GashaponLotteryData"] as JsonObject,
            tables["DT_GashaponLotteryGlobal"] as JsonObject);
        var diceSkins = ReadDiceSkins(tables["DT_MonopolyDiceSkinConfig"] as JsonObject);
        var dropGroups = ReadDropGroups(tables["ClientDropGroupDataTable"] as JsonObject);
        var dropSequences = ReadDropSequences(tables["DropSequenceDataTable"] as JsonObject);

        return new(modules, orderedModuleIds, gashaponBase, gashaponPools, blindBoxes, diceSkins, dropGroups, dropSequences);
    }

    public GachaItemAmount? RollDrop(string? dropId, Random rng, int playerLevel = 1)
    {
        if (string.IsNullOrWhiteSpace(dropId) || dropId == "None") return null;
        if (!DropGroups.TryGetValue(dropId, out var entries) || entries.Count == 0)
        {
            return RollSequence(dropId, rng);
        }

        var eligible = entries.Where(e => playerLevel >= e.MinLevel && (e.MaxLevel <= 0 || playerLevel <= e.MaxLevel)).ToArray();
        if (eligible.Length == 0) eligible = entries.ToArray();
        var pickedGroup = PickWeighted(eligible, e => Math.Max(0.0, e.Weight), rng);
        return pickedGroup == null ? null : RollSequence(pickedGroup.SequenceId, rng);
    }

    public GachaItemAmount? RollSequence(string? sequenceId, Random rng)
    {
        if (string.IsNullOrWhiteSpace(sequenceId) || sequenceId == "None") return null;
        if (!DropSequences.TryGetValue(sequenceId, out var items) || items.Count == 0) return null;
        var picked = PickWeighted(items, i => Math.Max(0.0, i.Weight), rng);
        if (picked == null || string.IsNullOrWhiteSpace(picked.ItemId) || picked.ItemId == "None") return null;
        return new(picked.ItemId, Math.Max(1L, picked.Quantity));
    }

    private static T? PickWeighted<T>(IReadOnlyList<T> items, Func<T, double> weightOf, Random rng)
    {
        if (items.Count == 0) return default;
        double total = 0;
        foreach (var item in items) total += weightOf(item);
        if (total <= 0) return items[rng.Next(items.Count)];
        var roll = rng.NextDouble() * total;
        double acc = 0;
        foreach (var item in items)
        {
            acc += weightOf(item);
            if (roll <= acc) return item;
        }
        return items[^1];
    }

    private static FrozenDictionary<string, LotteryModuleDefinition> ReadModules(
        JsonObject manager,
        JsonObject rawModules,
        out IReadOnlyList<string> orderedModuleIds)
    {
        var assetByModuleId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manager["ModuleDefaultMap"] as JsonArray ?? [])
        {
            if (entry is not JsonObject obj) continue;
            var moduleId = obj["Key"]?.GetValue<string>();
            var valObj = obj["Value"] as JsonObject;
            var objPath = valObj?["ObjectPath"]?.GetValue<string>() ?? "";
            var assetName = ExtractAssetName(objPath);
            if (!string.IsNullOrWhiteSpace(moduleId) && !string.IsNullOrWhiteSpace(assetName))
                assetByModuleId[moduleId] = assetName;
        }

        var priorities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manager["MonopolyModuleDefines"] as JsonArray ?? [])
        {
            if (entry is not JsonObject obj) continue;
            var id = obj["ModuleID"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(id))
                priorities[id] = obj["Priority"]?.GetValue<int>() ?? int.MaxValue;
        }

        var result = new Dictionary<string, LotteryModuleDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var (moduleId, assetName) in assetByModuleId)
        {
            if (rawModules[assetName] is not JsonObject mod) continue;
            var mainCost = ReadCost(mod["MainCostItem"] as JsonObject);
            var superCost = ReadCost(mod["SuperCostItem"] as JsonObject);
            var dropDatas = new List<MonopolyCellDropDefinition>();
            foreach (var d in mod["ModuleDropDatas"] as JsonArray ?? [])
            {
                if (d is not JsonObject dObj) continue;
                var cellType = dObj["CellType"]?.GetValue<string>() ?? "";
                var dropId = dObj["DropID"]?.GetValue<string>() ?? "";
                var cellClass = ParseMonopolyCellType(dObj["CellClass"]?.GetValue<string>());
                if (!string.IsNullOrWhiteSpace(cellType))
                    dropDatas.Add(new(cellType, cellClass, dropId));
            }
            var giftDatas = new List<LotteryGiftRequirement>();
            foreach (var g in mod["LotteryGiftDatas"] as JsonArray ?? [])
            {
                if (g is not JsonObject gObj) continue;
                var dropId = gObj["DropID"]?.GetValue<string>() ?? "";
                var need = gObj["NeedMaxCount"]?.GetValue<int>() ?? 0;
                if (!string.IsNullOrWhiteSpace(dropId))
                    giftDatas.Add(new(dropId, need));
            }

            result[moduleId] = new(
                moduleId,
                assetName,
                mod["bActivityPool"]?.GetValue<bool>() ?? false,
                mod["PoolTypeID"]?.GetValue<string>() ?? "",
                mainCost,
                superCost,
                Math.Max(1, mod["PoolGuaranteeCount"]?.GetValue<int>() ?? 90),
                Math.Max(1, mod["PoolUpgradeCount"]?.GetValue<int>() ?? 70),
                mod["GuaranteeDropId"]?.GetValue<string>() ?? "",
                mod["DiceExtraDropId"]?.GetValue<string>() ?? "",
                ReadNameList(mod["CharacterIds"] as JsonArray),
                ReadNameList(mod["SkinIds"] as JsonArray),
                ReadNameList(mod["ForkIds"] as JsonArray),
                ReadNameList(mod["NormalIds"] as JsonArray),
                dropDatas.AsReadOnly(),
                giftDatas.AsReadOnly());
        }

        orderedModuleIds = result.Keys
            .OrderBy(k => priorities.GetValueOrDefault(k, int.MaxValue))
            .ThenBy(k => k, StringComparer.Ordinal)
            .ToArray();
        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static GashaponBaseConfig ReadGashaponBase(JsonObject? rows)
    {
        if (rows != null)
        {
            foreach (var (_, rowNode) in rows)
            {
                if (rowNode is not JsonObject row) continue;
                return new(
                    row["CurrencyID"]?.GetValue<string>() ?? "DSDshop_RaffleTickets",
                    Math.Max(1, row["OneCurrencyNum"]?.GetValue<int>() ?? 1),
                    Math.Max(1, row["TenCurrencyNum"]?.GetValue<int>() ?? 10),
                    row["ReplacementID"]?.GetValue<string>() ?? "fons",
                    row["ReplacementFraction"]?.GetValue<int>() ?? 4000);
            }
        }
        return Empty.GashaponBase;
    }

    private static FrozenDictionary<string, GashaponPoolDefinition> ReadGashaponPools(JsonObject? rows)
    {
        var result = new Dictionary<string, GashaponPoolDefinition>(StringComparer.OrdinalIgnoreCase);
        if (rows == null) return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rowNode) in rows)
        {
            if (rowNode is not JsonObject row) continue;
            result[key] = new(
                key,
                row["DropID"]?.GetValue<string>() ?? "",
                row["MinItemQuality"]?.GetValue<string>() ?? "");
        }
        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, BlindBoxPoolDefinition> ReadBlindBoxes(JsonObject? lotteryData, JsonObject? lotteryGlobal)
    {
        var result = new Dictionary<string, BlindBoxPoolDefinition>(StringComparer.OrdinalIgnoreCase);
        if (lotteryData == null || lotteryGlobal == null)
            return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        foreach (var (boxId, rowNode) in lotteryData)
        {
            if (rowNode is not JsonObject row) continue;
            var globalId = row["GashaponGlobalID"]?.GetValue<string>() ?? boxId;
            var typeStr = row["GashaponLotteryType"]?.GetValue<string>() ?? "";
            byte lotteryType = typeStr.EndsWith("GashaponLottery_Type_Common", StringComparison.Ordinal) ? (byte)1 : (byte)0;
            if (lotteryGlobal[globalId] is not JsonObject gObj) continue;

            var gifts = new List<BlindBoxGiftDefinition>();
            foreach (var gNode in gObj["GiftList"] as JsonArray ?? [])
            {
                if (gNode is not JsonObject g) continue;
                var itemId = g["ItemID"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(itemId) || itemId == "None") continue;
                var weights = new List<int>();
                foreach (var w in g["WeightList"] as JsonArray ?? [])
                    if (w is JsonValue wv && wv.TryGetValue<int>(out var wi)) weights.Add(wi);
                gifts.Add(new(
                    itemId,
                    Math.Max(1L, g["ItemAmout"]?.GetValue<long>() ?? 1),
                    weights.AsReadOnly(),
                    Math.Max(1, g["GiftAmout"]?.GetValue<int>() ?? 1),
                    g["bRare"]?.GetValue<bool>() ?? false));
            }

            var paySteps = new List<BlindBoxPayStep>();
            foreach (var pNode in gObj["PayItemList"] as JsonArray ?? [])
            {
                if (pNode is not JsonObject p) continue;
                var itemId = p["ItemID"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(itemId)) continue;
                foreach (var infoNode in p["PayInfoList"] as JsonArray ?? [])
                {
                    if (infoNode is not JsonObject info) continue;
                    paySteps.Add(new(
                        itemId,
                        info["MinCount"]?.GetValue<int>() ?? 0,
                        info["MaxCount"]?.GetValue<int>() ?? 0,
                        Math.Max(0L, info["Price"]?.GetValue<long>() ?? 0)));
                }
            }

            result[boxId] = new(boxId, lotteryType, gifts.AsReadOnly(), paySteps.AsReadOnly());
        }
        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, DiceSkinDefinition> ReadDiceSkins(JsonObject? rows)
    {
        var result = new Dictionary<string, DiceSkinDefinition>(StringComparer.OrdinalIgnoreCase);
        if (rows == null) return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rowNode) in rows)
        {
            if (rowNode is not JsonObject row) continue;
            var skinId = row["DiceSkinId"]?.GetValue<string>() ?? key;
            result[skinId] = new(
                skinId,
                row["bIsDefault"]?.GetValue<bool>() ?? false,
                row["bAutoUnlock"]?.GetValue<bool>() ?? false);
        }
        return result.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, IReadOnlyList<DropGroupEntry>> ReadDropGroups(JsonObject? rows)
    {
        var grouped = new Dictionary<string, List<DropGroupEntry>>(StringComparer.OrdinalIgnoreCase);
        if (rows == null) return FrozenDictionary<string, IReadOnlyList<DropGroupEntry>>.Empty;
        foreach (var (rowKey, rowNode) in rows)
        {
            if (rowNode is not JsonObject row) continue;
            var baseId = StripNumericSuffix(rowKey);
            var seqId = row["SequenceId"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(seqId)) continue;
            if (!grouped.TryGetValue(baseId, out var list))
                grouped[baseId] = list = [];
            list.Add(new(
                seqId,
                row["SequenceWeight"]?.GetValue<double>() ?? 1.0,
                row["MinLevel"]?.GetValue<int>() ?? 0,
                row["MaxLevel"]?.GetValue<int>() ?? 100));
        }
        return grouped.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<DropGroupEntry>)kv.Value.AsReadOnly(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, IReadOnlyList<DropSequenceItem>> ReadDropSequences(JsonObject? rows)
    {
        var grouped = new Dictionary<string, List<DropSequenceItem>>(StringComparer.OrdinalIgnoreCase);
        if (rows == null) return FrozenDictionary<string, IReadOnlyList<DropSequenceItem>>.Empty;
        foreach (var (rowKey, rowNode) in rows)
        {
            if (rowNode is not JsonObject row) continue;
            var baseId = StripNumericSuffix(rowKey);
            var itemId = row["ItemID"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(itemId)) continue;
            if (!grouped.TryGetValue(baseId, out var list))
                grouped[baseId] = list = [];
            list.Add(new(
                itemId,
                Math.Max(1L, row["Num"]?.GetValue<long>() ?? 1),
                row["Weight"]?.GetValue<double>() ?? 1.0));
        }
        return grouped.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<DropSequenceItem>)kv.Value.AsReadOnly(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string StripNumericSuffix(string key)
    {
        var idx = key.LastIndexOf('_');
        if (idx > 0 && idx + 1 < key.Length && key.AsSpan(idx + 1).IndexOfAnyExceptInRange('0', '9') < 0)
            return key[..idx];
        return key;
    }

    private static GachaItemAmount? ReadCost(JsonObject? obj)
    {
        if (obj == null) return null;
        var id = obj["ItemID"]?.GetValue<string>() ?? "";
        var count = obj["ItemCount"]?.GetValue<long>() ?? 0;
        return string.IsNullOrWhiteSpace(id) || id == "None" || count <= 0 ? null : new(id, count);
    }

    private static IReadOnlyList<string> ReadNameList(JsonArray? arr) =>
        (arr ?? []).Select(n => n?.GetValue<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != "None")
            .Select(s => s!)
            .ToArray();

    private static string ExtractAssetName(string objectPath)
    {
        if (string.IsNullOrWhiteSpace(objectPath)) return "";
        var slash = objectPath.LastIndexOf('/');
        var tail = slash >= 0 ? objectPath[(slash + 1)..] : objectPath;
        var dot = tail.IndexOf('.');
        return dot >= 0 ? tail[..dot] : tail;
    }

    private static byte ParseMonopolyCellType(string? name) => name switch
    {
        "EMonopolyBoardCellType::EMBCT_Dice_1" => 1,
        "EMonopolyBoardCellType::EMBCT_Dice_4" => 2,
        "EMonopolyBoardCellType::EMBCT_Character" => 3,
        "EMonopolyBoardCellType::EMBCT_Character_4" => 4,
        "EMonopolyBoardCellType::EMBCT_Fork_4" => 5,
        "EMonopolyBoardCellType::EMBCT_Box" => 6,
        "EMonopolyBoardCellType::EMBCT_SuperBox" => 7,
        "EMonopolyBoardCellType::EMBCT_Chess_4" => 8,
        "EMonopolyBoardCellType::EMBCT_Chess_8" => 9,
        "EMonopolyBoardCellType::EMBCT_Chess_50" => 10,
        "EMonopolyBoardCellType::EMBCT_Chess_30" => 11,
        "EMonopolyBoardCellType::EMBCT_Character_Skin" => 12,
        "EMonopolyBoardCellType::EMBCT_Vehicle_Skin" => 13,
        "EMonopolyBoardCellType::EMBCT_Glider_Skin" => 14,
        "EMonopolyBoardCellType::EMBCT_Chess_16" => 15,
        "EMonopolyBoardCellType::EMBCT_Cell_Guarantee" => 50,
        _ => 0,
    };
}
