using System.Text.Json;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class CustomMarkRecord
{
    public string UniqueId { get; set; } = "";
    public string LevelName { get; set; } = "";
    public string GameplayAreaId { get; set; } = "";
    public string FloorAreaId { get; set; } = "";
    public int Floor { get; set; }
    public double[] Location { get; set; } = [0, 0, 0];
    public int IconIndex { get; set; }
    public string Description { get; set; } = "";
}

public sealed partial class MapRecordService
{
    internal const string CustomMarksFeatureKey = "map.custom_marks.v1";
    private const int MaximumCustomMarks = 100;
    private PlayerPersistence Persistence => world.Player.Persistence
        ?? throw new InvalidOperationException("Custom marks require a player save.");

    // Read on demand, including on reconnect. Never publish a pending change before SavePlayer succeeds.
    internal IReadOnlyList<CustomMarkRecord> CustomMarks => ReadMarks(Persistence.Current).Where(IsHere).ToArray();

    private bool IsHere(CustomMarkRecord mark) => string.Equals(mark.LevelName, world.Map.Id, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mark.LevelName, world.Map.Path, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mark.LevelName, Level, StringComparison.OrdinalIgnoreCase);

    internal void AddCustomMark(CustomMarkRecord mark)
    {
        if (mark.LevelName.Length != 0 && !IsHere(mark)) throw new InvalidDataException("Custom mark belongs to another map.");
        mark.LevelName = world.Map.Id;
        mark.UniqueId = $"mark-{Guid.NewGuid():N}";
        ValidateMark(mark);
        ChangeMarks(marks =>
        {
            if (marks.Count(IsHere) >= MaximumCustomMarks) throw new InvalidOperationException("Custom mark limit reached.");
            marks.Add(mark);
        });
    }

    internal void ModifyCustomMark(string id, int iconIndex, string description) => ChangeMarks(marks =>
    {
        var mark = Find(marks, id);
        mark.IconIndex = iconIndex;
        mark.Description = description;
        ValidateMark(mark);
    });

    internal void DeleteCustomMark(string id) => ChangeMarks(marks => marks.Remove(Find(marks, id)));

    internal string[] ClearCustomMarks()
    {
        var ids = CustomMarks.Select(mark => mark.UniqueId).ToArray();
        if (ids.Length > 0) ChangeMarks(marks => marks.RemoveAll(IsHere));
        return ids;
    }

    private CustomMarkRecord Find(List<CustomMarkRecord> marks, string id) =>
        marks.SingleOrDefault(mark => mark.UniqueId == id && IsHere(mark))
            ?? throw new InvalidDataException("Unknown custom mark on this map.");

    private void ChangeMarks(Action<List<CustomMarkRecord>> change) => Persistence.Update(data =>
    {
        var marks = ReadMarks(data);
        change(marks);
        data.Features[CustomMarksFeatureKey] = JsonSerializer.SerializeToElement(marks);
    });

    private static List<CustomMarkRecord> ReadMarks(PlayerData data)
    {
        if (!data.Features.TryGetValue(CustomMarksFeatureKey, out var value)) return [];
        var marks = value.Deserialize<List<CustomMarkRecord>>() ?? throw new InvalidDataException("Missing saved map marks.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mark in marks)
        {
            ValidateMark(mark);
            if (!ids.Add(mark.UniqueId)) throw new InvalidDataException("Duplicate custom mark ID.");
        }
        return marks;
    }

    private static void ValidateMark(CustomMarkRecord mark)
    {
        static bool Invalid(string? text) => text == null || text.Length > 128 || text.Any(char.IsControl);
        if (mark == null || string.IsNullOrWhiteSpace(mark.UniqueId) || Invalid(mark.UniqueId) || Invalid(mark.LevelName)
            || Invalid(mark.GameplayAreaId) || Invalid(mark.FloorAreaId) || Invalid(mark.Description)
            || mark.IconIndex is < 0 or > 1000 || mark.Location is not [var x, var y, var z]
            || !WorldCatalog.IsValidPosition(new(x, y, z)))
            throw new InvalidDataException("Invalid custom map mark.");
    }
}
