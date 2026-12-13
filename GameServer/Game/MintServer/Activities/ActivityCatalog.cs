using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.NteProtocol.GameSdk;

namespace MintServer.GameServer.Game.MintServer.Activities;

public sealed record RewardItem(string TemplateId, long Quantity, string Container = "backpack");
public sealed record CommissionDefinition(string Id, string Period, string Event, long Target, RewardItem[] Rewards);
public sealed record MilestoneDefinition(string Id, long Target, RewardItem[] Rewards);
public sealed record ActivityDefinition(string Id, DateTimeOffset StartsUtc, DateTimeOffset EndsUtc,
    string Event, MilestoneDefinition[] Milestones);
public sealed record StaminaActionDefinition(string Id, int Cost, RewardItem[] Rewards);
public sealed record MailTemplateDefinition(string Id, string Title, string Body, int LifetimeSeconds, RewardItem[] Rewards)
{
    public string Sender { get; init; } = "MintServer";
    public string Subtitle { get; init; } = "";
}

/// <summary>Explicit server rules, independent of client RPC numbers and captured account state.</summary>
public sealed class ActivityRules
{
    public int Version { get; init; } = 1;
    public bool Enabled { get; init; }
    public int UtcOffsetMinutes { get; init; } = 480;
    public int ResetHour { get; init; } = 4;
    public int StaminaCapacity { get; init; } = 120;
    public int StaminaRecoverySeconds { get; init; } = 360;
    public RewardItem[][] SignInRewards { get; init; } = [];
    public CommissionDefinition[] Commissions { get; init; } = [];
    public ActivityDefinition[] Activities { get; init; } = [];
    public StaminaActionDefinition[] StaminaActions { get; init; } = [];
    public MailTemplateDefinition[] MailTemplates { get; init; } = [];
}

public sealed class ActivityCatalog
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static ActivityCatalog Empty { get; } = new(new());
    internal ActivityRules Rules { get; }
    internal InventoryCatalog Inventory { get; }
    public bool Enabled => Rules.Enabled;

    public ActivityCatalog(ActivityRules rules, InventoryCatalog? inventory = null)
    {
        // A caller retaining its input arrays cannot change live reward rules.
        Rules = JsonSerializer.Deserialize<ActivityRules>(JsonSerializer.Serialize(rules, JsonOptions), JsonOptions)
            ?? throw new InvalidDataException("Empty activity rules.");
        Inventory = inventory ?? InventoryCatalog.Empty;
        Validate();
    }

    public static ActivityCatalog Load(string path, InventoryCatalog? inventory = null)
    {
        if (!File.Exists(path)) return Empty;
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Activity rules exceed 1 MiB.");
        try
        {
            return new(JsonSerializer.Deserialize<ActivityRules>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("Empty activity rules."), inventory);
        }
        catch (JsonException exception) { throw new InvalidDataException("Invalid activity rules: " + path, exception); }
    }

    internal static void ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128
            || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.')))
            throw new InvalidDataException("Activity identifiers require 1-128 ASCII letters, digits, '.', '_' or '-'.");
    }

    internal static void ValidateRewards(RewardItem[] rewards)
    {
        if (rewards == null || rewards.Length > 100) throw new InvalidDataException("Invalid reward list.");
        foreach (var item in rewards)
        {
            if (item == null || item.Quantity <= 0) throw new InvalidDataException("Reward quantities must be positive.");
            ValidateId(item.TemplateId);
            ValidateId(item.Container);
        }
        if (rewards.Select(item => (item.Container, item.TemplateId)).Distinct().Count() != rewards.Length)
            throw new InvalidDataException("Duplicate reward item in a bundle.");
    }

    internal static void ValidateMailRewards(RewardItem[] rewards)
    {
        ValidateRewards(rewards);
        if (rewards.Any(item => item.Quantity > int.MaxValue))
            throw new InvalidDataException("Native mail supports ordinary backpack attachments with int32 quantities.");
        // Reject before delivery: an oversized saved attachment would prevent the shared SDK snapshot from being sent.
        if (MailAttachments(rewards).Length > MapRecordArchive.MaximumMailAttachmentLength)
            throw new InvalidDataException("Mail attachments exceed the GameSDK record budget.");
    }

    internal static string MailAttachments(IEnumerable<RewardItem> rewards) => string.Join(';', rewards.Select(item =>
        item.TemplateId + "," + item.Quantity.ToString(CultureInfo.InvariantCulture)));

    private void ValidateRewardStacks(RewardItem[] rewards)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in rewards)
        {
            Inventory.ValidateStack(item.TemplateId, item.Container, item.Quantity);
            if (!ids.Add(item.TemplateId)) throw new InvalidDataException("Duplicate reward item in a bundle.");
        }
    }

    private void Validate()
    {
        if (Rules.Version != 1 || Rules.UtcOffsetMinutes is < -840 or > 840 || Rules.ResetHour is < 0 or > 23
            || Rules.StaminaCapacity is < 1 or > 100000 || Rules.StaminaRecoverySeconds is < 1 or > 86400
            || Rules.SignInRewards == null || Rules.SignInRewards.Length > 366
            || Rules.Commissions == null || Rules.Activities == null || Rules.StaminaActions == null || Rules.MailTemplates == null)
            throw new InvalidDataException("Invalid activity calendar, stamina or rule collection.");
        foreach (var rewards in Rules.SignInRewards)
        {
            ValidateRewards(rewards);
            ValidateRewardStacks(rewards);
        }
        Unique(Rules.Commissions, row => row.Id);
        foreach (var row in Rules.Commissions)
        {
            ValidateId(row.Event);
            if (row.Period is not ("daily" or "weekly") || row.Target <= 0)
                throw new InvalidDataException("Commissions require daily/weekly periods and positive targets.");
            ValidateRewards(row.Rewards);
            ValidateRewardStacks(row.Rewards);
        }
        Unique(Rules.Activities, row => row.Id);
        foreach (var row in Rules.Activities)
        {
            ValidateId(row.Event);
            if (row.StartsUtc >= row.EndsUtc || row.Milestones == null || row.Milestones.Length == 0)
                throw new InvalidDataException("Activities require a time window and milestones.");
            Unique(row.Milestones, milestone => milestone.Id);
            foreach (var milestone in row.Milestones)
            {
                if (milestone.Target <= 0) throw new InvalidDataException("Activity targets must be positive.");
                ValidateRewards(milestone.Rewards);
                ValidateRewardStacks(milestone.Rewards);
            }
        }
        Unique(Rules.StaminaActions, row => row.Id);
        foreach (var row in Rules.StaminaActions)
        {
            if (row.Cost < 1 || row.Cost > Rules.StaminaCapacity) throw new InvalidDataException("Invalid stamina action cost.");
            ValidateRewards(row.Rewards);
            ValidateRewardStacks(row.Rewards);
        }
        Unique(Rules.MailTemplates, row => row.Id);
        foreach (var row in Rules.MailTemplates)
        {
            if (string.IsNullOrWhiteSpace(row.Title) || row.Title.Length > 256 || row.Body == null || row.Body.Length > 8192
                || row.LifetimeSeconds is < 1 or > 31536000 || row.Body.Contains('\0') || row.Title.Contains('\0')
                || string.IsNullOrWhiteSpace(row.Sender) || row.Sender.Length > 128 || row.Sender.Contains('\0')
                || row.Subtitle == null || row.Subtitle.Length > 256 || row.Subtitle.Contains('\0'))
                throw new InvalidDataException("Invalid mail template.");
            ValidateMailRewards(row.Rewards);
            ValidateRewardStacks(row.Rewards);
        }
    }

    private static void Unique<T>(T[] rows, Func<T, string> id)
    {
        if (rows.Length > 1000) throw new InvalidDataException("Too many activity definitions.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row == null) throw new InvalidDataException("Null activity definition.");
            var key = id(row);
            ValidateId(key);
            if (!ids.Add(key)) throw new InvalidDataException("Duplicate activity identifier: " + key);
        }
    }
}
