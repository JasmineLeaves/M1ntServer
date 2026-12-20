using System.Text.Json;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed record CampPlanNameRecord(string RoomId, int PlanIndex, string PlanName);

/// <summary>Player-owned camp preset labels, committed before the PlayerState array is published.</summary>
internal sealed class CampPlanNameService(MintServerPlayerService player) : IPlayerModule
{
    internal const string FeatureKey = "camp.plan_names.165.v1";

    // The 1.6.5 room data table contains these seven room IDs. RoomDataAsset has three
    // default FText slots, but the text itself is unresolved, so we only admit indices 0..2.
    private static readonly HashSet<string> RoomIds = new(StringComparer.Ordinal)
    {
        "bigword_LLL_1", "bigword_LLL_2", "bigword_LL_1", "bigword_LL_2",
        "bigword_LL_3", "bigword_L_1", "bigword_L_2"
    };

    private List<CampPlanNameRecord> _sessionNames = [];

    public IReadOnlyList<CampPlanNameValue> Snapshot() => Project(ReadSaved()).ToArray();

    public bool Set(string roomId, int planIndex, string planName)
    {
        if (!RoomIds.Contains(roomId) || planIndex is < 0 or >= 3
            || planName.Length > 128 || planName.Any(char.IsControl))
            throw new InvalidDataException("Camp plan room, index or label is invalid.");

        var candidate = ReadSaved();
        var existing = candidate.FindIndex(row => row.RoomId == roomId && row.PlanIndex == planIndex);
        var replacement = new CampPlanNameRecord(roomId, planIndex, planName);
        if (existing >= 0)
        {
            if (candidate[existing] == replacement) return false;
            candidate[existing] = replacement;
        }
        else
        {
            candidate.Add(replacement);
        }
        candidate.Sort(static (left, right) =>
        {
            var roomOrder = string.CompareOrdinal(left.RoomId, right.RoomId);
            return roomOrder != 0 ? roomOrder : left.PlanIndex.CompareTo(right.PlanIndex);
        });

        var encoded = JsonSerializer.SerializeToElement(candidate);
        if (player.Persistence is { } persistence)
            persistence.SetFeature(FeatureKey, encoded);
        else
            _sessionNames = candidate;

        if (player.StateGuid.Valid)
            player.World.ActorObject(player.StateGuid).Layout.Set("camp_plan_names", Project(candidate).ToArray());
        return true;
    }

    private List<CampPlanNameRecord> ReadSaved()
    {
        if (player.Data is not { } data || !data.Features.TryGetValue(FeatureKey, out var value))
            return _sessionNames.ToList();
        var rows = value.Deserialize<List<CampPlanNameRecord>>()
            ?? throw new InvalidDataException("Saved camp preset labels are malformed.");
        var keys = new HashSet<(string RoomId, int PlanIndex)>();
        foreach (var row in rows)
        {
            if (row is null || !RoomIds.Contains(row.RoomId) || row.PlanIndex is < 0 or >= 3
                || row.PlanName is null || row.PlanName.Length > 128 || row.PlanName.Any(char.IsControl)
                || !keys.Add((row.RoomId, row.PlanIndex)))
                throw new InvalidDataException("Saved camp preset labels contain an invalid or duplicate entry.");
        }
        return rows;
    }

    private static IEnumerable<CampPlanNameValue> Project(IEnumerable<CampPlanNameRecord> rows) =>
        rows.Select(row => new CampPlanNameValue(UnrealName.Custom(row.RoomId), row.PlanIndex, row.PlanName));
}
