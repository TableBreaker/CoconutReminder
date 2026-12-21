using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CoconutReminder.Controls;
using CoconutReminder.Models;
using CoconutReminder.Services;
using static CoconutReminder.Controls.UiHelpers;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;

namespace CoconutReminder;

public enum SettingsTab { Tags, Repos }

public partial class MainWindow : Window
{
    private readonly TaskStore _store;
    private readonly TagStore _tagStore;
    private readonly RepoStore _repoStore;
    private readonly PersistenceService _persistence;
    private readonly WindowStateData _windowState;
    private readonly DispatcherTimer _saveStateDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private Dictionary<string, string> _activeProjects = new();
    private string _selectedRepo;
    private bool _allowRealClose;
    private DpiScale _currentDpiScale = new(1.0, 1.0);
    private ScreenRect? _pendingInitialPhysicalBounds;

    public event Action? TopmostChangedByUi;
    public event Action? ExitRequested;

    public MainWindow(TaskStore store, TagStore tagStore, RepoStore repoStore, PersistenceService persistence,
        WindowStateData windowState, int port, bool apiOnline, string? apiError = null)
    {
        InitializeComponent();
        _store = store;
        _tagStore = tagStore;
        _repoStore = repoStore;
        _persistence = persistence;
        _windowState = windowState;
        _selectedRepo = string.IsNullOrWhiteSpace(windowState.SelectedRepo) ? "all" : windowState.SelectedRepo;
        if (!apiOnline)
        {
            ApiErrorBadge.Visibility = Visibility.Visible;
            ApiErrorBadge.ToolTip = $"端口 {port} 启动失败。右键托盘图标查看解决方法。\n{apiError}";
        }

        Board.Initialize(store, tagStore, repoStore);
        Board.AddRequested += OpenTaskEditor;
        Board.DragRequested += DragWindow;
        History.Initialize(store, tagStore, repoStore);
        SettingsOverlay.Initialize(tagStore, repoStore, persistence.Paths.DataDirectory);
        TaskEditor.Submitted += request => _store.UpsertTask(request);

        RestoreWindowBounds();
        ApplyTopmostVisual(windowState.Topmost);
        Topmost = windowState.Topmost;
        _saveStateDebounceTimer.Tick += (_, _) =>
        {
            _saveStateDebounceTimer.Stop();
            PersistWindowState();
        };
        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        SizeChanged += (_, _) => { UpdateRoundedClip(); ScheduleWindowStateSave(); };
        LocationChanged += (_, _) => ScheduleWindowStateSave();
        StateChanged += (_, _) => UpdateWindowChrome();
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            _allowRealClose = true;
            _saveStateDebounceTimer.Stop();
            Board.Stop();
            History.Close();
            _store.TaskAdded -= OnAdded;
            _store.TaskUpdated -= OnUpdated;
            _store.TaskCompleted -= OnCompleted;
            _store.TaskRemoved -= OnRemoved;
            _store.ArchiveCleared -= OnCleared;
            _tagStore.TagsChanged -= OnTagsChanged;
            _repoStore.ReposChanged -= OnReposChanged;
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        _store.TaskAdded += OnAdded;
        _store.TaskUpdated += OnUpdated;
        _store.TaskCompleted += OnCompleted;
        _store.TaskRemoved += OnRemoved;
        _store.ArchiveCleared += OnCleared;
        _tagStore.TagsChanged += OnTagsChanged;
        _repoStore.ReposChanged += OnReposChanged;
    }

    // Store notifications can arrive from Kestrel, the watchdog, or the UI.
    private void OnUi(Action work) => Dispatcher.BeginInvoke(() =>
    {
        if (!_allowRealClose) work();
    });

    private void OnAdded(TaskItem item) => OnUi(() =>
    {
        // Concurrent API calls can publish events out of order after releasing the store lock.
        if (_store.GetActiveById(item.Id) is { } active) Board.Upsert(active);
        RefreshFiltersAndArchive();
    });

    private void OnUpdated(TaskItem item) => OnUi(() =>
    {
        var active = _store.GetActiveById(item.Id);
        if (active is null)
        {
            if (History.IsOpen) History.Refresh();
            return;
        }
        Board.Upsert(active);
        if (!_activeProjects.TryGetValue(active.Id, out var repo) || repo != active.Repo)
            RebuildFilterPills();
    });

    private void OnCompleted(TaskTransitionEventArgs args) => OnUi(() =>
    {
        if (_store.GetActiveById(args.Task.Id) is { } active) Board.Upsert(active);
        else Board.Complete(args);
        RefreshFiltersAndArchive();
        if (IsVisible && WindowState != WindowState.Minimized) PulseArchiveTriggerBar();
    });

    private void OnRemoved(string id) => OnUi(() =>
    {
        if (_store.GetActiveById(id) is { } active) Board.Upsert(active);
        else Board.Remove(id);
        RefreshFiltersAndArchive();
    });

    private void OnCleared(int count) => OnUi(RefreshArchive);

    private void OnTagsChanged() => OnUi(() =>
    {
        Board.RefreshStyles();
        if (History.IsOpen) History.Refresh();
        if (TaskEditor.IsOpen) TaskEditor.RefreshTags(_tagStore.GetTags());
        SettingsOverlay.RefreshTags();
    });

    private void OnReposChanged() => OnUi(() =>
    {
        Board.RefreshStyles();
        RebuildFilterPills();
        if (History.IsOpen) History.Refresh();
        if (TaskEditor.IsOpen) TaskEditor.RefreshProjects(GetProjectChoices());
        SettingsOverlay.RefreshRepos();
    });

    private void RefreshFiltersAndArchive()
    {
        RebuildFilterPills();
        RefreshArchive();
    }

    private void RefreshArchive()
    {
        ArchiveTriggerText.Text = $"⌃ 已归档 ({_store.GetCounts().ArchivedCount})";
        History.Refresh();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _currentDpiScale = VisualTreeHelper.GetDpi(this);
        UpdateRoundedClip();
        RefreshFiltersAndArchive();
        Board.Sync(_selectedRepo);
        PersistWindowState();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WindowBoundsHelper.ConstrainMaximizedBounds);
        ShowInTaskbar = false;
        WindowBoundsHelper.ApplyToolWindowStyle(hwnd);

        if (_pendingInitialPhysicalBounds is ScreenRect physBounds)
        {
            WindowBoundsHelper.ApplyWindowPhysicalBounds(hwnd, physBounds);
            _pendingInitialPhysicalBounds = null;
        }

        _currentDpiScale = VisualTreeHelper.GetDpi(this);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _currentDpiScale = newDpi;
        UpdateRoundedClip();
        ScheduleWindowStateSave();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        if (SettingsOverlay.IsOpen) SettingsOverlay.Close();
        else if (TaskEditor.IsOpen) TaskEditor.Close();
        else if (!History.HandleEscape()) return;
        e.Handled = true;
    }

    private IEnumerable<string> GetProjectChoices() =>
        _repoStore.GetRepos().Select(r => r.Key).Concat(_store.GetTasks().Select(t => t.Repo));

    private void OpenTaskEditor()
    {
        Board.ClearHoverState();
        History.Close();
        SettingsOverlay.Close();
        TaskEditor.Open(_selectedRepo, GetProjectChoices(), _tagStore.GetTags());
    }

    public void OpenSettingsModal(SettingsTab? initialTab = null)
    {
        Board.ClearHoverState();
        History.Close();
        TaskEditor.Close();
        SettingsOverlay.Open(initialTab);
    }

    private void ArchiveTriggerBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        Board.ClearHoverState();
        History.Open();
    }

    private void RebuildFilterPills()
    {
        var filters = ProjectFilters.Build(_repoStore.GetPinnedRepos(), _store.GetTasks("active"), _selectedRepo);
        _activeProjects = filters.ProjectsByTask;
        if (filters.Selection != _selectedRepo)
        {
            _windowState.SelectedRepo = _selectedRepo = filters.Selection;
            Board.Sync(_selectedRepo);
            ScheduleWindowStateSave();
        }

        FilterPillsPanel.Children.Clear();
        FilterBar.Visibility = filters.Keys.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (filters.Keys.Count == 0) return;
        FilterPillsPanel.Children.Add(CreateFilterPill("all", $"全部 ({_activeProjects.Count})", _selectedRepo == "all", "#4A3F37"));
        foreach (var repo in filters.Keys)
        {
            var theme = _repoStore.ResolveTheme(repo);
            int count = filters.Counts[repo];
            string label = count > 0 ? $"{theme.DisplayName} ({count})" : theme.DisplayName;
            FilterPillsPanel.Children.Add(CreateFilterPill(repo, label,
                _selectedRepo.Equals(repo, StringComparison.OrdinalIgnoreCase), theme.AccentHex));
        }
    }

    private WpfButton CreateFilterPill(string repoKey, string label, bool isSelected, string accentHex)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = WpfVerticalAlignment.Center };

        if (repoKey != "all")
        {
            panel.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = FreezeBrush(accentHex),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = WpfVerticalAlignment.Center
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = isSelected
                ? FreezeBrush("#FAF5EC")
                : FreezeBrush("#6D5F52"),
            VerticalAlignment = WpfVerticalAlignment.Center
        });

        var btn = new WpfButton
        {
            Content = panel,
            Tag = repoKey,
            Margin = new Thickness(0, 0, 4, 4),
            Padding = new Thickness(7, 3.5, 7, 3.5),
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1),
            Background = isSelected
                ? FreezeBrush("#4A3F37")
                : FreezeBrush("#F0E8DA"),
            BorderBrush = isSelected
                ? FreezeBrush("#4A3F37")
                : FreezeBrush("#E3D7C4")
        };

        btn.Template = BuildRoundedButtonTemplate(11);
        btn.Click += (_, _) =>
        {
            _selectedRepo = repoKey;
            _windowState.SelectedRepo = repoKey;
            Board.ClearHoverState();
            Board.Sync(_selectedRepo);
            RebuildFilterPills();
            ScheduleWindowStateSave();
        };

        return btn;
    }

    private void PulseArchiveTriggerBar()
    {
        var anim = new ColorAnimation
        {
            From = (WpfColor)WpfColorConverter.ConvertFromString("#E5EFE3"),
            To = (WpfColor)WpfColorConverter.ConvertFromString("#F1E9DA"),
            Duration = TimeSpan.FromMilliseconds(700)
        };
        var brush = new SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString("#F1E9DA"));
        ArchiveTriggerBar.Background = brush;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    public void ToggleFromTray()
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            RestoreAndActivate();
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (WindowBoundsHelper.IsWindowOccluded(hwnd))
        {
            RestoreAndActivate();
            return;
        }

        HideToTray();
    }

    public void RestoreAndActivate()
    {
        ShowInTaskbar = false;

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        WindowBoundsHelper.ApplyToolWindowStyle(hwnd);

        // Briefly toggle Topmost if not already topmost so Windows brings it cleanly to front
        if (!Topmost)
        {
            Topmost = true;
            Topmost = false;
        }

        WindowBoundsHelper.TrySetForeground(hwnd);
        Activate();
        Focus();
    }

    public void HideToTray()
    {
        Board.ClearHoverState();
        History.Close();
        Board.SavePositions();
        PersistWindowState();
        Hide();
    }

    public void SetTopmost(bool topmost)
    {
        Topmost = topmost;
        _windowState.Topmost = topmost;
        ApplyTopmostVisual(topmost);
        PersistWindowState();
    }

    public void PersistAllStateBeforeExit()
    {
        Board.SavePositions();
        PersistWindowState();
    }

    public void AllowRealCloseAndClose()
    {
        _allowRealClose = true;
        Board.Stop();
        Close();
    }

    private void RestoreWindowBounds()
    {
        var clamped = WindowBoundsHelper.ClampToCurrentMonitors(_windowState);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = clamped.DipBounds.Left;
        Top = clamped.DipBounds.Top;
        Width = clamped.DipBounds.Width;
        Height = clamped.DipBounds.Height;
        _pendingInitialPhysicalBounds = clamped.PhysicalBounds;
    }

    private void UpdateRoundedClip()
    {
        if (ClippedContentGrid.ActualWidth > 0 && ClippedContentGrid.ActualHeight > 0)
        {
            ClippedContentGrid.Clip = new RectangleGeometry(
                new Rect(0, 0, ClippedContentGrid.ActualWidth, ClippedContentGrid.ActualHeight),
                WindowState == WindowState.Maximized ? 0 : 19,
                WindowState == WindowState.Maximized ? 0 : 19);
        }
    }

    private void ApplyTopmostVisual(bool topmost)
    {
        if (topmost)
        {
            TopmostButton.Background = FreezeBrush("#EDE3D2");
            TopmostButton.BorderBrush = FreezeBrush("#D8C9B2");
            TopmostButton.Foreground = FreezeBrush("#6E5945");
            TopmostButton.ToolTip = "已置顶（点击取消）";
        }
        else
        {
            TopmostButton.Background = WpfBrushes.Transparent;
            TopmostButton.BorderBrush = WpfBrushes.Transparent;
            TopmostButton.Foreground = FreezeBrush("#87796B");
            TopmostButton.ToolTip = "窗口置顶";
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || HeaderActions.IsMouseOver) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else DragWindow();
    }

    private void AppTitle_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Leave all six actions at their normal hit size, even when showing the offline badge.
        AppTitle.Text = e.NewSize.Width switch { < 57 => "", < 116 => "Coconut", _ => "CoconutReminder" };
    }

    private void DragWindow()
    {
        if (WindowState == WindowState.Normal && Mouse.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void AddTaskButton_Click(object sender, RoutedEventArgs e) => OpenTaskEditor();
    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettingsModal();
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void ExitButton_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Normal)
        {
            PersistWindowState();
            WindowState = WindowState.Maximized;
        }
        else WindowState = WindowState.Normal;
    }

    private void UpdateWindowChrome()
    {
        bool maximized = WindowState == WindowState.Maximized;
        string action = maximized ? "还原" : "最大化";
        MaximizeButton.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, action);
        MaximizeIcon.Data = Geometry.Parse(maximized
            ? "M5,5 V2.5 H13.5 V11 H11 M2.5,5 H11 V13.5 H2.5 Z"
            : "M3,3 H13 V13 H3 Z");
        ResizeGrips.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        WindowFrame.Margin = new Thickness(maximized ? 0 : 10);
        BoardBorder.CornerRadius = new CornerRadius(maximized ? 0 : 20);
        BoardShadowBorder.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        UpdateRoundedClip();
    }

    private void TopmostButton_Click(object sender, RoutedEventArgs e)
    {
        SetTopmost(!Topmost);
        TopmostChangedByUi?.Invoke();
    }

    private void MinimizeTrayButton_Click(object sender, RoutedEventArgs e)
    {
        HideToTray();
    }

    private void ResizeLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double newWidth = Math.Max(MinWidth, Width - e.HorizontalChange);
        double delta = Width - newWidth;
        Left += delta;
        Width = newWidth;
    }

    private void ResizeRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Width = Math.Max(MinWidth, Width + e.HorizontalChange);
    }

    private void ResizeTop_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double newHeight = Math.Max(MinHeight, Height - e.VerticalChange);
        double delta = Height - newHeight;
        Top += delta;
        Height = newHeight;
    }

    private void ResizeBottom_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Height = Math.Max(MinHeight, Height + e.VerticalChange);
    }

    private void ResizeTopLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ResizeLeft_DragDelta(sender, e);
        ResizeTop_DragDelta(sender, e);
    }

    private void ResizeTopRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ResizeRight_DragDelta(sender, e);
        ResizeTop_DragDelta(sender, e);
    }

    private void ResizeBottomLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ResizeLeft_DragDelta(sender, e);
        ResizeBottom_DragDelta(sender, e);
    }

    private void ResizeBottomRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ResizeRight_DragDelta(sender, e);
        ResizeBottom_DragDelta(sender, e);
    }

    private void ScheduleWindowStateSave()
    {
        if (!IsLoaded)
        {
            return;
        }

        _saveStateDebounceTimer.Stop();
        _saveStateDebounceTimer.Start();
    }

    private void PersistWindowState()
    {
        if (WindowState == WindowState.Normal && double.IsFinite(Left) && double.IsFinite(Top))
        {
            _windowState.Left = Math.Round(Left, 1);
            _windowState.Top = Math.Round(Top, 1);
            _windowState.Width = Math.Round(Width, 1);
            _windowState.Height = Math.Round(Height, 1);

            var hwnd = new WindowInteropHelper(this).Handle;
            if (WindowBoundsHelper.TryGetWindowPhysicalRect(hwnd, out var physRect))
            {
                _windowState.PhysicalLeft = physRect.Left;
                _windowState.PhysicalTop = physRect.Top;
            }

            if (IsLoaded)
            {
                _currentDpiScale = VisualTreeHelper.GetDpi(this);
            }

            _windowState.SavedDpiScaleX = Math.Round(_currentDpiScale.DpiScaleX, 4);
            _windowState.SavedDpiScaleY = Math.Round(_currentDpiScale.DpiScaleY, 4);
        }

        _windowState.Topmost = Topmost;
        _windowState.SelectedRepo = _selectedRepo;
        _persistence.SaveWindowState(_windowState);
    }
}
