using System.Text.Json.Serialization;
using CoconutReminder.Services;

namespace CoconutReminder.Models;

internal sealed record AgentInfo(string Harness, string? Model = null, string? Effort = null);

public sealed class TaskItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("repo")]
    public string Repo { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = TaskKindNormalizer.General;

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("status")]
    public BubbleTaskStatus Status { get; set; } = BubbleTaskStatus.Running;

    [JsonPropertyName("isSuspended")]
    public bool IsSuspended { get; set; }

    [JsonPropertyName("suspendedAt")]
    public DateTimeOffset? SuspendedAt { get; set; }

    [JsonPropertyName("progress")]
    public int? Progress { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    // Only live session bubbles have a harness. A manual task's source is just a label.
    [JsonIgnore]
    internal AgentInfo? Agent { get; set; }

    [JsonPropertyName("pid")]
    public int? Pid { get; set; }

    [JsonPropertyName("ttlSeconds")]
    public int? TtlSeconds { get; set; }

    [JsonPropertyName("normX")]
    public double? NormX { get; set; }

    [JsonPropertyName("normY")]
    public double? NormY { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("updatedAt")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("lastHeartbeatAt")]
    public DateTimeOffset LastHeartbeatAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("completedAt")]
    public DateTimeOffset? CompletedAt { get; set; }

    [JsonIgnore]
    public bool IsActive => Status.IsActive();

    [JsonIgnore]
    public bool IsTerminal => Status.IsTerminal();

    [JsonIgnore]
    public bool IsMrMerge => TaskKindNormalizer.IsMrMerge(Kind);

    public TaskItem Clone() => new()
    {
        Id = Id,
        Repo = Repo,
        Name = Name,
        Kind = Kind,
        Url = Url,
        Status = Status,
        IsSuspended = IsSuspended,
        SuspendedAt = SuspendedAt,
        Progress = Progress,
        Detail = Detail,
        Source = Source,
        Agent = Agent,
        Pid = Pid,
        TtlSeconds = TtlSeconds,
        NormX = NormX,
        NormY = NormY,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        LastHeartbeatAt = LastHeartbeatAt,
        CompletedAt = CompletedAt
    };

    public TimeSpan GetDuration(DateTimeOffset? nowUtc = null)
    {
        var end = CompletedAt ?? nowUtc ?? DateTimeOffset.UtcNow;
        var span = end - CreatedAt;
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    public static string FormatDuration(TimeSpan span)
    {
        if (span.TotalSeconds < 60)
        {
            return $"{Math.Max(0, (int)span.TotalSeconds)}s";
        }

        if (span.TotalMinutes < 60)
        {
            return $"{(int)span.TotalMinutes}m {span.Seconds:D2}s";
        }

        if (span.TotalHours < 24)
        {
            return $"{(int)span.TotalHours}h {span.Minutes:D2}m";
        }

        return $"{(int)span.TotalDays}d {span.Hours}h";
    }
}

public sealed class TaskStorageDocument
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("active")]
    public List<TaskItem> Active { get; set; } = new();

    [JsonPropertyName("archived")]
    public List<TaskItem> Archived { get; set; } = new();
}
