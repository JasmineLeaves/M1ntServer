using System.Text.Json.Nodes;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed partial class GameAssets
{
    private static CharacterGrowthDefinition? ReadGrowth(JsonObject rows, string id)
    {
        var element = rows[id]?["ElementData"];
        if (element?["_type"]?.GetValue<string>() != "/Script/HTGame.CharacterItemData") return null;
        var values = element["value"];
        if (values?["PropModifyID"] == null || values["UpgradeModifyPackId"] == null || values["BreakthroughPackId"] == null) return null;
        return new(CharacterAttributeCatalog.Text(values, "PropModifyID", id),
            CharacterAttributeCatalog.Text(values, "UpgradeModifyPackId", id),
            CharacterAttributeCatalog.Text(values, "BreakthroughPackId", id));
    }

    private static CharacterAttributeCatalog ReadAttributeCatalog(
        IReadOnlyDictionary<string, (JsonObject Rows, string File)> tables, List<string> diagnostics)
    {
        var names = new[] { "DT_PlayerPackData", "DT_PlayerModifyPackData", "DT_CharacterBreakthroughDataTable" };
        var selected = new List<JsonObject>();
        var missing = new List<string>();
        foreach (var name in names)
        {
            var matches = tables.Where(pair => pair.Key.EndsWith("." + name, StringComparison.Ordinal)).ToArray();
            if (matches.Length > 1) throw Error(name, "ambiguous character attribute table");
            if (matches.Length == 0) missing.Add(name);
            else selected.Add(matches[0].Value.Rows);
        }
        if (missing.Count > 0)
        {
            diagnostics.Add($"Character attributes use explicit server defaults; missing tables: {string.Join(", ", missing)}. No partial growth is applied.");
            return CharacterAttributeCatalog.Empty;
        }
        return new(selected[0], selected[1], selected[2]);
    }
}
