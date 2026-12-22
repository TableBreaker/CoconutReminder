using CoconutReminder.Models;
using WpfColor = System.Windows.Media.Color;

namespace CoconutReminder.Services;

public static class TagColorHelper
{
    public const double MinForegroundContrast = 4.8;
    public const string FallbackAccentHex = "#A39586";

    // Warm paper base matching the Coconut board (#FAF6EE)
    public static readonly WpfColor WarmBaseColor = WpfColor.FromRgb(0xFA, 0xF6, 0xEE);

    // Warm dark neutral fallback for achromatic / near-white accents
    public static readonly WpfColor WarmDarkNeutralColor = WpfColor.FromRgb(0x4F, 0x45, 0x3D);
    private static readonly WpfColor DeepEspressoFallback = WpfColor.FromRgb(0x3B, 0x31, 0x2B);

    public static (string Hex, string Name)[] MorandiPresets =>
    [
        ("#C97E6D", L.Get("Str_Color_TerracottaRose")),
        ("#C69A53", L.Get("Str_Color_WarmWheatGold")),
        ("#7FA17B", L.Get("Str_Color_SageGreen")),
        ("#7E93A6", L.Get("Str_Color_SlateMist")),
        ("#A48996", L.Get("Str_Color_DustyRose")),
        ("#C2956B", L.Get("Str_Color_CaramelMilkTea")),
        ("#BC6C5E", L.Get("Str_Color_BrickRed")),
        ("#7A6C5E", L.Get("Str_Color_WarmBrownGray"))
    ];

    /// <summary>
    /// Parses #RGB or #RRGGBB into canonical uppercase #RRGGBB and a WPF Color.
    /// </summary>
    public static bool TryNormalizeHex(string? raw, out string normalizedHex, out WpfColor color)
    {
        normalizedHex = string.Empty;
        color = default;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed[0] != '#')
        {
            return false;
        }

        var hex = trimmed[1..];
        string expanded;
        if (hex.Length == 3)
        {
            if (!IsHexDigit(hex[0]) || !IsHexDigit(hex[1]) || !IsHexDigit(hex[2]))
            {
                return false;
            }

            expanded = new string([
                char.ToUpperInvariant(hex[0]), char.ToUpperInvariant(hex[0]),
                char.ToUpperInvariant(hex[1]), char.ToUpperInvariant(hex[1]),
                char.ToUpperInvariant(hex[2]), char.ToUpperInvariant(hex[2])
            ]);
        }
        else if (hex.Length == 6)
        {
            for (int i = 0; i < 6; i++)
            {
                if (!IsHexDigit(hex[i]))
                {
                    return false;
                }
            }

            expanded = hex.ToUpperInvariant();
        }
        else
        {
            return false;
        }

        byte r = Convert.ToByte(expanded[0..2], 16);
        byte g = Convert.ToByte(expanded[2..4], 16);
        byte b = Convert.ToByte(expanded[4..6], 16);

        normalizedHex = "#" + expanded;
        color = WpfColor.FromRgb(r, g, b);
        return true;
    }

    public static TagVisualStyle DeriveVisualStyle(
        string key,
        string label,
        string accentHex,
        bool highlightRing,
        bool isFallback = false)
    {
        if (!TryNormalizeHex(accentHex, out var normalizedHex, out var accent))
        {
            TryNormalizeHex(FallbackAccentHex, out normalizedHex, out accent);
        }

        var badgeBg = Blend(accent, WarmBaseColor, accentWeight: 0.18);
        var badgeBorder = Blend(accent, WarmBaseColor, accentWeight: 0.45);
        var badgeFg = ComputeReadableForeground(accent, badgeBg);

        return new TagVisualStyle(
            Key: key,
            Label: string.IsNullOrWhiteSpace(label) ? key : label.Trim(),
            AccentHex: normalizedHex,
            HighlightRing: highlightRing,
            IsFallback: isFallback,
            AccentColor: accent,
            BadgeBackgroundColor: badgeBg,
            BadgeBorderColor: badgeBorder,
            BadgeForegroundColor: badgeFg);
    }

    public static WpfColor Blend(WpfColor a, WpfColor b, double accentWeight)
    {
        double wa = Math.Clamp(accentWeight, 0.0, 1.0);
        double wb = 1.0 - wa;
        byte r = (byte)Math.Clamp(Math.Round(a.R * wa + b.R * wb), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(a.G * wa + b.G * wb), 0, 255);
        byte bl = (byte)Math.Clamp(Math.Round(a.B * wa + b.B * wb), 0, 255);
        return WpfColor.FromRgb(r, g, bl);
    }

    public static WpfColor ComputeReadableForeground(WpfColor accent, WpfColor background)
    {
        RgbToHsl(accent, out double h, out double s, out double l);

        // Very low saturation (pure white, light/mid neutral gray, black) -> warm neutral dark gray
        if (s < 0.10 || (l > 0.92 && s < 0.22))
        {
            if (l < 0.28 && GetContrastRatio(accent, background) >= MinForegroundContrast)
            {
                return accent;
            }

            return GetContrastRatio(WarmDarkNeutralColor, background) >= MinForegroundContrast
                ? WarmDarkNeutralColor
                : DeepEspressoFallback;
        }

        // Preserve hue while keeping saturation harmonious with the warm Morandi palette
        double targetSat = Math.Clamp(s, 0.26, 0.76);

        // If the accent itself (at targetSat and original lightness) already meets >= 4.8:1, use it directly
        double startLightness = Math.Min(l, 0.48);
        var initialCandidate = HslToRgb(h, targetSat, startLightness);
        if (GetContrastRatio(initialCandidate, background) >= MinForegroundContrast)
        {
            // For already-dark accents (e.g., deep navy), preserve their natural lightness if >= 4.8:1
            if (l < startLightness && GetContrastRatio(accent, background) >= MinForegroundContrast)
            {
                return accent;
            }

            return initialCandidate;
        }

        // Binary search for the highest lightness in [0.05, startLightness] that guarantees WCAG >= 4.8:1
        double lo = 0.05;
        double hi = startLightness;
        WpfColor best = HslToRgb(h, targetSat, lo);

        for (int i = 0; i < 18; i++)
        {
            double mid = (lo + hi) * 0.5;
            var candidate = HslToRgb(h, targetSat, mid);
            if (GetContrastRatio(candidate, background) >= MinForegroundContrast)
            {
                best = candidate;
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        if (GetContrastRatio(best, background) >= MinForegroundContrast)
        {
            return best;
        }

        return DeepEspressoFallback;
    }

    public static double GetRelativeLuminance(WpfColor color)
    {
        static double Linearize(byte channel)
        {
            double c = channel / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R)
             + 0.7152 * Linearize(color.G)
             + 0.0722 * Linearize(color.B);
    }

    public static double GetContrastRatio(WpfColor a, WpfColor b)
    {
        double la = GetRelativeLuminance(a);
        double lb = GetRelativeLuminance(b);
        double lighter = Math.Max(la, lb);
        double darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static string ToHex(WpfColor color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') ||
        (c >= 'a' && c <= 'f') ||
        (c >= 'A' && c <= 'F');

    private static void RgbToHsl(WpfColor color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        l = (max + min) * 0.5;

        if (delta < 1e-6)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

        if (Math.Abs(max - r) < 1e-6)
        {
            h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
        }
        else if (Math.Abs(max - g) < 1e-6)
        {
            h = ((b - r) / delta) + 2.0;
        }
        else
        {
            h = ((r - g) / delta) + 4.0;
        }

        h *= 60.0;
    }

    private static WpfColor HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        if (s < 1e-6)
        {
            byte v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return WpfColor.FromRgb(v, v, v);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        double hk = h / 360.0;

        static double HueToChannel(double pVal, double qVal, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return pVal + (qVal - pVal) * 6.0 * t;
            if (t < 0.5) return qVal;
            if (t < 2.0 / 3.0) return pVal + (qVal - pVal) * (2.0 / 3.0 - t) * 6.0;
            return pVal;
        }

        byte r = (byte)Math.Clamp(Math.Round(HueToChannel(p, q, hk + 1.0 / 3.0) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(HueToChannel(p, q, hk) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(HueToChannel(p, q, hk - 1.0 / 3.0) * 255.0), 0, 255);
        return WpfColor.FromRgb(r, g, b);
    }
}
