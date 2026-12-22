using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CoconutReminder.Services;
using static CoconutReminder.Controls.UiHelpers;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace CoconutReminder.Controls;

public partial class SettingsPanel : System.Windows.Controls.UserControl
{
    private TagStore _tagStore = null!;
    private RepoStore _repoStore = null!;
    private string _dataDirectory = null!;
    private SettingsTab _activeSettingsTab = SettingsTab.Tags;

    public event Action<string>? LanguageSelected;

    public SettingsPanel() => InitializeComponent();

    public void Initialize(TagStore tagStore, RepoStore repoStore, string dataDirectory)
    {
        _tagStore = tagStore;
        _repoStore = repoStore;
        _dataDirectory = dataDirectory;
        UpdateLanguageButtonStyles();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(SettingsTab? initialTab = null)
    {
        if (IsOpen)
        {
            if (initialTab.HasValue) SwitchSettingsTab(initialTab.Value);
            return;
        }

        ResetTagFormToCreateMode();
        ResetRepoFormToCreateMode();
        RebuildTagManagerList();
        RebuildRepoManagerList();
        UpdateLanguageButtonStyles();
        SwitchSettingsTab(initialTab ?? _activeSettingsTab);
        Visibility = Visibility.Visible;
    }

    public void Close() => Visibility = Visibility.Collapsed;

    public void RefreshLanguage()
    {
        UpdateLanguageButtonStyles();
        if (!IsOpen) return;
        RefreshTagFormLabels();
        RefreshRepoFormLabels();
        RebuildTagManagerList();
        RebuildRepoManagerList();
        UpdateTagFormPreview();
        UpdateRepoFormPreview();
        UpdateSettingsCountBadge();
    }

    private void LangAutoButton_Click(object sender, RoutedEventArgs e) => LanguageSelected?.Invoke(AppLanguage.Auto);
    private void LangZhButton_Click(object sender, RoutedEventArgs e) => LanguageSelected?.Invoke(AppLanguage.ZhCn);
    private void LangEnButton_Click(object sender, RoutedEventArgs e) => LanguageSelected?.Invoke(AppLanguage.EnUs);

    private void UpdateLanguageButtonStyles()
    {
        var pref = L.Preference;
        ApplyTabButtonStyle(LangAutoButton, isActive: pref == AppLanguage.Auto);
        ApplyTabButtonStyle(LangZhButton, isActive: pref == AppLanguage.ZhCn);
        ApplyTabButtonStyle(LangEnButton, isActive: pref == AppLanguage.EnUs);
    }

    public void RefreshTags()
    {
        if (!IsOpen) return;
        RebuildTagManagerList();
        UpdateSettingsCountBadge();
    }

    public void RefreshRepos()
    {
        if (!IsOpen) return;
        RebuildRepoManagerList();
        UpdateSettingsCountBadge();
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e) => Close();
    private void SettingsScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => Close();

    private void TagsTabButton_Click(object sender, RoutedEventArgs e) => SwitchSettingsTab(SettingsTab.Tags);
    private void ReposTabButton_Click(object sender, RoutedEventArgs e) => SwitchSettingsTab(SettingsTab.Repos);

    private void OpenConfigDirButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            Process.Start(new ProcessStartInfo(_dataDirectory)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore explorer launch errors
        }
    }

    private void SwitchSettingsTab(SettingsTab tab)
    {
        _activeSettingsTab = tab;
        bool isTags = tab == SettingsTab.Tags;

        TagsTabPanel.Visibility = isTags ? Visibility.Visible : Visibility.Collapsed;
        ReposTabPanel.Visibility = isTags ? Visibility.Collapsed : Visibility.Visible;

        ApplyTabButtonStyle(TagsTabButton, isActive: isTags);
        ApplyTabButtonStyle(ReposTabButton, isActive: !isTags);

        SettingsBody.ScrollToTop();
        UpdateSettingsCountBadge();
    }

    private void ApplyTabButtonStyle(WpfButton button, bool isActive)
    {
        if (isActive)
        {
            button.Background = FreezeBrush("#FCF9F2");
            button.BorderBrush = FreezeBrush("#DDD0BC");
            button.Foreground = FreezeBrush("#3B312B");
            button.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            button.Background = WpfBrushes.Transparent;
            button.BorderBrush = WpfBrushes.Transparent;
            button.Foreground = FreezeBrush("#7C6E60");
            button.FontWeight = FontWeights.Medium;
        }
    }

    private void UpdateSettingsCountBadge()
    {
        var list = _activeSettingsTab == SettingsTab.Tags ? TagManagerListControl : RepoManagerListControl;
        SettingsCountText.Text = L.Format("Str_Settings_ItemCount", list.Items.Count);
    }

    private static Border CreateLabelPill(string label, WpfBrush fill, WpfBrush outline, WpfBrush foreground)
    {
        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = fill,
            BorderBrush = outline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
                MaxWidth = 80,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
    }

    private static Border BuildManagerRow(FrameworkElement labels, string detail, bool isSelected,
        string deleteHint, Action edit, Action remove)
    {
        // Reserve the delete button first, then trim long keys to the actual space available.
        var panel = new DockPanel();
        var delete = new WpfButton
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = FreezeBrush("#87796B"),
            FontSize = 13,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = BuildRoundedButtonTemplate(6),
            ToolTip = deleteHint
        };
        delete.Click += (_, e) =>
        {
            e.Handled = true;
            remove();
        };
        DockPanel.SetDock(delete, Dock.Right);
        panel.Children.Add(delete);
        panel.Children.Add(labels);
        panel.Children.Add(new TextBlock
        {
            Text = detail,
            ToolTip = detail,
            FontSize = 10.5,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
            Foreground = FreezeBrush("#87796B"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = FreezeBrush(isSelected ? "#EDE3D2" : "#FCF9F2"),
            BorderBrush = FreezeBrush(isSelected ? "#C8B79E" : "#EAE0CF"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4.5, 6, 4.5),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = panel
        };
        row.MouseLeftButtonUp += (_, _) => edit();
        return row;
    }

    private void RebuildPresetColorDots(WrapPanel targetPanel, (string Hex, string Name)[] presets, string? activeNormalizedHex, Action<string> onPicked)
    {
        targetPanel.Children.Clear();
        foreach (var (hex, name) in presets)
        {
            bool isActive = !string.IsNullOrEmpty(activeNormalizedHex) &&
                            string.Equals(hex, activeNormalizedHex, StringComparison.OrdinalIgnoreCase);

            var dot = new Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = FreezeBrush(hex),
                Stroke = isActive ? FreezeBrush("#4A3F37") : FreezeBrush("#D8CBB8"),
                StrokeThickness = isActive ? 2.0 : 1.0
            };

            var btn = new WpfButton
            {
                Content = dot,
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 0),
                Background = isActive ? FreezeBrush("#EFE7D9") : WpfBrushes.Transparent,
                BorderBrush = isActive ? FreezeBrush("#C8B79E") : WpfBrushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{name} ({hex})"
            };
            btn.Template = BuildRoundedButtonTemplate(12);
            var capturedHex = hex;
            btn.Click += (_, _) => onPicked(capturedHex);

            targetPanel.Children.Add(btn);
        }
    }

    private static string? PickColorWithDialog(string? currentHex)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true
        };

        if (TagColorHelper.TryNormalizeHex(currentHex, out _, out var currentColor))
        {
            dialog.Color = System.Drawing.Color.FromArgb(currentColor.R, currentColor.G, currentColor.B);
        }

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var picked = dialog.Color;
            return $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
        }

        return null;
    }

    private static WpfBrush BuildMiniBubbleGradient(WpfColor top, WpfColor mid, WpfColor edge)
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new WpfPoint(0.32, 0.24),
            Center = new WpfPoint(0.46, 0.44),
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

    private static WpfBrush BuildPreviewHaloBrush(WpfColor accentColor)
    {
        var brush = new RadialGradientBrush
        {
            Center = new WpfPoint(0.5, 0.5),
            GradientOrigin = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(255, accentColor.R, accentColor.G, accentColor.B), 0.55));
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(120, accentColor.R, accentColor.G, accentColor.B), 0.80));
        brush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, accentColor.R, accentColor.G, accentColor.B), 1.0));
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }
}
