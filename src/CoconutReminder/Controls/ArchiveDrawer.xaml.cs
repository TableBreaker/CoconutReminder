using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CoconutReminder.Models;
using CoconutReminder.Services;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;
using static CoconutReminder.Controls.UiHelpers;

namespace CoconutReminder.Controls;

public partial class ArchiveDrawer : System.Windows.Controls.UserControl
{
    private const int PageSize = 20;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private TaskStore _store = null!;
    private TagStore _tagStore = null!;
    private RepoStore _repoStore = null!;
    private IReadOnlyList<TaskItem> _archive = [];
    private long _archiveRevision;
    private IReadOnlyList<TaskItem> _matches = [];
    private readonly Dictionary<string, string> _repoNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _tagLabels = new(StringComparer.OrdinalIgnoreCase);
    private int _visibleLimit;
    public bool IsOpen { get; private set; }

    public ArchiveDrawer()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateDrawerHeight();
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            if (IsOpen) RebuildArchiveList(resetPage: true);
        };
    }

    public void Initialize(TaskStore store, TagStore tagStore, RepoStore repoStore)
    {
        _store = store;
        _tagStore = tagStore;
        _repoStore = repoStore;
        Refresh();
    }

    public void Refresh()
    {
        DismissClearPrompt();
        if (IsOpen) (_archive, _archiveRevision) = _store.GetArchiveSnapshot();
        int count = IsOpen ? _archive.Count : _store.GetCounts().ArchivedCount;
        ArchiveHeaderTitle.Text = L.Format("Str_Archive_Header", count);
        ClearArchiveButton.IsEnabled = count > 0;
        if (!IsOpen) return;

        // Search cached display names without deriving colors or resolving a theme per row.
        _repoNames.Clear();
        _tagLabels.Clear();
        foreach (var repo in _repoStore.GetRepos()) _repoNames[repo.Key] = repo.DisplayName;
        foreach (var tag in _tagStore.GetTags()) _tagLabels[tag.Key] = tag.Label;
        bool resetPage = _visibleLimit == 0 || _searchDelay.IsEnabled;
        _searchDelay.Stop();
        RebuildArchiveList(resetPage);
    }

    private void UpdateDrawerHeight()
    {
        if (ActualHeight > 0)
        {
            DrawerPanel.Height = Math.Clamp(ActualHeight * 0.68, 280, Math.Max(300, ActualHeight - 70));
        }
    }

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = true;
        IsHitTestVisible = true;
        ArchiveOverlay.Visibility = Visibility.Visible;
        UpdateDrawerHeight();
        Refresh();

        var slide = new DoubleAnimation(DrawerPanel.Height, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220));
        ArchiveDrawerTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        ArchiveScrim.BeginAnimation(OpacityProperty, fade);
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        IsHitTestVisible = false;
        DismissClearPrompt();
        _searchDelay.Stop();
        _archive = [];
        _matches = [];
        _repoNames.Clear();
        _tagLabels.Clear();
        _visibleLimit = 0;

        if (!IsVisible)
        {
            HideOverlay();
            return;
        }

        var slide = new DoubleAnimation(ArchiveDrawerTranslate.Y, DrawerPanel.Height + 24, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        slide.Completed += (_, _) => HideOverlay();
        var fade = new DoubleAnimation(ArchiveScrim.Opacity, 0, TimeSpan.FromMilliseconds(180));
        ArchiveDrawerTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        ArchiveScrim.BeginAnimation(OpacityProperty, fade);
    }

    private void HideOverlay()
    {
        if (IsOpen) return;
        ArchiveOverlay.Visibility = Visibility.Collapsed;
        ArchiveItemsControl.Items.Clear();
    }

    public bool HandleEscape()
    {
        if (!IsOpen) return false;
        if (ClearArchivePanel.Visibility == Visibility.Visible)
            DismissClearPrompt();
        else
            Close();
        return true;
    }

    private void ArchiveScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => Close();
    private void CloseArchiveButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ClearArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        int count = _archive.Count;
        if (!IsOpen || count == 0) return;
        ClearArchivePrompt.Text = L.Format("Str_Archive_ClearPrompt", count);
        ClearArchivePanel.Visibility = Visibility.Visible;
        ArchiveSearchPanel.Visibility = Visibility.Collapsed;
        ClearArchiveButton.IsEnabled = false;
        CancelClearButton.Focus();
    }

    public void DismissClearPrompt()
    {
        if (ClearArchivePanel.Visibility != Visibility.Visible) return;
        ClearArchivePanel.Visibility = Visibility.Collapsed;
        ArchiveSearchPanel.Visibility = Visibility.Visible;
        ClearArchiveButton.IsEnabled = _store.GetCounts().ArchivedCount > 0;
    }

    private void CancelClearButton_Click(object sender, RoutedEventArgs e) => DismissClearPrompt();

    private void ConfirmClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (ClearArchivePanel.Visibility != Visibility.Visible) return;
        DismissClearPrompt();
        _store.ClearArchivedIfUnchanged(_archiveRevision);
        Refresh();
    }

    private void ArchiveSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ArchiveSearchPlaceholder.Visibility = string.IsNullOrEmpty(ArchiveSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!IsOpen) return;

        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void RebuildArchiveList(bool resetPage)
    {
        string query = ArchiveSearchBox.Text.Trim();
        _matches = _archive;
        if (query.Length > 0)
        {
            bool Matches(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            _matches = _archive.Where(t =>
                Matches(t.Name) || Matches(t.Repo) || Matches(_repoNames.GetValueOrDefault(t.Repo)) ||
                Matches(t.Kind) || Matches(_tagLabels.GetValueOrDefault(t.Kind)) || Matches(t.Url) ||
                Matches(t.Detail) || Matches(t.Source)).ToList();
        }

        if (resetPage)
        {
            _visibleLimit = PageSize;
            ArchiveScrollViewer.ScrollToTop();
        }

        ArchiveItemsControl.Items.Clear();
        AppendVisibleCards();
        ArchiveEmptyText.Text = query.Length == 0 ? L.Get("Str_Archive_Empty") : L.Get("Str_Archive_NoMatches");
        ArchiveEmptyText.Visibility = _matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsOpen || _searchDelay.IsEnabled) return;
        _visibleLimit += PageSize;
        AppendVisibleCards();
    }

    private void AppendVisibleCards()
    {
        int end = Math.Min(_visibleLimit, _matches.Count);
        for (int i = ArchiveItemsControl.Items.Count; i < end; i++)
        {
            ArchiveItemsControl.Items.Add(BuildArchiveStripCard(_matches[i]));
        }
        ShowMoreButton.Visibility = end < _matches.Count ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildArchiveStripCard(TaskItem item)
    {
        var theme = _repoStore.ResolveTheme(item.Repo);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = FreezeBrush("#F6F0E4"),
            BorderBrush = FreezeBrush("#E6DAC7"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 8, 7),
            Margin = new Thickness(0, 0, 0, 6)
        };

        if (!string.IsNullOrWhiteSpace(item.Detail))
        {
            card.ToolTip = item.Detail;
        }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Top-left: [Repo] Task name
        var topLeft = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 8, 2) };
        var repoPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = theme.CreateBadgeBgBrush(),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = WpfVerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = theme.DisplayName,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = theme.CreateTextBrush()
            }
        };
        DockPanel.SetDock(repoPill, Dock.Left);
        topLeft.Children.Add(repoPill);

        var tagStyle = _tagStore.ResolveVisualStyle(item.Kind);
        if (tagStyle is not null)
        {
            var tagPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = tagStyle.CreateBadgeBackgroundBrush(),
                BorderBrush = tagStyle.CreateBadgeBorderBrush(),
                BorderThickness = new Thickness(0.9),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = WpfVerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = tagStyle.Label,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = tagStyle.CreateBadgeForegroundBrush()
                }
            };
            DockPanel.SetDock(tagPill, Dock.Left);
            topLeft.Children.Add(tagPill);
        }

        topLeft.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = FreezeBrush("#3B312B"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = WpfVerticalAlignment.Center
        });
        Grid.SetRow(topLeft, 0);
        Grid.SetColumn(topLeft, 0);
        grid.Children.Add(topLeft);

        // Bottom-left: duration · source · completed time (+ detail snippet)
        var completedLocal = (item.CompletedAt ?? item.UpdatedAt).ToLocalTime();
        var metaParts = new List<string>
        {
            TaskItem.FormatDuration(item.GetDuration()),
            string.IsNullOrWhiteSpace(item.Source) ? "manual" : item.Source,
            completedLocal.Date == DateTime.Today ? completedLocal.ToString("HH:mm") : completedLocal.ToString("MM-dd HH:mm")
        };
        if (!string.IsNullOrWhiteSpace(item.Detail))
        {
            metaParts.Add(item.Detail.Replace('\r', ' ').Replace('\n', ' '));
        }

        var metaLine = new TextBlock
        {
            Text = string.Join(" · ", metaParts),
            FontSize = 10.5,
            Foreground = FreezeBrush("#87796B"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 8, 0)
        };
        Grid.SetRow(metaLine, 1);
        Grid.SetColumn(metaLine, 0);
        grid.Children.Add(metaLine);

        // Right: status badge + single-item delete button
        var rightStack = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            VerticalAlignment = WpfVerticalAlignment.Center
        };

        (string statusText, string statusBg, string? statusBorder, string statusFg) = item.Status switch
        {
            BubbleTaskStatus.Done => (L.Get("Str_Archive_StatusDone"), "#E5EFE3", "#C4D8C1", "#486846"),
            BubbleTaskStatus.Failed => (L.Get("Str_Archive_StatusFailed"), "#F3E2DE", null, "#8F4437"),
            _ => (L.Get("Str_Archive_StatusCancelled"), "#EAE2D6", null, "#7A6D60")
        };

        if (TaskKindNormalizer.TryGetSafeHttpUrl(item.Url, out var archivedUrl))
        {
            var openUrlBtn = new WpfButton
            {
                Content = "↗",
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 4, 0),
                Background = tagStyle is not null ? tagStyle.CreateBadgeBackgroundBrush() : FreezeBrush("#EFE7D9"),
                BorderBrush = tagStyle is not null ? tagStyle.CreateBadgeBorderBrush() : FreezeBrush("#DCD0BC"),
                BorderThickness = new Thickness(0.8),
                Foreground = tagStyle is not null ? tagStyle.CreateBadgeForegroundBrush() : FreezeBrush("#6D5F52"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = L.Format("Str_Archive_OpenLinkTooltip", archivedUrl)
            };
            openUrlBtn.Template = BuildRoundedButtonTemplate(6);
            openUrlBtn.Click += (_, _) => OpenSafeUrlInBrowser(archivedUrl);
            rightStack.Children.Add(openUrlBtn);
        }

        rightStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = FreezeBrush(statusBg),
            BorderBrush = statusBorder is not null ? FreezeBrush(statusBorder) : WpfBrushes.Transparent,
            BorderThickness = new Thickness(statusBorder is not null ? 0.9 : 0),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = WpfVerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = statusText,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = FreezeBrush(statusFg)
            }
        });

        var deleteBtn = new WpfButton
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Margin = new Thickness(4, 0, 0, 0),
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = FreezeBrush("#87796B"),
            FontSize = 13,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = L.Get("Str_Archive_DeleteTooltip")
        };
        deleteBtn.Template = BuildRoundedButtonTemplate(6);
        long revision = _archiveRevision;
        deleteBtn.Click += (_, _) =>
        {
            if (!_store.DeleteArchivedTask(item.Id, revision)) Refresh();
        };
        rightStack.Children.Add(deleteBtn);

        Grid.SetRow(rightStack, 0);
        Grid.SetRowSpan(rightStack, 2);
        Grid.SetColumn(rightStack, 1);
        grid.Children.Add(rightStack);

        card.Child = grid;
        return card;
    }
}
