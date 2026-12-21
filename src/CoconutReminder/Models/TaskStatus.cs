using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoconutReminder.Models;

[JsonConverter(typeof(BubbleTaskStatusJsonConverter))]
public enum BubbleTaskStatus
{
    Running,
    Blocked,
    Queued,
    Done,
    Failed,
    Cancelled
}

public static class BubbleTaskStatusExtensions
{
    public static bool IsActive(this BubbleTaskStatus status) =>
        status is BubbleTaskStatus.Running or BubbleTaskStatus.Blocked or BubbleTaskStatus.Queued;

    public static bool IsTerminal(this BubbleTaskStatus status) =>
        status is BubbleTaskStatus.Done or BubbleTaskStatus.Failed or BubbleTaskStatus.Cancelled;

    public static string ToApiString(this BubbleTaskStatus status) => status switch
    {
        BubbleTaskStatus.Running => "running",
        BubbleTaskStatus.Blocked => "blocked",
        BubbleTaskStatus.Queued => "queued",
        BubbleTaskStatus.Done => "done",
        BubbleTaskStatus.Failed => "failed",
        BubbleTaskStatus.Cancelled => "cancelled",
        _ => "running"
    };

    public static string ToDisplayLabel(this BubbleTaskStatus status) => status switch
    {
        BubbleTaskStatus.Running => "进行中",
        BubbleTaskStatus.Blocked => "等待/阻塞",
        BubbleTaskStatus.Queued => "排队中",
        BubbleTaskStatus.Done => "完成",
        BubbleTaskStatus.Failed => "失败",
        BubbleTaskStatus.Cancelled => "已取消",
        _ => "进行中"
    };

    public static bool TryParseApiString(string? raw, out BubbleTaskStatus status)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            status = BubbleTaskStatus.Running;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "running":
            case "active":
            case "in_progress":
            case "in-progress":
                status = BubbleTaskStatus.Running;
                return true;
            case "blocked":
            case "waiting":
            case "paused":
                status = BubbleTaskStatus.Blocked;
                return true;
            case "queued":
            case "pending":
                status = BubbleTaskStatus.Queued;
                return true;
            case "done":
            case "completed":
            case "success":
            case "succeeded":
                status = BubbleTaskStatus.Done;
                return true;
            case "failed":
            case "fail":
            case "error":
                status = BubbleTaskStatus.Failed;
                return true;
            case "cancelled":
            case "canceled":
            case "aborted":
                status = BubbleTaskStatus.Cancelled;
                return true;
            default:
                status = BubbleTaskStatus.Running;
                return false;
        }
    }
}

public sealed class BubbleTaskStatusJsonConverter : JsonConverter<BubbleTaskStatus>
{
    public override BubbleTaskStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var str = reader.GetString();
            if (BubbleTaskStatusExtensions.TryParseApiString(str, out var parsed))
            {
                return parsed;
            }
        }
        else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            if (Enum.IsDefined(typeof(BubbleTaskStatus), intVal))
            {
                return (BubbleTaskStatus)intVal;
            }
        }

        return BubbleTaskStatus.Running;
    }

    public override void Write(Utf8JsonWriter writer, BubbleTaskStatus value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToApiString());
    }
}
