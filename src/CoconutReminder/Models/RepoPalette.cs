using System.Text;
using CoconutReminder.Services;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace CoconutReminder.Models;

public sealed record RepoTheme(
    string RepoKey,
    string DisplayName,
    string GradientTopHex,
    string GradientMidHex,
    string GradientEdgeHex,
    string TrackHex,
    string AccentHex,
    string TextHex,
    string BadgeBgHex,
    string SoftBorderHex,
    double GlowBaseOpacity = 0.18,
    double GlowAmpOpacity = 0.02)
{
    public string FillHex => GradientMidHex;

    public WpfColor GradientTopColor => (WpfColor)WpfColorConverter.ConvertFromString(GradientTopHex);
    public WpfColor GradientMidColor => (WpfColor)WpfColorConverter.ConvertFromString(GradientMidHex);
    public WpfColor GradientEdgeColor => (WpfColor)WpfColorConverter.ConvertFromString(GradientEdgeHex);
    public WpfColor FillColor => GradientMidColor;
    public WpfColor TrackColor => (WpfColor)WpfColorConverter.ConvertFromString(TrackHex);
    public WpfColor AccentColor => (WpfColor)WpfColorConverter.ConvertFromString(AccentHex);
    public WpfColor TextColor => (WpfColor)WpfColorConverter.ConvertFromString(TextHex);
    public WpfColor BadgeBgColor => (WpfColor)WpfColorConverter.ConvertFromString(BadgeBgHex);
    public WpfColor SoftBorderColor => (WpfColor)WpfColorConverter.ConvertFromString(SoftBorderHex);

    public SolidColorBrush CreateFillBrush() => Freeze(new SolidColorBrush(FillColor));
    public SolidColorBrush CreateTrackBrush() => Freeze(new SolidColorBrush(TrackColor));
    public SolidColorBrush CreateAccentBrush() => Freeze(new SolidColorBrush(AccentColor));
    public SolidColorBrush CreateTextBrush() => Freeze(new SolidColorBrush(TextColor));
    public SolidColorBrush CreateBadgeBgBrush() => Freeze(new SolidColorBrush(BadgeBgColor));
    public SolidColorBrush CreateSoftBorderBrush() => Freeze(new SolidColorBrush(SoftBorderColor));

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }
}

public static class RepoPalette
{
    public const string DefaultAccentHex = "#A39586";

    private static readonly WpfColor WarmTopBase = WpfColor.FromRgb(0xFC, 0xF9, 0xF3);
    private static readonly WpfColor WarmMidBase = WpfColor.FromRgb(0xF7, 0xF1, 0xE6);
    private static readonly WpfColor WarmEdgeBase = WpfColor.FromRgb(0xF2, 0xE9, 0xDB);
    private static readonly WpfColor WarmTrackBase = WpfColor.FromRgb(0xEE, 0xE5, 0xD6);
    private static readonly WpfColor WarmBorderBase = WpfColor.FromRgb(0xF3, 0xEB, 0xDD);

    public static (string Hex, string Name)[] MorandiPresets =>
    [
        ("#7E93A6", L.Get("Str_Color_SlateMist")),
        ("#849B85", L.Get("Str_Color_SageMatcha")),
        ("#A48996", L.Get("Str_Color_DustyMauve")),
        ("#C2956B", L.Get("Str_Color_CaramelApricot")),
        ("#B87D6D", L.Get("Str_Color_WarmTerracotta")),
        ("#B8985E", L.Get("Str_Color_WarmGinger")),
        ("#6E9494", L.Get("Str_Color_MorandiTeal")),
        ("#A39586", L.Get("Str_Color_OatTaupe"))
    ];

    // Curated classic warm Morandi themes (preserved verbatim when accent matches)
    private static readonly RepoTheme SlateMistTheme = new(
        "slate", "slate",
        GradientTopHex: "#FAF9F4",
        GradientMidHex: "#ECEFEA",
        GradientEdgeHex: "#E3E8EA",
        TrackHex: "#D8E0E4",
        AccentHex: "#7E93A6",
        TextHex: "#4A5F72",
        BadgeBgHex: "#E2E7EA",
        SoftBorderHex: "#CFD8DD",
        GlowBaseOpacity: 0.18,
        GlowAmpOpacity: 0.02);

    private static readonly RepoTheme SageOatTheme = new(
        "sage", "sage",
        GradientTopHex: "#FAF9F3",
        GradientMidHex: "#EEF1E8",
        GradientEdgeHex: "#E5EBE0",
        TrackHex: "#DCE3D8",
        AccentHex: "#849B85",
        TextHex: "#4D6650",
        BadgeBgHex: "#E3EAE0",
        SoftBorderHex: "#CFD9CC",
        GlowBaseOpacity: 0.18,
        GlowAmpOpacity: 0.02);

    private static readonly RepoTheme DustyMauveTheme = new(
        "mauve", "mauve",
        GradientTopHex: "#FCF8F5",
        GradientMidHex: "#F2EAEB",
        GradientEdgeHex: "#EAE0E3",
        TrackHex: "#E6DCE0",
        AccentHex: "#A48996",
        TextHex: "#6E5160",
        BadgeBgHex: "#EAE0E5",
        SoftBorderHex: "#D9CCD2",
        GlowBaseOpacity: 0.18,
        GlowAmpOpacity: 0.02);

    private static readonly RepoTheme SandApricotTheme = new(
        "apricot", "apricot",
        GradientTopHex: "#FCF8F0",
        GradientMidHex: "#F4EBDC",
        GradientEdgeHex: "#EDE0CC",
        TrackHex: "#E6D7C2",
        AccentHex: "#C2956B",
        TextHex: "#7C5634",
        BadgeBgHex: "#EDE0CD",
        SoftBorderHex: "#DECDB5",
        GlowBaseOpacity: 0.18,
        GlowAmpOpacity: 0.02);

    private static readonly RepoTheme WarmLinenTheme = new(
        "other", "other",
        GradientTopHex: "#F9F5ED",
        GradientMidHex: "#F2EBDF",
        GradientEdgeHex: "#ECE4D7",
        TrackHex: "#DFD6C7",
        AccentHex: "#A39586",
        TextHex: "#61564C",
        BadgeBgHex: "#E7DFD2",
        SoftBorderHex: "#D6CBBA",
        GlowBaseOpacity: 0.18,
        GlowAmpOpacity: 0.02);

    private static readonly Dictionary<string, RepoTheme> CuratedByAccentHex = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#7E93A6"] = SlateMistTheme,
        ["#849B85"] = SageOatTheme,
        ["#A48996"] = DustyMauveTheme,
        ["#C2956B"] = SandApricotTheme,
        ["#A39586"] = WarmLinenTheme
    };

    public static RepoTheme GetTheme(string? repo, IReadOnlyList<RepoDefinition>? configuredRepos = null)
    {
        var raw = (repo ?? string.Empty).Trim();
        var effectiveKey = string.IsNullOrEmpty(raw) ? "other" : raw;

        if (configuredRepos is { Count: > 0 })
        {
            for (int i = 0; i < configuredRepos.Count; i++)
            {
                var def = configuredRepos[i];
                if (string.Equals(def.Key, effectiveKey, StringComparison.OrdinalIgnoreCase))
                {
                    var display = string.IsNullOrWhiteSpace(def.DisplayName) ? def.Key : def.DisplayName.Trim();
                    return FromHex(def.Key, display, def.Color);
                }
            }
        }

        if (string.Equals(effectiveKey, "other", StringComparison.OrdinalIgnoreCase))
        {
            return WarmLinenTheme with { RepoKey = "other", DisplayName = "other" };
        }

        var assignedHex = PickDeterministicPoolHex(effectiveKey);
        return FromHex(effectiveKey, effectiveKey, assignedHex);
    }

    public static string PickDeterministicPoolHex(string repoKey)
    {
        if (string.IsNullOrWhiteSpace(repoKey) ||
            string.Equals(repoKey.Trim(), "other", StringComparison.OrdinalIgnoreCase))
        {
            return DefaultAccentHex;
        }

        uint hash = ComputeFnv1a32(repoKey.Trim().ToLowerInvariant());
        int index = (int)(hash % (uint)MorandiPresets.Length);
        return MorandiPresets[index].Hex;
    }

    public static RepoTheme FromHex(string repoKey, string? displayName, string? accentHex)
    {
        var key = string.IsNullOrWhiteSpace(repoKey) ? "other" : repoKey.Trim();
        var label = string.IsNullOrWhiteSpace(displayName) ? key : displayName.Trim();

        if (!TagColorHelper.TryNormalizeHex(accentHex, out var normalizedHex, out var accent))
        {
            TagColorHelper.TryNormalizeHex(DefaultAccentHex, out normalizedHex, out accent);
        }

        if (CuratedByAccentHex.TryGetValue(normalizedHex, out var curated))
        {
            return curated with { RepoKey = key, DisplayName = label };
        }

        var gradTop = TagColorHelper.Blend(accent, WarmTopBase, accentWeight: 0.05);
        var gradMid = TagColorHelper.Blend(accent, WarmMidBase, accentWeight: 0.14);
        var gradEdge = TagColorHelper.Blend(accent, WarmEdgeBase, accentWeight: 0.22);
        var track = TagColorHelper.Blend(accent, WarmTrackBase, accentWeight: 0.30);
        var badgeBg = TagColorHelper.Blend(accent, TagColorHelper.WarmBaseColor, accentWeight: 0.18);
        var softBorder = TagColorHelper.Blend(accent, WarmBorderBase, accentWeight: 0.34);
        var textColor = TagColorHelper.ComputeReadableForeground(accent, badgeBg);

        return new RepoTheme(
            RepoKey: key,
            DisplayName: label,
            GradientTopHex: TagColorHelper.ToHex(gradTop),
            GradientMidHex: TagColorHelper.ToHex(gradMid),
            GradientEdgeHex: TagColorHelper.ToHex(gradEdge),
            TrackHex: TagColorHelper.ToHex(track),
            AccentHex: normalizedHex,
            TextHex: TagColorHelper.ToHex(textColor),
            BadgeBgHex: TagColorHelper.ToHex(badgeBg),
            SoftBorderHex: TagColorHelper.ToHex(softBorder),
            GlowBaseOpacity: 0.18,
            GlowAmpOpacity: 0.02);
    }

    private static uint ComputeFnv1a32(string text)
    {
        const uint offsetBasis = 2166136261u;
        const uint prime = 16777619u;

        uint hash = offsetBasis;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }
        return hash;
    }
}
