using System.Text.Json.Serialization;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;

namespace CoconutReminder.Models;

public sealed class TagDefinition
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("color")]
    public string Color { get; set; } = "#A39586";

    [JsonPropertyName("highlightRing")]
    public bool HighlightRing { get; set; }

    public TagDefinition Clone() => new()
    {
        Key = Key,
        Label = Label,
        Color = Color,
        HighlightRing = HighlightRing
    };
}

public sealed class TagStorageDocument
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("tags")]
    public List<TagDefinition> Tags { get; set; } = new();
}

public sealed record TagVisualStyle(
    string Key,
    string Label,
    string AccentHex,
    bool HighlightRing,
    bool IsFallback,
    WpfColor AccentColor,
    WpfColor BadgeBackgroundColor,
    WpfColor BadgeBorderColor,
    WpfColor BadgeForegroundColor)
{
    public SolidColorBrush CreateAccentBrush() => Freeze(new SolidColorBrush(AccentColor));
    public SolidColorBrush CreateBadgeBackgroundBrush() => Freeze(new SolidColorBrush(BadgeBackgroundColor));
    public SolidColorBrush CreateBadgeBorderBrush() => Freeze(new SolidColorBrush(BadgeBorderColor));
    public SolidColorBrush CreateBadgeForegroundBrush() => Freeze(new SolidColorBrush(BadgeForegroundColor));

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }
}
