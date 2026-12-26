using System;
using System.Collections.Generic;
using System.Linq;
using TaskbarQuota.Localization;
using TaskbarQuota.Usage;

namespace TaskbarQuota.AgentActivity;

public enum AgentActivityStatus
{
    Working,
    Waiting,
    Idle,
    Completed,
    Failed,
}

public sealed record AgentActivityItem(
    string Id,
    ProviderId Provider,
    string Title,
    string Step,
    AgentActivityStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    int SubagentCount = 0,
    string? Detail = null,
    string? Model = null,
    string? ThreadId = null,
    string? ParentThreadId = null,
    string? Host = null,
    // Idle with a tool call still in flight: the process is quiet only because the tool is running.
    bool ActionPending = false)
{
    /// <summary>When the item entered its current status; set by <see cref="AgentActivityService"/>.</summary>
    public DateTimeOffset? StatusSince { get; init; }

    public string? RemoteProject { get; init; }
    public bool IsClaudeRemote => Provider == ProviderId.Claude && RemoteProject != null;

    public bool IsLive => Status is AgentActivityStatus.Working or AgentActivityStatus.Waiting or AgentActivityStatus.Idle;
    internal int DisplayPriority => Status switch
    {
        AgentActivityStatus.Waiting => 5,
        AgentActivityStatus.Working => 4,
        AgentActivityStatus.Failed => 3,
        AgentActivityStatus.Completed => 2,
        AgentActivityStatus.Idle => 1,
        _ => 0,
    };
    public string StatusText => StatusLabel(Status);
    internal static string StatusLabel(AgentActivityStatus status) => status switch
    {
        AgentActivityStatus.Working => Loc.Get("Activity_Working"),
        AgentActivityStatus.Waiting => Loc.Get("Activity_Waiting"),
        AgentActivityStatus.Idle => Loc.Get("Activity_Idle"),
        AgentActivityStatus.Completed => Loc.Get("Activity_Completed"),
        AgentActivityStatus.Failed => Loc.Get("Activity_Failed"),
        _ => Loc.Get("Common_Unknown"),
    };

    /// <summary>Time spent in the current status, e.g. "12m" or "1h 5m"; null when unknown.</summary>
    public string? StatusDurationText(DateTimeOffset now)
        => StatusSince is { } since ? FormatElapsed(now - since) : null;

    internal string StatusWithDuration(DateTimeOffset now)
        => StatusDurationText(now) is { } duration ? $"{StatusText} · {duration}" : StatusText;

    // Schedule changes on the same minute boundary in the widget and the open flyout.
    internal TimeSpan? DurationRefreshDelay(DateTimeOffset now)
    {
        if (StatusSince is not { } since)
            return null;
        var elapsed = now - since;
        var unit = elapsed.TotalDays < 1 ? TimeSpan.TicksPerMinute : TimeSpan.TicksPerDay;
        return TimeSpan.FromTicks(Math.Max(unit - elapsed.Ticks % unit, 20 * TimeSpan.TicksPerMillisecond));
    }

    public static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromMinutes(1))
            return Loc.Get("Common_JustNow");
        if (elapsed < TimeSpan.FromHours(1))
            return Loc.Format("Custom_Minutes", (int)elapsed.TotalMinutes);
        if (elapsed < TimeSpan.FromDays(1))
            return elapsed.Minutes == 0 ? Loc.Format("Custom_Hours", (int)elapsed.TotalHours)
                : Loc.Format("Custom_HoursMinutes", (int)elapsed.TotalHours, elapsed.Minutes);
        return Loc.Format("Custom_Days", (int)elapsed.TotalDays);
    }
}

public sealed record AgentActivitySnapshot(IReadOnlyList<AgentActivityItem> Items, IReadOnlyList<AgentActivityItem>? RunItems = null)
{
    public static readonly TimeSpan CompletedRetention = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FailedRetention = TimeSpan.FromMinutes(5);

    private IReadOnlyList<AgentActivityItem> SourceItems => RunItems is { Count: > 0 } ? RunItems : Items;

    /// <summary>Items appropriate for the compact taskbar surface; full history remains in <see cref="Items"/>.</summary>
    public IReadOnlyList<AgentActivityItem> CompactItems => SourceItems
        .Select(ToCompactItem)
        .Where(item => item is not null)
        .Select(item => item!)
        .OrderByDescending(item => item.DisplayPriority)
        .ThenByDescending(item => item.StartedAt)
        .ThenBy(item => item.Id, StringComparer.Ordinal)
        .ToArray();

    public IReadOnlyList<AgentActivityItem> TrackedItems => CompactItems;
    public AgentActivityItem? Primary => CompactItems.FirstOrDefault();

    public bool HasLiveItems => Items.Any(item => item.IsLive);
    public bool HasUnreadCompletions => Items.Any(item => item.Status is AgentActivityStatus.Completed or AgentActivityStatus.Failed);

    public IReadOnlyList<AgentActivityItem> ItemsForDisplay(string? selectedId)
    {
        if (string.IsNullOrWhiteSpace(selectedId))
            return Items;

        var selected = Items.FirstOrDefault(item => item.Id == selectedId);
        return selected is null
            ? Items
            : new[] { selected }.Concat(Items.Where(item => item.Id != selectedId)).ToArray();
    }

    private static AgentActivityItem? ToCompactItem(AgentActivityItem item)
    {
        // Every live state is process-backed. The scanner changes an item to Completed when its process
        // disappears, so expiring Idle by transcript age hid a still-running agent until it happened to
        // emit another recognized event.
        if (item.IsLive)
            return item;

        var age = DateTimeOffset.UtcNow - item.UpdatedAt.ToUniversalTime();
        var retention = item.Status switch
        {
            AgentActivityStatus.Failed => FailedRetention,
            _ => CompletedRetention,
        };
        return age <= retention ? item : null;
    }
}
