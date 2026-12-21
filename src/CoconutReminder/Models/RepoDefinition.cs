using System.Text.Json.Serialization;

namespace CoconutReminder.Models;

public sealed class RepoDefinition
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("color")]
    public string Color { get; set; } = "#7E93A6";

    [JsonPropertyName("aliases")]
    public List<string> Aliases { get; set; } = new();

    [JsonPropertyName("pinned")]
    public bool Pinned { get; set; }

    public RepoDefinition Clone() => new()
    {
        Key = Key,
        DisplayName = DisplayName,
        Color = Color,
        Aliases = new List<string>(Aliases),
        Pinned = Pinned
    };
}

public sealed class RepoStorageDocument
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("repos")]
    public List<RepoDefinition> Repos { get; set; } = new();
}
