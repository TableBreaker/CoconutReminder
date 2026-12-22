using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CoconutReminder.Models;
using CoconutReminder.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;

namespace CoconutReminder.Controls;

public partial class BubbleControl : System.Windows.Controls.UserControl, IBubbleVisual
{
    public string TaskId { get; private set; } = string.Empty;
    public TaskItem TaskData { get; private set; } = new();
    public double Diameter { get; private set; } = 132;
    public bool IsArchiving { get; private set; }

    private readonly Func<string?, TagVisualStyle?>? _tagStyleResolver;
    private readonly Func<string?, RepoTheme>? _repoThemeResolver;
    private double _lastRenderedSweep = -1;
    private double _lastRenderedDiameter = -1;
    private bool _isIndeterminateArc;
    private bool _hasHighlightRing;
    private double _glowBaseOpacity = 0.18;
    private double _glowAmpOpacity = 0.02;
    private long _lastMetaUpdateUnixSec = long.MinValue;
    private string _lastMetaText = string.Empty;

    public BubbleControl(
        Func<string?, TagVisualStyle?>? tagStyleResolver = null,
        Func<string?, RepoTheme>? repoThemeResolver = null)
    {
        InitializeComponent();
        _tagStyleResolver = tagStyleResolver;
        _repoThemeResolver = repoThemeResolver;
    }

    public void BindTask(TaskItem item)
    {
        var previous = TaskData;
        TaskId = item.Id;
        TaskData = item.Clone();
        if (IsArchiving)
        {
            return;
        }

        // A heartbeat or progress report should not replace brushes, reset the glow,
        // or rebuild an unchanged arc. Settings changes call RefreshVisual directly.
        if (previous.Id.Length == 0 || previous.Id != item.Id || previous.Repo != item.Repo ||
            previous.Kind != item.Kind || previous.Status != item.Status)
        {
            ApplyVisualState();
            return;
        }

        if (previous.Name != item.Name)
        {
            NameText.Text = item.Name;
        }
        if (previous.Progress != item.Progress)
        {
            UpdateProgressArcGeometry();
        }
        if (previous.Progress != item.Progress || previous.CreatedAt != item.CreatedAt ||
            previous.CompletedAt != item.CompletedAt)
        {
            RefreshMetaText(DateTimeOffset.UtcNow);
        }
    }

    public void RefreshVisual()
    {
        if (!IsArchiving)
        {
            ApplyVisualState();
        }
    }

    public void RefreshTagVisual() => RefreshVisual();

    public void SetDiameter(double diameter)
    {
        var clamped = Math.Clamp(diameter, 78, 160);
        if (Math.Abs(Diameter - clamped) < 0.25)
        {
            return;
        }

        Diameter = clamped;
        Width = clamped;
        Height = clamped;
        NameText.FontSize = clamped < 105 ? 11 : 12;
        RepoText.FontSize = clamped < 105 ? 9 : 10;
        MetaText.FontSize = clamped < 105 ? 9 : 10;
        UpdateProgressArcGeometry(force: true);
    }

    public void SetPosition(
        double centerX,
        double centerY,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0,
        bool snapToDevicePixels = false)
    {
        double rawX = centerX - Diameter / 2.0;
        double rawY = centerY - Diameter / 2.0;

        if (snapToDevicePixels)
        {
            double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
            double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;
            BubbleTranslate.X = Math.Round(rawX * sx) / sx;
            BubbleTranslate.Y = Math.Round(rawY * sy) / sy;
        }
        else
        {
            // Continuous sub-pixel coordinates eliminate 1px stair-stepping during gentle 60-144Hz drift
            BubbleTranslate.X = rawX;
            BubbleTranslate.Y = rawY;
        }
    }

    public void SetScale(double scale)
    {
        if (Math.Abs(BubbleScale.ScaleX - scale) > 0.0001 ||
            Math.Abs(BubbleScale.ScaleY - scale) > 0.0001)
        {
            BubbleScale.ScaleX = scale;
            BubbleScale.ScaleY = scale;
        }
    }

    public void UpdateFrameAnimation(double dtSeconds, double phaseRad, DateTimeOffset nowUtc)
    {
        if (IsArchiving)
        {
            return;
        }

        if (_isIndeterminateArc && TaskData.Status == BubbleTaskStatus.Running)
        {
            ArcRotate.Angle = (ArcRotate.Angle + dtSeconds * 92.0) % 360.0;
        }

        if (TaskData.Status == BubbleTaskStatus.Running)
        {
            // Soft low-saturation breathing glow (~16-20%, or ~14-18% for custom linen)
            GlowRing.Opacity = _glowBaseOpacity + _glowAmpOpacity * Math.Sin(phaseRad * 1.6);
        }

        if (_hasHighlightRing)
        {
            // Soft custom tag highlight breathing glow (~18% ± 3%)
            TagGlowRing.Opacity = 0.18 + 0.03 * Math.Sin(phaseRad * 1.9);
        }

        // Throttle elapsed time formatting to 1Hz (never re-assign TextBlock.Text at 60-144fps)
        long currentSec = nowUtc.ToUnixTimeSeconds();
        if (currentSec != _lastMetaUpdateUnixSec)
        {
            _lastMetaUpdateUnixSec = currentSec;
            RefreshMetaText(nowUtc);
        }
    }

    public void EnterArchivingVisual(BubbleTaskStatus terminalStatus)
    {
        IsArchiving = true;
        TaskData.Status = terminalStatus;
        ActiveContent.Visibility = Visibility.Collapsed;
        ArchiveOverlay.Visibility = Visibility.Visible;
        BlockedRing.Visibility = Visibility.Collapsed;
        ProgressArc.Visibility = Visibility.Collapsed;
        GlowRing.Visibility = Visibility.Collapsed;
        TagGlowRing.Visibility = Visibility.Collapsed;
        TagDoubleRing.Visibility = Visibility.Collapsed;
        _hasHighlightRing = false;
        TrackRing.Visibility = Visibility.Visible;
        TrackRing.Opacity = 0.92;

        WpfColor fillTop, fillMid, fillEdge, border, ring, text;
        string icon, label;
        switch (terminalStatus)
        {
            case BubbleTaskStatus.Done:
                fillTop = ParseColor("#F0F6EE");
                fillMid = ParseColor("#E5EFE3");
                fillEdge = ParseColor("#D8E6D5");
                border = ParseColor("#C4D8C1");
                ring = ParseColor("#7FA17B");
                text = ParseColor("#486846");
                icon = "✓";
                label = L.Get("Str_Status_DoneVerb");
                break;
            case BubbleTaskStatus.Failed:
                fillTop = ParseColor("#F9EEEC");
                fillMid = ParseColor("#F3E2DE");
                fillEdge = ParseColor("#EBD4CE");
                border = ParseColor("#DEC0B9");
                ring = ParseColor("#BC6C5E");
                text = ParseColor("#8F4437");
                icon = "✕";
                label = L.Get("Str_Status_Failed");
                break;
            default:
                fillTop = ParseColor("#F3EDE4");
                fillMid = ParseColor("#EAE2D6");
                fillEdge = ParseColor("#E1D7C8");
                border = ParseColor("#D3C7B6");
                ring = ParseColor("#A39586");
                text = ParseColor("#7A6D60");
                icon = "⊘";
                label = L.Get("Str_Status_Cancelled");
                break;
        }

        BubbleBody.Fill = BuildThreeStopGlassBrush(fillTop, fillMid, fillEdge);
        BubbleBody.Stroke = FreezeSolid(border);
        TrackRing.Stroke = FreezeSolid(ring);
        ArchiveIcon.Text = icon;
        ArchiveIcon.Foreground = FreezeSolid(text);
        ArchiveLabel.Text = label;
        ArchiveLabel.Foreground = FreezeSolid(text);
    }

    private void ApplyVisualState()
    {
        var theme = _repoThemeResolver?.Invoke(TaskData.Repo) ?? RepoPalette.GetTheme(TaskData.Repo);
        var accentBrush = theme.CreateAccentBrush();
        var trackBrush = theme.CreateTrackBrush();
        var textBrush = theme.CreateTextBrush();

        _glowBaseOpacity = theme.GlowBaseOpacity;
        _glowAmpOpacity = theme.GlowAmpOpacity;

        RepoText.Text = theme.DisplayName;
        RepoText.Foreground = textBrush;
        RepoBadge.Background = theme.CreateBadgeBgBrush();
        NameText.Text = TaskData.Name;

        BubbleBody.Fill = BuildThreeStopGlassBrush(theme.GradientTopColor, theme.GradientMidColor, theme.GradientEdgeColor);
        BubbleBody.Stroke = theme.CreateSoftBorderBrush();
        BubbleBody.StrokeThickness = 1.15;
        TrackRing.Stroke = trackBrush;
        ProgressArc.Stroke = accentBrush;
        GlowRing.Fill = BuildHaloBrush(theme.AccentColor);

        var tagStyle = _tagStyleResolver?.Invoke(TaskData.Kind);
        _hasHighlightRing = tagStyle?.HighlightRing == true;
        if (tagStyle is not null)
        {
            TagBadgeText.Text = tagStyle.Label;
            TagBadgeText.Foreground = tagStyle.CreateBadgeForegroundBrush();
            TagBadge.Background = tagStyle.CreateBadgeBackgroundBrush();
            TagBadge.BorderBrush = tagStyle.CreateBadgeBorderBrush();
            TagBadge.Visibility = Visibility.Visible;

            if (tagStyle.HighlightRing)
            {
                TagDoubleRing.Stroke = tagStyle.CreateAccentBrush();
                TagDoubleRing.Opacity = 0.75;
                TagDoubleRing.Visibility = Visibility.Visible;

                TagGlowRing.Fill = BuildHaloBrush(tagStyle.AccentColor);
                TagGlowRing.Opacity = 0.18;
                TagGlowRing.Visibility = Visibility.Visible;
            }
            else
            {
                TagDoubleRing.Visibility = Visibility.Collapsed;
                TagGlowRing.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            TagBadge.Visibility = Visibility.Collapsed;
            TagDoubleRing.Visibility = Visibility.Collapsed;
            TagGlowRing.Visibility = Visibility.Collapsed;
        }

        switch (TaskData.Status)
        {
            case BubbleTaskStatus.Running:
                Opacity = 1.0;
                GlowRing.Visibility = Visibility.Visible;
                GlowRing.Opacity = _glowBaseOpacity;
                TrackRing.Visibility = Visibility.Visible;
                TrackRing.Opacity = 1.0;
                BlockedRing.Visibility = Visibility.Collapsed;
                ProgressArc.Visibility = Visibility.Visible;
                StatusPill.Background = System.Windows.Media.Brushes.Transparent;
                MetaText.Foreground = FreezeSolid(ParseColor("#87796B"));
                UpdateProgressArcGeometry(force: true);
                break;

            case BubbleTaskStatus.Blocked:
                Opacity = 1.0;
                GlowRing.Visibility = Visibility.Collapsed;
                TrackRing.Visibility = Visibility.Collapsed;
                BlockedRing.Visibility = Visibility.Visible;
                ProgressArc.Visibility = Visibility.Collapsed;
                StatusPill.Background = FreezeSolid(ParseColor("#F3E8D0"));
                MetaText.Foreground = FreezeSolid(ParseColor("#8A6528"));
                break;

            case BubbleTaskStatus.Queued:
                Opacity = 0.92;
                GlowRing.Visibility = Visibility.Collapsed;
                TrackRing.Visibility = Visibility.Collapsed;
                BlockedRing.Visibility = Visibility.Collapsed;
                ProgressArc.Visibility = Visibility.Collapsed;
                BubbleBody.Stroke = FreezeSolid(ParseColor("#D3C7B6"));
                BubbleBody.StrokeThickness = 1.5;
                StatusPill.Background = FreezeSolid(ParseColor("#ECE3D4"));
                MetaText.Foreground = FreezeSolid(ParseColor("#7D6E5F"));
                break;
        }

        var now = DateTimeOffset.UtcNow;
        _lastMetaUpdateUnixSec = now.ToUnixTimeSeconds();
        RefreshMetaText(now);
    }

    private void RefreshMetaText(DateTimeOffset nowUtc)
    {
        string next = TaskData.Status switch
        {
            BubbleTaskStatus.Blocked => L.Get("Str_Status_Blocked"),
            BubbleTaskStatus.Queued => L.Get("Str_Status_Queued"),
            _ => TaskData.Progress.HasValue
                ? $"{TaskData.Progress.Value}% · {TaskItem.FormatDuration(TaskData.GetDuration(nowUtc))}"
                : TaskItem.FormatDuration(TaskData.GetDuration(nowUtc))
        };

        if (!string.Equals(_lastMetaText, next, StringComparison.Ordinal))
        {
            _lastMetaText = next;
            MetaText.Text = next;
        }
    }

    private void UpdateProgressArcGeometry(bool force = false)
    {
        if (TaskData.Status != BubbleTaskStatus.Running)
        {
            return;
        }

        double sweep;
        if (TaskData.Progress.HasValue)
        {
            _isIndeterminateArc = false;
            ArcRotate.Angle = 0;
            sweep = Math.Clamp(TaskData.Progress.Value, 0, 100) * 3.6;
        }
        else
        {
            _isIndeterminateArc = true;
            sweep = 108.0;
        }

        if (!force &&
            Math.Abs(sweep - _lastRenderedSweep) < 0.2 &&
            Math.Abs(Diameter - _lastRenderedDiameter) < 0.2)
        {
            return;
        }

        _lastRenderedSweep = sweep;
        _lastRenderedDiameter = Diameter;
        ProgressArc.Data = ArcGeometryHelper.BuildArc(Diameter, strokeThickness: 7.4, startAngleDeg: 0, sweepAngleDeg: sweep);
    }

    private static WpfBrush BuildHaloBrush(WpfColor accentColor)
    {
        var brush = new RadialGradientBrush
        {
            Center = new System.Windows.Point(0.5, 0.5),
            GradientOrigin = new System.Windows.Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(255, accentColor.R, accentColor.G, accentColor.B), 0.60));
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(120, accentColor.R, accentColor.G, accentColor.B), 0.80));
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, accentColor.R, accentColor.G, accentColor.B), 1.0));
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }

    private static WpfBrush BuildThreeStopGlassBrush(WpfColor top, WpfColor mid, WpfColor edge)
    {
        // Opaque (alpha=255) gradient stops ensure ClearTypeHint renders razor-sharp text with zero alpha fringe
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new System.Windows.Point(0.32, 0.24),
            Center = new System.Windows.Point(0.46, 0.44),
            RadiusX = 0.74,
            RadiusY = 0.74
        };
        brush.GradientStops.Add(new GradientStop(top, 0.0));
        brush.GradientStops.Add(new GradientStop(mid, 0.64));
        brush.GradientStops.Add(new GradientStop(edge, 1.0));
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }

    private static SolidColorBrush FreezeSolid(WpfColor color)
    {
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }

    private static WpfColor ParseColor(string hex) => (WpfColor)WpfColorConverter.ConvertFromString(hex);
}
