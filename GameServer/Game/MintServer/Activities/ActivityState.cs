using MintServer.GameData.Catalogs;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintServer.GameServer.Game.MintServer.Activities;

public sealed class ActivityState
{
    [JsonRequired]
    public int Version { get; set; } = 1;
    [JsonRequired]
    public string Calendar { get; set; } = "";
    [JsonRequired]
    public long LastObservedUtc { get; set; }
    [JsonRequired]
    public int DailyPeriod { get; set; }
    [JsonRequired]
    public int WeeklyPeriod { get; set; }
    [JsonRequired]
    public long SignInCount { get; set; }
    [JsonRequired]
    public int Stamina { get; set; }
    [JsonRequired]
    public long RecoveryAtUtc { get; set; }
    [JsonRequired]
    public Dictionary<string, long> DailyProgress { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, long> WeeklyProgress { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, long> ActivityProgress { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, RewardReceipt> Receipts { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, string> Events { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, ActivityMail> Mail { get; set; } = new(StringComparer.Ordinal);
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed record RewardReceipt(long GrantedUtc, string Request, RewardItem[] Items);

public sealed class ActivityMail
{
    public string TemplateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Sender { get; set; } = "MintServer";
    public long SentUtc { get; set; }
    public long ExpiresUtc { get; set; }
    public RewardItem[] Rewards { get; set; } = [];
    public bool Read { get; set; }
    public bool Claimed { get; set; }
    public bool Deleted { get; set; }
    public bool Expired { get; set; }
    public bool Starred { get; set; }
    public int LifetimeSeconds { get; set; }
}

public enum ActivityResult { Applied, AlreadyApplied, NothingToClaim }
public sealed record CommissionStatus(string Id, string Period, int PeriodId, long Progress, long Target, bool Claimed);
public sealed record MilestoneStatus(string Id, long Target, bool Claimed);
public sealed record TimedActivityStatus(string Id, DateTimeOffset StartsUtc, DateTimeOffset EndsUtc,
    long Progress, bool Active, IReadOnlyList<MilestoneStatus> Milestones);
public sealed record MailStatus(string Id, string Title, string Body, long ExpiresUtc, bool Read, bool Claimed,
    bool Expired, IReadOnlyList<RewardItem> Rewards)
{
    public bool Starred { get; init; }
    public string Sender { get; init; } = "MintServer";
    public string Subtitle { get; init; } = "";
    public long SentUtc { get; init; }
}
public sealed record ActivityStatus(int DailyPeriod, int WeeklyPeriod, bool SignedIn, long SignInCount,
    int Stamina, int StaminaCapacity, long? NextRecoveryUtc, IReadOnlyList<CommissionStatus> Commissions,
    IReadOnlyList<TimedActivityStatus> Activities, IReadOnlyList<MailStatus> Mail, int RewardReceiptCount);
