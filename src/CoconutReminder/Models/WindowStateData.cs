using System.Text.Json.Serialization;

namespace CoconutReminder.Models;

public sealed class WindowStateData
{
    public const double DefaultWidth = 400;
    public const double DefaultHeight = 660;

    [JsonPropertyName("left")]
    public double? Left { get; set; }

    [JsonPropertyName("top")]
    public double? Top { get; set; }

    [JsonPropertyName("width")]
    public double Width { get; set; } = DefaultWidth;

    [JsonPropertyName("height")]
    public double Height { get; set; } = DefaultHeight;

    [JsonPropertyName("physicalLeft")]
    public double? PhysicalLeft { get; set; }

    [JsonPropertyName("physicalTop")]
    public double? PhysicalTop { get; set; }

    [JsonPropertyName("savedDpiScaleX")]
    public double? SavedDpiScaleX { get; set; }

    [JsonPropertyName("savedDpiScaleY")]
    public double? SavedDpiScaleY { get; set; }

    [JsonPropertyName("topmost")]
    public bool Topmost { get; set; } = true;

    [JsonPropertyName("edgeAutoHide")]
    public bool EdgeAutoHide { get; set; } = true;

    [JsonPropertyName("edgeDocked")]
    public bool EdgeDocked { get; set; }

    [JsonPropertyName("selectedRepo")]
    public string SelectedRepo { get; set; } = "all";

    [JsonPropertyName("autoStartInitialized")]
    public bool AutoStartInitialized { get; set; }

    [JsonPropertyName("autoStartUserDisabled")]
    public bool AutoStartUserDisabled { get; set; }

    [JsonPropertyName("language")]
    public string Language { get; set; } = "auto";
}
