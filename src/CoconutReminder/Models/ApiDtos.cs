using System.Text.Json.Serialization;

namespace CoconutReminder.Models;

public sealed class CreateOrUpsertTaskRequest
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("repo")]
    public string? Repo { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("isSuspended")]
    public bool? IsSuspended { get; set; }

    [JsonPropertyName("progress")]
    public int? Progress { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("pid")]
    public int? Pid { get; set; }

    [JsonPropertyName("ttlSeconds")]
    public int? TtlSeconds { get; set; }
}

public sealed class PatchTaskRequest
{
    [JsonPropertyName("repo")]
    public string? Repo { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("isSuspended")]
    public bool? IsSuspended { get; set; }

    [JsonPropertyName("progress")]
    public int? Progress { get; set; }

    [JsonPropertyName("clearProgress")]
    public bool? ClearProgress { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("pid")]
    public int? Pid { get; set; }

    [JsonPropertyName("ttlSeconds")]
    public int? TtlSeconds { get; set; }
}

public sealed class CompleteTaskRequest
{
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }
}

public sealed class HealthResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("activeCount")]
    public int ActiveCount { get; set; }

    [JsonPropertyName("archivedCount")]
    public int ArchivedCount { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}

public sealed class TaskListResponse
{
    [JsonPropertyName("tasks")]
    public List<TaskItem> Tasks { get; set; } = new();

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("activeCount")]
    public int ActiveCount { get; set; }

    [JsonPropertyName("archivedCount")]
    public int ArchivedCount { get; set; }
}

public sealed class TagListResponse
{
    [JsonPropertyName("tags")]
    public List<TagDefinition> Tags { get; set; } = new();
}

public sealed class UpsertTagRequest
{
    [JsonPropertyName("key")]
    public string? Key { get; set; }

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("color")]
    public string? Color { get; set; }

    [JsonPropertyName("highlightRing")]
    public bool HighlightRing { get; set; }
}

public sealed class ReplaceTagsRequest
{
    [JsonPropertyName("tags")]
    public List<UpsertTagRequest>? Tags { get; set; }
}

public sealed class RepoListResponse
{
    [JsonPropertyName("repos")]
    public List<RepoDefinition> Repos { get; set; } = new();
}

public sealed class UpsertRepoRequest
{
    [JsonPropertyName("key")]
    public string? Key { get; set; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("color")]
    public string? Color { get; set; }

    [JsonPropertyName("aliases")]
    public List<string>? Aliases { get; set; }

    [JsonPropertyName("pinned")]
    public bool Pinned { get; set; }
}

public sealed class ReplaceReposRequest
{
    [JsonPropertyName("repos")]
    public List<UpsertRepoRequest>? Repos { get; set; }
}
