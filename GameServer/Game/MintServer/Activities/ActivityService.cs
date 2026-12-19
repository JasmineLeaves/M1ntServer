using MintServer.GameData.Catalogs;
using System.Globalization;
using System.Text.Json;
using MintServer.Database;
using MintServer.Authentication;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Activities;

/// <summary>World-thread business operations; grants and receipts share the player save transaction.</summary>
public sealed class ActivityService(PlayerPersistence persistence, ActivityCatalog catalog, TimeProvider? clock = null)
{
    public const string FeatureKey = "activities.v1";
    private const int MaximumRecords = 10000;
    private const string WelcomeMaterial = "SkillUpMaterial_01_lv1";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _nextTick;
    private ActivityRules Rules => catalog.Rules;
    private string Calendar => string.Create(CultureInfo.InvariantCulture, $"{Rules.UtcOffsetMinutes}:{Rules.ResetHour}");

    public ActivityStatus Status() => Run((_, state, now) => new ActivityStatus(state.DailyPeriod, state.WeeklyPeriod,
        state.Receipts.ContainsKey(Key("signin", state.DailyPeriod)), state.SignInCount, state.Stamina, Rules.StaminaCapacity,
        state.Stamina < Rules.StaminaCapacity ? state.RecoveryAtUtc + Rules.StaminaRecoverySeconds : null,
        Rules.Commissions.Select(row => new CommissionStatus(row.Id, row.Period, Period(state, row),
            Progress(state, row).GetValueOrDefault(row.Id), row.Target,
            state.Receipts.ContainsKey(Key("commission", row.Id, Period(state, row))))).ToArray(),
        Rules.Activities.Select(row => new TimedActivityStatus(row.Id, row.StartsUtc, row.EndsUtc,
            state.ActivityProgress.GetValueOrDefault(row.Id), Active(row, now), row.Milestones.Select(milestone =>
                new MilestoneStatus(milestone.Id, milestone.Target,
                    state.Receipts.ContainsKey(Key("activity", row.Id, milestone.Id)))).ToArray())).ToArray(),
        state.Mail.Where(row => !row.Value.Deleted).Select(row => new MailStatus(row.Key, row.Value.Title, row.Value.Body,
            row.Value.ExpiresUtc, row.Value.Read, row.Value.Claimed, row.Value.Expired || (!row.Value.Starred && now >= row.Value.ExpiresUtc),
            Array.AsReadOnly(Attachments(row.Value).ToArray())) { Starred = row.Value.Starred, Sender = row.Value.Sender,
                Subtitle = row.Value.Subtitle, SentUtc = row.Value.SentUtc }).ToArray(), state.Receipts.Count));

    public void Tick()
    {
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        if (now < _nextTick) return;
        Run((_, _, _) => true);
    }

    public ActivityResult SignIn() => Run((data, state, now) =>
    {
        if (Rules.SignInRewards.Length == 0) throw new InvalidOperationException("Sign-in rewards are not configured.");
        var key = Key("signin", state.DailyPeriod);
        if (state.Receipts.ContainsKey(key)) return ActivityResult.AlreadyApplied;
        Grant(data, state, key, "", Rules.SignInRewards[(int)(state.SignInCount % Rules.SignInRewards.Length)], now);
        state.SignInCount = checked(state.SignInCount + 1);
        Advance(state, "signin", 1, now);
        return ActivityResult.Applied;
    });

    public ActivityResult ClaimCommission(string id, int expectedPeriod) => Run((data, state, now) =>
    {
        var rule = Rules.Commissions.SingleOrDefault(row => row.Id == id)
            ?? throw new InvalidOperationException("Unknown commission.");
        if (expectedPeriod != Period(state, rule)) throw new InvalidOperationException("Commission period has changed; refresh status.");
        var key = Key("commission", id, expectedPeriod);
        if (state.Receipts.ContainsKey(key)) return ActivityResult.AlreadyApplied;
        if (Progress(state, rule).GetValueOrDefault(id) < rule.Target) throw new InvalidOperationException("Commission is incomplete.");
        Grant(data, state, key, "", rule.Rewards, now);
        return ActivityResult.Applied;
    });

    public ActivityResult ClaimActivity(string id, string milestoneId) => Run((data, state, now) =>
    {
        var rule = Rules.Activities.SingleOrDefault(row => row.Id == id)
            ?? throw new InvalidOperationException("Unknown activity.");
        var milestone = rule.Milestones.SingleOrDefault(row => row.Id == milestoneId)
            ?? throw new InvalidOperationException("Unknown milestone.");
        var key = Key("activity", id, milestoneId);
        if (state.Receipts.ContainsKey(key)) return ActivityResult.AlreadyApplied;
        if (!Active(rule, now)) throw new InvalidOperationException("Activity is not active.");
        if (state.ActivityProgress.GetValueOrDefault(id) < milestone.Target) throw new InvalidOperationException("Milestone is incomplete.");
        Grant(data, state, key, "", milestone.Rewards, now);
        return ActivityResult.Applied;
    });

    /// <summary>Only trusted server outcomes may call this; event IDs must survive retries and reconnects.</summary>
    public ActivityResult RecordEvent(string eventId, string eventType, long count) => Run((_, state, now) =>
    {
        ActivityCatalog.ValidateId(eventId);
        ActivityCatalog.ValidateId(eventType);
        if (count <= 0) throw new InvalidDataException("Event count must be positive.");
        var request = Key(eventType, count);
        if (state.Events.TryGetValue(eventId, out var previous))
        {
            if (previous != request) throw new InvalidOperationException("Event ID was already used for a different outcome.");
            return ActivityResult.AlreadyApplied;
        }
        if (state.Events.Count >= MaximumRecords) throw new InvalidOperationException("Activity event journal is full.");
        state.Events.Add(eventId, request);
        Advance(state, eventType, count, now);
        return ActivityResult.Applied;
    });

    /// <summary>A configured settlement binds its stamina debit, items and progress to one durable operation ID.</summary>
    public ActivityResult CompleteStaminaAction(string actionId, string operationId) => Run((data, state, now) =>
    {
        ActivityCatalog.ValidateId(operationId);
        var rule = Rules.StaminaActions.SingleOrDefault(row => row.Id == actionId)
            ?? throw new InvalidOperationException("Unknown stamina action.");
        var key = Key("stamina", operationId);
        if (state.Receipts.TryGetValue(key, out var previous))
        {
            if (previous.Request != actionId) throw new InvalidOperationException("Operation ID was already used for a different action.");
            return ActivityResult.AlreadyApplied;
        }
        if (state.Stamina < rule.Cost) throw new InvalidOperationException("Insufficient stamina.");
        // Time spent at the cap must never be banked for an immediate refill after spending.
        if (state.Stamina == Rules.StaminaCapacity) state.RecoveryAtUtc = now;
        state.Stamina -= rule.Cost;
        Grant(data, state, key, actionId, rule.Rewards, now);
        Advance(state, "stamina.spend", rule.Cost, now);
        Advance(state, "action." + actionId, 1, now);
        return ActivityResult.Applied;
    });

    public ActivityResult DeliverMail(string templateId, string deliveryId) => Run((_, state, now) =>
    {
        ActivityCatalog.ValidateId(deliveryId);
        if (state.Mail.TryGetValue(deliveryId, out var previous))
        {
            if (previous.TemplateId != templateId) throw new InvalidOperationException("Delivery ID was already used for a different template.");
            return ActivityResult.AlreadyApplied;
        }
        var template = Rules.MailTemplates.SingleOrDefault(row => row.Id == templateId)
            ?? throw new InvalidOperationException("Unknown mail template.");
        if (state.Mail.Count >= MaximumRecords) throw new InvalidOperationException("Mail journal is full.");
        if (state.Mail.Count(row => Live(row.Value, now)) >= 100)
            throw new InvalidOperationException("Mailbox is full.");
        var visibleBytes = state.Mail.Values.Where(mail => Live(mail, now)).Sum(MailBytes);
        if (visibleBytes + 1024 + 2 * (template.Title.Length + template.Body.Length + template.Subtitle.Length
            + template.Sender.Length + ActivityCatalog.MailAttachments(template.Rewards).Length) > 700000)
            throw new InvalidOperationException("Mailbox exceeds its native archive budget.");
        state.Mail.Add(deliveryId, new()
        {
            TemplateId = templateId, Title = template.Title, Body = template.Body, Sender = template.Sender, Subtitle = template.Subtitle,
            SentUtc = now, ExpiresUtc = checked(now + template.LifetimeSeconds), LifetimeSeconds = template.LifetimeSeconds,
            Rewards = template.Rewards.ToArray()
        });
        return ActivityResult.Applied;
    });

    public ActivityResult ReadMail(string id) => Run((_, state, now) =>
    {
        var mail = FindMail(state, id, now);
        if (mail.Read) return ActivityResult.AlreadyApplied;
        mail.Read = true;
        return ActivityResult.Applied;
    });

    public ActivityResult ClaimMail(string id) => Run((data, state, now) => ClaimMail(data, state, id, now));

    public ActivityResult ClaimAllMail() => Run((data, state, now) =>
    {
        var ids = state.Mail.Where(row => Live(row.Value, now) && !row.Value.Claimed && row.Value.Rewards.Length != 0)
            .Select(row => row.Key).Order(StringComparer.Ordinal).ToArray();
        foreach (var id in ids)
        {
            ClaimMail(data, state, id, now);
        }
        return ids.Length == 0 ? ActivityResult.NothingToClaim : ActivityResult.Applied;
    });

    public ActivityResult DeleteMail(string id) => Run((_, state, now) =>
    {
        if (!state.Mail.TryGetValue(id, out var mail)) throw new InvalidOperationException("Unknown mail.");
        if (mail.Deleted) return ActivityResult.AlreadyApplied;
        if (mail.Starred) throw new InvalidOperationException("Unstar this mail before deleting it.");
        if (!mail.Claimed && mail.Rewards.Length > 0 && Live(mail, now))
            throw new InvalidOperationException("Claim attachments before deleting this mail.");
        // Keep the delivery tombstone so deleting mail cannot make a delivery replay grantable again.
        mail.Deleted = true;
        return ActivityResult.Applied;
    });

    public ActivityResult StarMail(string id, bool starred) => Run((_, state, now) =>
    {
        var mail = FindMail(state, id, now);
        if (mail.Starred == starred) return ActivityResult.AlreadyApplied;
        if (mail.LifetimeSeconds == 0) mail.LifetimeSeconds = checked((int)(mail.ExpiresUtc - mail.SentUtc));
        if (!starred) mail.ExpiresUtc = checked(now + mail.LifetimeSeconds);
        mail.Starred = starred;
        return ActivityResult.Applied;
    });

    public ActivityResult DeleteReadMail() => Run((_, state, now) =>
    {
        var mail = state.Mail.Values.Where(mail => !mail.Deleted && !mail.Starred
            && (mail.Expired || now >= mail.ExpiresUtc || mail.Read && (mail.Claimed || mail.Rewards.Length == 0))).ToArray();
        foreach (var row in mail) row.Deleted = true;
        return mail.Length == 0 ? ActivityResult.NothingToClaim : ActivityResult.Applied;
    });

    public IReadOnlyList<GameMailRecord> MailSnapshot()
    {
        var state = Read(persistence.Current);
        return Array.AsReadOnly(state.Mail.Where(row => !row.Value.Deleted && !row.Value.Expired)
            .OrderByDescending(row => row.Value.SentUtc).ThenBy(row => row.Key, StringComparer.Ordinal)
            .Select(row => new GameMailRecord(row.Key, row.Value.Title, row.Value.Subtitle, row.Value.Body, row.Value.Sender,
                ActivityCatalog.MailAttachments(Attachments(row.Value)),
                row.Value.SentUtc, row.Value.ExpiresUtc, row.Value.Starred, row.Value.Read, row.Value.Claimed)).ToArray());
    }

    private int MailBytes(ActivityMail mail) => 1024 + 2 * (mail.Title.Length + mail.Body.Length
        + mail.Subtitle.Length + mail.Sender.Length + ActivityCatalog.MailAttachments(Attachments(mail)).Length);

    private RewardItem[] Attachments(ActivityMail mail)
    {
        // Pending deliveries of the original built-in sample use the current sample material.
        if (!mail.Claimed && mail.TemplateId == "local-welcome"
            && mail.Rewards is [{ TemplateId: "local-activity-token", Container: "backpack" } reward]
            && catalog.Inventory.IsOrdinaryStack(WelcomeMaterial))
            return [reward with { TemplateId = WelcomeMaterial }];
        return mail.Rewards;
    }

    private ActivityResult ClaimMail(PlayerData data, ActivityState state, string id, long now)
    {
        if (!state.Mail.TryGetValue(id, out var mail)) throw new InvalidOperationException("Unknown mail.");
        if (mail.Claimed) return ActivityResult.AlreadyApplied;
        mail = FindMail(state, id, now);
        if (mail.Rewards.Length == 0) return ReadWithoutAttachments(mail);
        var rewards = Attachments(mail);
        Grant(data, state, Key("mail", id), "", rewards, now);
        mail.Rewards = rewards;
        mail.Read = true;
        mail.Claimed = true;
        return ActivityResult.Applied;
    }

    private static ActivityResult ReadWithoutAttachments(ActivityMail mail)
    {
        mail.Read = true;
        return ActivityResult.NothingToClaim;
    }

    private static ActivityMail FindMail(ActivityState state, string id, long now)
    {
        if (!state.Mail.TryGetValue(id, out var mail) || mail.Deleted) throw new InvalidOperationException("Unknown or deleted mail.");
        if (mail.Expired || (!mail.Starred && now >= mail.ExpiresUtc)) throw new InvalidOperationException("Mail has expired.");
        return mail;
    }

    private static bool Live(ActivityMail mail, long now) => !mail.Deleted && !mail.Expired && (mail.Starred || now < mail.ExpiresUtc);

    private T Run<T>(Func<PlayerData, ActivityState, long, T> operation)
    {
        if (!catalog.Enabled) throw new InvalidOperationException("Activity rules are disabled.");
        var data = persistence.Snapshot;
        var state = Read(data);
        var before = JsonSerializer.Serialize(state);
        var now = Math.Max(_clock.GetUtcNow().ToUnixTimeSeconds(), state.LastObservedUtc);
        Refresh(state, now);
        var result = operation(data, state, now);
        var changed = before != JsonSerializer.Serialize(state) || !data.Features.ContainsKey(FeatureKey);
        if (changed)
        {
            state.LastObservedUtc = now;
            Validate(state);
            var saved = JsonSerializer.SerializeToElement(state);
            persistence.Update(candidate =>
            {
                candidate.Inventory = data.Inventory;
                candidate.NextItemId = data.NextItemId;
                candidate.Features[FeatureKey] = saved;
            });
        }
        var nextDay = new DateTimeOffset(DateOnly.FromDayNumber(state.DailyPeriod + 1)
            .ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds()
            + Rules.ResetHour * 3600L - Rules.UtcOffsetMinutes * 60L;
        _nextTick = state.Stamina < Rules.StaminaCapacity
            ? Math.Min(nextDay, state.RecoveryAtUtc + Rules.StaminaRecoverySeconds) : nextDay;
        foreach (var mail in state.Mail.Values.Where(mail => !mail.Deleted && !mail.Expired && !mail.Starred))
            _nextTick = Math.Min(_nextTick, mail.ExpiresUtc);
        return result;
    }

    private ActivityState Read(PlayerData data)
    {
        ActivityState state;
        try
        {
            state = data.Features.TryGetValue(FeatureKey, out var element)
                ? element.Deserialize<ActivityState>() ?? throw new InvalidDataException("Empty saved activity state.")
                : new() { Calendar = Calendar, Stamina = Rules.StaminaCapacity, RecoveryAtUtc = _clock.GetUtcNow().ToUnixTimeSeconds() };
        }
        catch (JsonException exception) { throw new InvalidDataException("Invalid saved activity state.", exception); }
        Validate(state);
        return state;
    }

    private void Refresh(ActivityState state, long now)
    {
        foreach (var mail in state.Mail.Values.Where(mail => !mail.Deleted && !mail.Expired && !mail.Starred && now >= mail.ExpiresUtc))
            mail.Expired = true;
        var local = DateTimeOffset.FromUnixTimeSeconds(now).AddMinutes(Rules.UtcOffsetMinutes).AddHours(-Rules.ResetHour);
        var day = DateOnly.FromDateTime(local.DateTime).DayNumber;
        var week = day - ((int)local.DayOfWeek + 6) % 7;
        if (state.WeeklyPeriod < week)
        {
            state.WeeklyPeriod = week;
            state.WeeklyProgress.Clear();
        }
        if (state.DailyPeriod < day)
        {
            state.DailyPeriod = day;
            state.DailyProgress.Clear();
            Advance(state, "login", 1, now);
        }
        if (state.Stamina >= Rules.StaminaCapacity) return;
        var recovered = Math.Max(0, now - state.RecoveryAtUtc) / Rules.StaminaRecoverySeconds;
        var added = (int)Math.Min(Rules.StaminaCapacity - state.Stamina, recovered);
        state.Stamina += added;
        state.RecoveryAtUtc = state.Stamina == Rules.StaminaCapacity ? now
            : checked(state.RecoveryAtUtc + (long)added * Rules.StaminaRecoverySeconds);
    }

    private void Advance(ActivityState state, string eventType, long count, long now)
    {
        foreach (var rule in Rules.Commissions.Where(row => row.Event == eventType))
        {
            Increment(Progress(state, rule), rule.Id, count, rule.Target);
        }
        foreach (var rule in Rules.Activities.Where(row => row.Event == eventType && Active(row, now)))
        {
            Increment(state.ActivityProgress, rule.Id, count, rule.Milestones.Max(row => row.Target));
        }
    }

    private static void Increment(Dictionary<string, long> progress, string id, long count, long target)
    {
        var previous = Math.Min(progress.GetValueOrDefault(id), target);
        progress[id] = previous + Math.Min(count, target - previous);
    }

    private void Grant(PlayerData data, ActivityState state, string key, string request, RewardItem[] items, long now)
    {
        if (state.Receipts.Count >= MaximumRecords) throw new InvalidOperationException("Reward journal is full.");
        foreach (var reward in items)
        {
            BackpackStacks.Add(data, catalog.Inventory, reward.TemplateId, reward.Container, reward.Quantity);
        }
        state.Receipts.Add(key, new(now, request, items.ToArray()));
    }

    private void Validate(ActivityState state)
    {
        if (state.Version != 1 || state.Calendar != Calendar || state.LastObservedUtc < 0 || state.RecoveryAtUtc < 0
            || state.DailyPeriod < 0 || state.DailyPeriod >= DateOnly.MaxValue.DayNumber
            || state.WeeklyPeriod < 0 || state.WeeklyPeriod > state.DailyPeriod || state.SignInCount < 0
            || state.Stamina < 0 || state.Stamina > Rules.StaminaCapacity
            || state.DailyProgress == null || state.WeeklyProgress == null || state.ActivityProgress == null
            || state.Receipts == null || state.Events == null || state.Mail == null
            || state.Receipts.Count > MaximumRecords || state.Events.Count > MaximumRecords || state.Mail.Count > MaximumRecords)
            throw new InvalidDataException("Invalid saved activities or incompatible calendar/stamina rules; explicit migration is required.");
        foreach (var progress in new[] { state.DailyProgress, state.WeeklyProgress, state.ActivityProgress })
        {
            if (progress.Count > MaximumRecords) throw new InvalidDataException("Too many saved objectives.");
            foreach (var (key, value) in progress)
            {
                ActivityCatalog.ValidateId(key);
                if (value < 0) throw new InvalidDataException("Negative saved progress.");
            }
        }
        foreach (var (key, receipt) in state.Receipts)
        {
            if (key.Length > 512 || receipt == null || receipt.GrantedUtc < 0 || receipt.Request == null || receipt.Request.Length > 128)
                throw new InvalidDataException("Invalid saved reward receipt.");
            ActivityCatalog.ValidateRewards(receipt.Items);
        }
        foreach (var (key, value) in state.Events)
        {
            ActivityCatalog.ValidateId(key);
            if (value == null || value.Length > 256) throw new InvalidDataException("Invalid saved event.");
        }
        foreach (var (key, mail) in state.Mail)
        {
            ActivityCatalog.ValidateId(key);
            if (mail == null || string.IsNullOrWhiteSpace(mail.Title) || mail.Title.Length > 256 || mail.Body == null
                || mail.Body.Length > 8192 || mail.SentUtc < 0 || mail.ExpiresUtc <= mail.SentUtc
                || mail.LifetimeSeconds is < 0 or > 31536000
                || mail.Subtitle == null || mail.Subtitle.Length > 256 || mail.Sender == null || mail.Sender.Length > 128
                || mail.Title.Contains('\0') || mail.Body.Contains('\0') || mail.Sender.Contains('\0') || mail.Subtitle.Contains('\0')
                || mail.Claimed != state.Receipts.ContainsKey(Key("mail", key))) throw new InvalidDataException("Invalid saved mail.");
            ActivityCatalog.ValidateId(mail.TemplateId);
            ActivityCatalog.ValidateMailRewards(mail.Rewards);
        }
    }

    private static string Key(params object[] parts) => JsonSerializer.Serialize(parts);
    private static int Period(ActivityState state, CommissionDefinition rule) => rule.Period == "daily" ? state.DailyPeriod : state.WeeklyPeriod;
    private static Dictionary<string, long> Progress(ActivityState state, CommissionDefinition rule) => rule.Period == "daily" ? state.DailyProgress : state.WeeklyProgress;
    private static bool Active(ActivityDefinition rule, long now) => rule.StartsUtc.ToUnixTimeSeconds() <= now && now < rule.EndsUtc.ToUnixTimeSeconds();
}
