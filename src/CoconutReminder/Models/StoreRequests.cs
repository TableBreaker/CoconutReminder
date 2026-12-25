namespace CoconutReminder.Models;

public sealed class CreateOrUpsertTaskRequest
{
    public string? Id { get; set; }
    public string? Repo { get; set; }
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? Url { get; set; }
    public string? Status { get; set; }
    public bool? IsSuspended { get; set; }
    public int? Progress { get; set; }
    public string? Detail { get; set; }
    public string? Source { get; set; }
    public int? Pid { get; set; }
    public int? TtlSeconds { get; set; }
}

public sealed class PatchTaskRequest
{
    public string? Repo { get; set; }
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? Url { get; set; }
    public string? Status { get; set; }
    public bool? IsSuspended { get; set; }
    public int? Progress { get; set; }
    public bool? ClearProgress { get; set; }
    public string? Detail { get; set; }
    public string? Source { get; set; }
    public int? Pid { get; set; }
    public int? TtlSeconds { get; set; }
}

public sealed class UpsertTagRequest
{
    public string? Key { get; set; }
    public string? Label { get; set; }
    public string? Color { get; set; }
    public bool HighlightRing { get; set; }
}

public sealed class UpsertRepoRequest
{
    public string? Key { get; set; }
    public string? DisplayName { get; set; }
    public string? Color { get; set; }
    public List<string>? Aliases { get; set; }
    public bool Pinned { get; set; }
}
