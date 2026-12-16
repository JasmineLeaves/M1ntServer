namespace MintServer.GameServer.Game.MintServer.Assets;

// Every rideable vehicle in the 1.5.14 client is owned through a backpack key item
// defined by Resources/data/DataTable/Vehicle/DT_VehicleItemData.jsonl (row name = item id;
// item types ITEM_TYPE_VEHICLE_KEY / ITEM_TYPE_LIMITED_COUNT_VEHICLE_KEY /
// ITEM_TYPE_SMART_VEHICLE_KEY, all stored in the native IMPORTANT container).
// The ids below are exactly the 41 rows of that table.
internal static class VehicleKeys
{
    public static readonly string[] AllIds =
    [
        "vehicle002", "vehicle003", "vehicle004", "vehicle006", "Vehicle007", "vehicle008",
        "vehicle010", "Vehicle015", "vehicle016", "vehicle017", "vehicle018", "vehicle020",
        "vehicle021", "vehicle026", "vehicle024", "vehicle002_oneoff", "Vehicle003_oneoff",
        "Vehicle004_oneoff", "Vehicle007_oneoff", "Vehicle008_oneoff", "vehicle023", "vehicle031",
        "vehicle030", "vehicle032", "SmartVehicleKey", "vehicle039", "Vehicle014", "Vehicle044",
        "vehicle013", "vehicle043", "vehicle037", "vehicle038", "Vehicle055", "vehicle045",
        "vehicle047", "Vehicle060a", "Vehicle060b", "Vehicle060c", "Vehicle009a_Kuba",
        "Vehicle031a_Kuba", "Vehicle031b",
    ];
}