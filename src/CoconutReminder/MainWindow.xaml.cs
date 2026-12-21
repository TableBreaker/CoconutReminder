using System.ComponentModel;
using System.Diagnostics;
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
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfKey = System.Windows.Input.Key;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPanel = System.Windows.Controls.Panel;
using WpfPoint = System.Windows.Point;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;

namespace CoconutReminder;

public enum SettingsTab
{
    Tags,
    Repos
}

public partial class MainWindow : Window
{
    private readonly TaskStore _store;
    private readonly TagStore _tagStore;
    private readonly RepoStore _repoStore;
    private readonly PersistenceService _persistence;
    private readonly WindowStateData _windowState;
    private readonly int _port;
    private readonly BubblePhysicsEngine _physics = new();
    private readonly DispatcherTimer _hoverCloseTimer;
    private readonly DispatcherTimer _saveStateDebounceTimer;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();

    private bool _isRenderingHooked;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private double _lastFrameSeconds;
    private long _lastHoverElapsedUnixSec = long.MinValue;
    private string _lastHoverElapsedText = string.Empty;
    private double _lastDragMoveSeconds;
    private string _selectedRepo = "all";
    private bool _isArchiveOpen;
    private bool _allowRealClose;
    private DpiScale _currentDpiScale = new(1.0, 1.0);
    private ScreenRect? _pendingInitialPhysicalBounds;

    private string? _hoveredTaskId;
    private string? _hoveredSafeUrl;
    private bool _isPointerInHoverCard;
    private BubblePhysicsBody? _draggingBody;
    private WpfPoint _dragOffset;
    private bool _hasMovedWhileDragging;

    private SettingsTab _activeSettingsTab = SettingsTab.Tags;

    private string? _editingTagKey;
    private bool _isUpdatingTagForm;
    private bool _tagKeyManuallyEdited;

    private string? _editingRepoKey;
    private bool _isUpdatingRepoForm;
    private bool _repoDisplayManuallyEdited;

    public event Action? TopmostChangedByUi;

    public MainWindow(
        TaskStore store,
        TagStore tagStore,
        RepoStore repoStore,
        PersistenceService persistence,
        WindowStateData windowState,
        int port,
        bool apiOnline,
        string? apiError = null)
    {
        InitializeComponent();

        _store = store;
        _tagStore = tagStore;
        _repoStore = repoStore;
        _persistence = persistence;
        _windowState = windowState;
        _port = port;
        _selectedRepo = string.IsNullOrWhiteSpace(windowState.SelectedRepo) ? "all" : windowState.SelectedRepo;

        _hoverCloseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(170)
        };
        _hoverCloseTimer.Tick += (_, _) =>
        {
            _hoverCloseTimer.Stop();
            if (!_isPointerInHoverCard)
            {
                ClearHoverState();
            }
        };

        _saveStateDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _saveStateDebounceTimer.Tick += (_, _) =>
        {
            _saveStateDebounceTimer.Stop();
            PersistWindowState();
        };

        // API status badge
        PortBadgeText.Text = $":{_port}";
        if (apiOnline)
        {
            ApiStatusDot.Fill = FreezeBrush("#7FA17B");
            ApiStatusDot.ToolTip = $"本地 API 运行中：http://127.0.0.1:{_port}";
        }
        else
        {
            ApiStatusDot.Fill = FreezeBrush("#BC6C5E");
            ApiStatusDot.ToolTip = $"本地 API 启动失败：{apiError ?? "端口可能被占用"}";
        }

        // Restore saved window bounds & Topmost
        RestoreWindowBounds();
        ApplyTopmostVisual(_windowState.Topmost);
        Topmost = _windowState.Topmost;

        // Wire store events
        _store.TaskAdded += item => Dispatcher.BeginInvoke(() => OnStoreTaskAdded(item));
        _store.TaskUpdated += item => Dispatcher.BeginInvoke(() => OnStoreTaskUpdated(item));
        _store.TaskCompleted += args => Dispatcher.BeginInvoke(() => OnStoreTaskCompleted(args));
        _store.TaskRemoved += id => Dispatcher.BeginInvoke(() => OnStoreTaskRemoved(id));
        _store.ArchiveCleared += _ => Dispatcher.BeginInvoke(RefreshChromeAndArchive);
        _tagStore.TagsChanged += () => Dispatcher.BeginInvoke(OnTagStoreChanged);
        _repoStore.ReposChanged += () => Dispatcher.BeginInvoke(OnRepoStoreChanged);

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        SizeChanged += MainWindow_SizeChanged;
        LocationChanged += (_, _) => ScheduleWindowStateSave();
        StateChanged += (_, _) => EnsurePhysicsTimerState();
        IsVisibleChanged += (_, _) => EnsurePhysicsTimerState();
        Closing += MainWindow_Closing;
        Closed += (_, _) => DetachRenderingLoop();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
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
        UpdateArchiveDrawerHeight();
        _physics.ResnapAllPositions(newDpi.DpiScaleX, newDpi.DpiScaleY);

        if (_hoveredTaskId is not null && HoverCard.Visibility == Visibility.Visible)
        {
            var body = _physics.Find(_hoveredTaskId);
            if (body is not null)
            {
                ShowHoverCardForBody(body);
            }
        }

        InvalidateVisual();
        ScheduleWindowStateSave();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _currentDpiScale = VisualTreeHelper.GetDpi(this);
        UpdateRoundedClip();
        RefreshAddTaskTagCombo();
        RefreshAddTaskRepoCombo();
        SyncVisibleBubblesFromStore();
        RefreshChromeAndArchive();
        EnsurePhysicsTimerState();
        PersistWindowState();
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateRoundedClip();
        UpdateArchiveDrawerHeight();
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
        if (e.Key == WpfKey.Escape)
        {
            if (SettingsOverlay.Visibility == Visibility.Visible)
            {
                CloseSettingsModal();
                e.Handled = true;
            }
            else if (AddTaskOverlay.Visibility == Visibility.Visible)
            {
                CloseAddTaskModal();
                e.Handled = true;
            }
            else if (_isArchiveOpen)
            {
                CloseArchiveDrawer();
                e.Handled = true;
            }
        }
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
        EnsurePhysicsTimerState();
    }

    public void HideToTray()
    {
        ClearHoverState();
        SaveBubblePositionsToStore(persist: true);
        PersistWindowState();
        Hide();
        EnsurePhysicsTimerState();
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
        SaveBubblePositionsToStore(persist: true);
        PersistWindowState();
    }

    public void AllowRealCloseAndClose()
    {
        _allowRealClose = true;
        DetachRenderingLoop();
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
                19,
                19);
        }
    }

    private void UpdateArchiveDrawerHeight()
    {
        double boardHeight = ClippedContentGrid.ActualHeight > 0 ? ClippedContentGrid.ActualHeight : ActualHeight - 20;
        ArchiveDrawer.Height = Math.Clamp(boardHeight * 0.68, 280, Math.Max(300, boardHeight - 70));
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

    #region Store Event Handlers & Bubble Sync

    private void SyncVisibleBubblesFromStore()
    {
        var activeTasks = _store.GetTasks("active", _selectedRepo == "all" ? null : _selectedRepo);
        var visibleIds = new HashSet<string>(activeTasks.Select(t => t.Id));

        // Remove non-matching non-archiving bubbles
        foreach (var body in _physics.Bodies.ToList())
        {
            if (!body.IsArchiving && !visibleIds.Contains(body.Id))
            {
                if (_hoveredTaskId == body.Id)
                {
                    ClearHoverState();
                }

                BubbleCanvas.Children.Remove(body.Control);
                _physics.RemoveBody(body.Id);
            }
        }

        // Add or refresh matching bubbles
        foreach (var task in activeTasks)
        {
            AddOrUpdateBubbleControl(task);
        }

        UpdateEmptyStateVisibility();
        EnsurePhysicsTimerState();
    }

    private void OnStoreTaskAdded(TaskItem item)
    {
        if (MatchesSelectedRepo(item.Repo))
        {
            AddOrUpdateBubbleControl(item);
        }

        RefreshChromeAndArchive();
        UpdateEmptyStateVisibility();
        EnsurePhysicsTimerState();
    }

    private void OnStoreTaskUpdated(TaskItem item)
    {
        if (item.IsActive)
        {
            if (MatchesSelectedRepo(item.Repo))
            {
                AddOrUpdateBubbleControl(item);
                if (_hoveredTaskId == item.Id)
                {
                    PopulateHoverCard(item);
                }
            }
            else
            {
                var existing = _physics.Find(item.Id);
                if (existing is not null && !existing.IsArchiving)
                {
                    BubbleCanvas.Children.Remove(existing.Control);
                    _physics.RemoveBody(item.Id);
                }
            }
        }

        RefreshChromeAndArchive();
        UpdateEmptyStateVisibility();
        EnsurePhysicsTimerState();
    }

    private void OnStoreTaskCompleted(TaskTransitionEventArgs args)
    {
        if (_hoveredTaskId == args.Task.Id)
        {
            ClearHoverState();
        }

        var existing = _physics.Find(args.Task.Id);
        if (existing is not null && !existing.IsArchiving)
        {
            _physics.BeginArchiveAnimation(args.Task.Id, args.Task.Status);
            EnsurePhysicsTimerState();
        }

        RefreshChromeAndArchive();
        PulseArchiveTriggerBar();
        UpdateEmptyStateVisibility();
    }

    private void OnStoreTaskRemoved(string id)
    {
        if (_hoveredTaskId == id)
        {
            ClearHoverState();
        }

        var existing = _physics.Find(id);
        if (existing is not null)
        {
            BubbleCanvas.Children.Remove(existing.Control);
            _physics.RemoveBody(id);
        }

        RefreshChromeAndArchive();
        UpdateEmptyStateVisibility();
        EnsurePhysicsTimerState();
    }

    private void AddOrUpdateBubbleControl(TaskItem task)
    {
        var existing = _physics.Find(task.Id);
        if (existing is not null)
        {
            existing.Control.BindTask(task);
            _physics.RecalculateTargetDiameters();
            return;
        }

        var control = new BubbleControl(
            kind => _tagStore.ResolveVisualStyle(kind),
            repo => _repoStore.ResolveTheme(repo));
        control.MouseEnter += BubbleControl_MouseEnter;
        control.MouseLeave += BubbleControl_MouseLeave;
        control.MouseLeftButtonDown += BubbleControl_MouseLeftButtonDown;
        control.MouseMove += BubbleControl_MouseMove;
        control.MouseLeftButtonUp += BubbleControl_MouseLeftButtonUp;

        BubbleCanvas.Children.Add(control);
        _physics.AddOrUpdateBody(task, control, BubbleCanvas.ActualWidth, BubbleCanvas.ActualHeight);
    }

    private bool MatchesSelectedRepo(string repo) =>
        _selectedRepo.Equals("all", StringComparison.OrdinalIgnoreCase) ||
        repo.Equals(_selectedRepo, StringComparison.OrdinalIgnoreCase);

    private void OnTagStoreChanged()
    {
        foreach (var body in _physics.Bodies)
        {
            body.Control.RefreshVisual();
        }

        if (_hoveredTaskId is not null && HoverCard.Visibility == Visibility.Visible)
        {
            var latest = _store.GetById(_hoveredTaskId) ?? _physics.Find(_hoveredTaskId)?.Control.TaskData;
            if (latest is not null)
            {
                PopulateHoverCard(latest);
            }
        }

        if (_isArchiveOpen)
        {
            RebuildArchiveList();
        }

        RefreshAddTaskTagCombo();

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            RebuildTagManagerList();
            UpdateSettingsCountBadge();
        }
    }

    private void OnRepoStoreChanged()
    {
        foreach (var body in _physics.Bodies)
        {
            body.Control.RefreshVisual();
        }

        if (_hoveredTaskId is not null && HoverCard.Visibility == Visibility.Visible)
        {
            var latest = _store.GetById(_hoveredTaskId) ?? _physics.Find(_hoveredTaskId)?.Control.TaskData;
            if (latest is not null)
            {
                PopulateHoverCard(latest);
            }
        }

        RebuildFilterPills();

        if (_isArchiveOpen)
        {
            RebuildArchiveList();
        }

        RefreshAddTaskRepoCombo();

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            RebuildRepoManagerList();
            UpdateSettingsCountBadge();
        }
    }

    #endregion

    #region VSync CompositionTarget.Rendering Physics Loop (0% Idle CPU when hidden/empty)

    private void EnsurePhysicsTimerState()
    {
        bool shouldRun = !_allowRealClose &&
                         IsVisible &&
                         WindowState != WindowState.Minimized &&
                         _physics.Bodies.Count > 0;

        if (shouldRun)
        {
            AttachRenderingLoop();
        }
        else
        {
            DetachRenderingLoop();
        }
    }

    private void AttachRenderingLoop()
    {
        if (_isRenderingHooked)
        {
            return;
        }

        _isRenderingHooked = true;
        _lastRenderingTime = TimeSpan.MinValue;
        _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += CompositionTarget_Rendering;
    }

    private void DetachRenderingLoop()
    {
        if (!_isRenderingHooked)
        {
            return;
        }

        _isRenderingHooked = false;
        CompositionTarget.Rendering -= CompositionTarget_Rendering;
    }

    private void CompositionTarget_Rendering(object? sender, EventArgs e)
    {
        if (!_isRenderingHooked)
        {
            return;
        }

        // Deduplicate multiple callbacks issued for the exact same WPF composition frame
        if (e is RenderingEventArgs renderingArgs)
        {
            if (renderingArgs.RenderingTime == _lastRenderingTime)
            {
                return;
            }
            _lastRenderingTime = renderingArgs.RenderingTime;
        }

        double nowSec = _frameClock.Elapsed.TotalSeconds;
        double rawDt = nowSec - _lastFrameSeconds;
        if (rawDt <= BubblePhysicsEngine.MinStepDtSeconds)
        {
            return;
        }

        _lastFrameSeconds = nowSec;
        double dt = Math.Min(rawDt, BubblePhysicsEngine.MaxStepDtSeconds);

        var nowUtc = DateTimeOffset.UtcNow;
        var finished = _physics.Step(
            dt,
            BubbleCanvas.ActualWidth,
            BubbleCanvas.ActualHeight,
            nowUtc,
            _currentDpiScale.DpiScaleX,
            _currentDpiScale.DpiScaleY);

        if (finished.Count > 0)
        {
            for (int i = 0; i < finished.Count; i++)
            {
                BubbleCanvas.Children.Remove(finished[i].Control);
            }
        }

        // Throttle hover card elapsed text updates to 1Hz
        if (_hoveredTaskId is not null && HoverCard.Visibility == Visibility.Visible)
        {
            long currentSec = nowUtc.ToUnixTimeSeconds();
            if (currentSec != _lastHoverElapsedUnixSec)
            {
                _lastHoverElapsedUnixSec = currentSec;
                var hovered = _physics.Find(_hoveredTaskId);
                if (hovered is not null)
                {
                    var elapsedText = TaskItem.FormatDuration(hovered.Control.TaskData.GetDuration(nowUtc));
                    if (!string.Equals(_lastHoverElapsedText, elapsedText, StringComparison.Ordinal))
                    {
                        _lastHoverElapsedText = elapsedText;
                        HoverElapsedText.Text = elapsedText;
                    }
                }
            }
        }

        if (finished.Count > 0)
        {
            UpdateEmptyStateVisibility();
            EnsurePhysicsTimerState();
        }
    }

    private void BubbleCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Width > 40 && e.PreviousSize.Height > 40 &&
            e.NewSize.Width > 40 && e.NewSize.Height > 40)
        {
            double sx = e.NewSize.Width / e.PreviousSize.Width;
            double sy = e.NewSize.Height / e.PreviousSize.Height;
            foreach (var b in _physics.Bodies)
            {
                if (!b.IsArchiving)
                {
                    b.X *= sx;
                    b.Y *= sy;
                }
            }
        }
    }

    private void SaveBubblePositionsToStore(bool persist)
    {
        var positions = _physics.CaptureNormalizedPositions(BubbleCanvas.ActualWidth, BubbleCanvas.ActualHeight);
        if (positions.Count > 0)
        {
            _store.UpdateNormalizedPositions(positions, persist);
        }
    }

    #endregion

    #region Bubble Hover, Popover & Drag Interactions

    private void BubbleControl_MouseEnter(object sender, WpfMouseEventArgs e)
    {
        if (sender is not BubbleControl ctrl || ctrl.IsArchiving || _draggingBody is not null)
        {
            return;
        }

        _hoverCloseTimer.Stop();

        if (_hoveredTaskId is not null && _hoveredTaskId != ctrl.TaskId)
        {
            var prev = _physics.Find(_hoveredTaskId);
            if (prev is not null)
            {
                prev.IsHovered = false;
                WpfPanel.SetZIndex(prev.Control, 0);
            }
        }

        var body = _physics.Find(ctrl.TaskId);
        if (body is null || body.IsArchiving)
        {
            return;
        }

        _hoveredTaskId = ctrl.TaskId;
        body.IsHovered = true;
        WpfPanel.SetZIndex(ctrl, 10);
        ShowHoverCardForBody(body);
    }

    private void BubbleControl_MouseLeave(object sender, WpfMouseEventArgs e)
    {
        if (_draggingBody is not null)
        {
            return;
        }

        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void HoverCard_MouseEnter(object sender, WpfMouseEventArgs e)
    {
        _isPointerInHoverCard = true;
        _hoverCloseTimer.Stop();
    }

    private void HoverCard_MouseLeave(object sender, WpfMouseEventArgs e)
    {
        _isPointerInHoverCard = false;
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void ShowHoverCardForBody(BubblePhysicsBody body)
    {
        var latest = _store.GetById(body.Id) ?? body.Control.TaskData;
        PopulateHoverCard(latest);

        HoverCard.Visibility = Visibility.Visible;
        HoverCard.Measure(new System.Windows.Size(HoverCard.Width, 300));
        double cardW = HoverCard.Width;
        double cardH = Math.Max(120, HoverCard.DesiredSize.Height);
        double canvasW = BubbleCanvas.ActualWidth;
        double canvasH = BubbleCanvas.ActualHeight;

        double left = Math.Clamp(body.X - cardW / 2.0, 10, Math.Max(10, canvasW - cardW - 10));
        double radius = body.CurrentDiameter * 0.5;
        double gap = 10;

        double top;
        if (body.Y + radius + gap + cardH <= canvasH - 6)
        {
            top = body.Y + radius + gap;
        }
        else if (body.Y - radius - gap - cardH >= 6)
        {
            top = body.Y - radius - gap - cardH;
        }
        else
        {
            top = Math.Clamp(body.Y - cardH / 2.0, 8, Math.Max(8, canvasH - cardH - 8));
        }

        double sx = _currentDpiScale.DpiScaleX > 0 ? _currentDpiScale.DpiScaleX : 1.0;
        double sy = _currentDpiScale.DpiScaleY > 0 ? _currentDpiScale.DpiScaleY : 1.0;
        Canvas.SetLeft(HoverCard, Math.Round(left * sx) / sx);
        Canvas.SetTop(HoverCard, Math.Round(top * sy) / sy);
    }

    private void PopulateHoverCard(TaskItem item)
    {
        var theme = _repoStore.ResolveTheme(item.Repo);
        HoverRepoBadge.Background = theme.CreateBadgeBgBrush();
        HoverRepoText.Text = theme.DisplayName;
        HoverRepoText.Foreground = theme.CreateTextBrush();

        var tagStyle = _tagStore.ResolveVisualStyle(item.Kind);
        if (tagStyle is not null)
        {
            HoverTagBadge.Background = tagStyle.CreateBadgeBackgroundBrush();
            HoverTagBadge.BorderBrush = tagStyle.CreateBadgeBorderBrush();
            HoverTagText.Text = tagStyle.Label;
            HoverTagText.Foreground = tagStyle.CreateBadgeForegroundBrush();
            HoverTagBadge.Visibility = Visibility.Visible;
        }
        else
        {
            HoverTagBadge.Visibility = Visibility.Collapsed;
        }

        HoverStatusText.Text = item.Progress.HasValue && item.Status == BubbleTaskStatus.Running
            ? $"{item.Status.ToDisplayLabel()} {item.Progress.Value}%"
            : item.Status.ToDisplayLabel();

        var elapsed = TaskItem.FormatDuration(item.GetDuration());
        _lastHoverElapsedUnixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _lastHoverElapsedText = elapsed;
        HoverElapsedText.Text = elapsed;
        HoverTitleText.Text = item.Name;

        if (string.IsNullOrWhiteSpace(item.Detail))
        {
            HoverDetailText.Visibility = Visibility.Collapsed;
        }
        else
        {
            HoverDetailText.Text = item.Detail;
            HoverDetailText.Visibility = Visibility.Visible;
        }

        var metaParts = new List<string>();
        if (tagStyle is not null) metaParts.Add($"标签：{tagStyle.Label}");
        if (!string.IsNullOrWhiteSpace(item.Source)) metaParts.Add($"来源：{item.Source}");
        if (item.Pid is > 0) metaParts.Add($"PID {item.Pid}");
        if (item.TtlSeconds is > 0) metaParts.Add($"TTL {item.TtlSeconds}s");
        HoverMetaText.Text = metaParts.Count > 0 ? string.Join(" · ", metaParts) : $"ID: {item.Id}";

        if (TaskKindNormalizer.TryGetSafeHttpUrl(item.Url, out var safeUrl))
        {
            _hoveredSafeUrl = safeUrl;
            HoverOpenUrlButton.Content = tagStyle is not null
                ? $"↗ 打开 {tagStyle.Label} 链接"
                : "↗ 打开关联链接";
            if (tagStyle is not null)
            {
                HoverOpenUrlButton.Background = tagStyle.CreateBadgeBackgroundBrush();
                HoverOpenUrlButton.BorderBrush = tagStyle.CreateBadgeBorderBrush();
                HoverOpenUrlButton.Foreground = tagStyle.CreateBadgeForegroundBrush();
            }
            else
            {
                HoverOpenUrlButton.Background = FreezeBrush("#F0E8DA");
                HoverOpenUrlButton.BorderBrush = FreezeBrush("#DDD0BC");
                HoverOpenUrlButton.Foreground = FreezeBrush("#5F5144");
            }
            HoverOpenUrlButton.ToolTip = safeUrl;
            HoverOpenUrlButton.Visibility = Visibility.Visible;
        }
        else
        {
            _hoveredSafeUrl = null;
            HoverOpenUrlButton.Visibility = Visibility.Collapsed;
        }
    }

    private void HoverOpenUrlButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSafeUrlInBrowser(_hoveredSafeUrl);
    }

    private static void OpenSafeUrlInBrowser(string? rawUrl)
    {
        if (!TaskKindNormalizer.TryGetSafeHttpUrl(rawUrl, out var safeUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
        }
        catch
        {
            // ignore browser launch failures
        }
    }

    private void ClearHoverState()
    {
        _hoverCloseTimer.Stop();
        _isPointerInHoverCard = false;
        HoverCard.Visibility = Visibility.Collapsed;

        if (_hoveredTaskId is not null)
        {
            var body = _physics.Find(_hoveredTaskId);
            if (body is not null)
            {
                body.IsHovered = false;
                WpfPanel.SetZIndex(body.Control, 0);
            }
            _hoveredTaskId = null;
        }
    }

    private void HoverCompleteButton_Click(object sender, RoutedEventArgs e)
    {
        var id = _hoveredTaskId;
        ClearHoverState();
        if (!string.IsNullOrWhiteSpace(id))
        {
            _store.CompleteTask(id, BubbleTaskStatus.Done);
        }
    }

    private void HoverFailButton_Click(object sender, RoutedEventArgs e)
    {
        var id = _hoveredTaskId;
        ClearHoverState();
        if (!string.IsNullOrWhiteSpace(id))
        {
            _store.CompleteTask(id, BubbleTaskStatus.Failed, "手动标记失败");
        }
    }

    private void BubbleControl_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not BubbleControl ctrl || ctrl.IsArchiving)
        {
            return;
        }

        var body = _physics.Find(ctrl.TaskId);
        if (body is null)
        {
            return;
        }

        e.Handled = true;
        ClearHoverState();
        _draggingBody = body;
        _hasMovedWhileDragging = false;
        _lastDragMoveSeconds = _frameClock.Elapsed.TotalSeconds;
        body.IsDragging = true;
        WpfPanel.SetZIndex(ctrl, 20);

        var pos = e.GetPosition(BubbleCanvas);
        _dragOffset = new WpfPoint(body.X - pos.X, body.Y - pos.Y);
        ctrl.CaptureMouse();
    }

    private void BubbleControl_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_draggingBody is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var pos = e.GetPosition(BubbleCanvas);
        double newX = pos.X + _dragOffset.X;
        double newY = pos.Y + _dragOffset.Y;

        if (double.Hypot(newX - _draggingBody.X, newY - _draggingBody.Y) > 2.0)
        {
            _hasMovedWhileDragging = true;
        }

        double nowSec = _frameClock.Elapsed.TotalSeconds;
        double dragDt = Math.Clamp(nowSec - _lastDragMoveSeconds, 0.004, 0.05);
        _lastDragMoveSeconds = nowSec;

        double instVx = Math.Clamp((newX - _draggingBody.X) / dragDt, -260.0, 260.0);
        double instVy = Math.Clamp((newY - _draggingBody.Y) / dragDt, -260.0, 260.0);
        _draggingBody.Vx = _draggingBody.Vx * 0.45 + instVx * 0.55;
        _draggingBody.Vy = _draggingBody.Vy * 0.45 + instVy * 0.55;
        _draggingBody.X = newX;
        _draggingBody.Y = newY;
        _draggingBody.Control.SetPosition(
            _draggingBody.X,
            _draggingBody.Y,
            _currentDpiScale.DpiScaleX,
            _currentDpiScale.DpiScaleY,
            snapToDevicePixels: false);
    }

    private void BubbleControl_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingBody is null)
        {
            return;
        }

        var body = _draggingBody;
        _draggingBody = null;
        body.IsDragging = false;
        WpfPanel.SetZIndex(body.Control, 0);
        body.Control.ReleaseMouseCapture();

        if (_hasMovedWhileDragging)
        {
            SaveBubblePositionsToStore(persist: true);
        }
        else if (!body.IsArchiving)
        {
            // Short click also shows the hover popover immediately
            _hoveredTaskId = body.Id;
            body.IsHovered = true;
            WpfPanel.SetZIndex(body.Control, 10);
            ShowHoverCardForBody(body);
        }
    }

    #endregion

    #region Dynamic Filter Pills & Chrome Refresh

    private void RefreshChromeAndArchive()
    {
        RebuildFilterPills();

        var (_, archivedCount) = _store.GetCounts();
        ArchiveTriggerText.Text = $"⌃ 已归档 ({archivedCount})";
        ArchiveHeaderTitle.Text = $"已归档 ({archivedCount})";
        ClearArchiveButton.IsEnabled = archivedCount > 0;

        if (_isArchiveOpen)
        {
            RebuildArchiveList();
        }
    }

    private void RebuildFilterPills()
    {
        var allActive = _store.GetTasks("active");
        var countsByRepo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var activeRepoOrder = new List<string>();
        foreach (var task in allActive)
        {
            if (countsByRepo.TryGetValue(task.Repo, out int current))
            {
                countsByRepo[task.Repo] = current + 1;
            }
            else
            {
                countsByRepo[task.Repo] = 1;
                activeRepoOrder.Add(task.Repo);
            }
        }

        // Order: configured pinned repos (in configured order) + unpinned active repos (in first-appearance order)
        var reposToShow = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pinned in _repoStore.GetPinnedRepos())
        {
            if (seen.Add(pinned.Key))
            {
                reposToShow.Add(pinned.Key);
            }
        }

        foreach (var activeRepo in activeRepoOrder)
        {
            if (seen.Add(activeRepo))
            {
                reposToShow.Add(activeRepo);
            }
        }

        bool selectionReset = false;
        if (_selectedRepo != "all" && !seen.Contains(_selectedRepo))
        {
            _selectedRepo = "all";
            _windowState.SelectedRepo = "all";
            selectionReset = true;
        }

        FilterPillsPanel.Children.Clear();
        FilterPillsPanel.Children.Add(CreateFilterPill("all", $"全部 ({allActive.Count})", isSelected: _selectedRepo == "all", accentHex: "#4A3F37"));

        foreach (var repo in reposToShow)
        {
            var theme = _repoStore.ResolveTheme(repo);
            countsByRepo.TryGetValue(repo, out int cnt);
            string label = cnt > 0 ? $"{theme.DisplayName} ({cnt})" : theme.DisplayName;
            FilterPillsPanel.Children.Add(CreateFilterPill(repo, label, isSelected: _selectedRepo.Equals(repo, StringComparison.OrdinalIgnoreCase), accentHex: theme.AccentHex));
        }

        if (selectionReset)
        {
            SyncVisibleBubblesFromStore();
            ScheduleWindowStateSave();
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
            ClearHoverState();
            SyncVisibleBubblesFromStore();
            RebuildFilterPills();
            ScheduleWindowStateSave();
        };

        return btn;
    }

    private void UpdateEmptyStateVisibility()
    {
        bool anyVisible = _physics.Bodies.Any(b => !b.IsArchiving);
        EmptyStatePanel.Visibility = anyVisible ? Visibility.Collapsed : Visibility.Visible;
        if (_selectedRepo == "all")
        {
            EmptyTitleText.Text = "暂无进行中任务";
        }
        else
        {
            var displayName = _repoStore.ResolveTheme(_selectedRepo).DisplayName;
            EmptyTitleText.Text = $"项目 {displayName} 暂无进行中任务";
        }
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

    #endregion

    #region Archive Drawer (Hidden by Default, Compact Strip List)

    private void ArchiveTriggerBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        OpenArchiveDrawer();
    }

    private void OpenArchiveDrawer()
    {
        ClearHoverState();
        UpdateArchiveDrawerHeight();
        RebuildArchiveList();

        _isArchiveOpen = true;
        ArchiveOverlay.Visibility = Visibility.Visible;

        double drawerH = ArchiveDrawer.Height;
        ArchiveDrawerTranslate.Y = drawerH;

        var slide = new DoubleAnimation(drawerH, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220));

        ArchiveDrawerTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        ArchiveScrim.BeginAnimation(OpacityProperty, fade);
    }

    private void CloseArchiveDrawer()
    {
        if (!_isArchiveOpen)
        {
            return;
        }

        _isArchiveOpen = false;
        double drawerH = ArchiveDrawer.Height;

        var slide = new DoubleAnimation(0, drawerH + 24, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        slide.Completed += (_, _) =>
        {
            if (!_isArchiveOpen)
            {
                ArchiveOverlay.Visibility = Visibility.Collapsed;
            }
        };

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
        ArchiveDrawerTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        ArchiveScrim.BeginAnimation(OpacityProperty, fade);
    }

    private void ArchiveScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseArchiveDrawer();
    private void CloseArchiveButton_Click(object sender, RoutedEventArgs e) => CloseArchiveDrawer();

    private void ClearArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        _store.ClearArchived();
        RebuildArchiveList();
    }

    private void ArchiveSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ArchiveSearchPlaceholder.Visibility = string.IsNullOrEmpty(ArchiveSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildArchiveList();
    }

    private void RebuildArchiveList()
    {
        var archived = _store.GetTasks("archived");
        var query = (ArchiveSearchBox.Text ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(query))
        {
            archived = archived.Where(t =>
            {
                var resolvedLabel = _tagStore.ResolveVisualStyle(t.Kind)?.Label;
                var repoDisplay = _repoStore.ResolveTheme(t.Repo).DisplayName;
                return t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       t.Repo.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       repoDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       t.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       (!string.IsNullOrEmpty(resolvedLabel) && resolvedLabel.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                       (t.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (t.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (t.Source?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
            }).ToList();
        }

        ArchiveItemsControl.Items.Clear();
        foreach (var item in archived)
        {
            ArchiveItemsControl.Items.Add(BuildArchiveStripCard(item));
        }

        ArchiveEmptyText.Text = string.IsNullOrEmpty(query) ? "暂无归档任务" : "没有匹配的归档任务";
        ArchiveEmptyText.Visibility = archived.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
            string.IsNullOrWhiteSpace(item.Source) ? "api" : item.Source,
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
            BubbleTaskStatus.Done => ("✓ 完成", "#E5EFE3", "#C4D8C1", "#486846"),
            BubbleTaskStatus.Failed => ("✕ 失败", "#F3E2DE", null, "#8F4437"),
            _ => ("⊘ 已取消", "#EAE2D6", null, "#7A6D60")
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
                ToolTip = $"打开链接：{archivedUrl}"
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
            ToolTip = "删除该条记录"
        };
        deleteBtn.Template = BuildRoundedButtonTemplate(6);
        deleteBtn.Click += (_, _) => _store.DeleteTask(item.Id);
        rightStack.Children.Add(deleteBtn);

        Grid.SetRow(rightStack, 0);
        Grid.SetRowSpan(rightStack, 2);
        Grid.SetColumn(rightStack, 1);
        grid.Children.Add(rightStack);

        card.Child = grid;
        return card;
    }

    #endregion

    #region Manual Add Task Modal

    private void RefreshAddTaskRepoCombo(string? preferredRepo = null)
    {
        var currentText = preferredRepo ?? AddRepoCombo.Text;
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var configured in _repoStore.GetRepos())
        {
            if (seen.Add(configured.Key))
            {
                candidates.Add(configured.Key);
            }
        }

        foreach (var task in _store.GetTasks("all"))
        {
            if (!string.IsNullOrWhiteSpace(task.Repo) && seen.Add(task.Repo))
            {
                candidates.Add(task.Repo);
            }
        }

        AddRepoCombo.Items.Clear();
        foreach (var repoKey in candidates)
        {
            AddRepoCombo.Items.Add(repoKey);
        }

        if (!string.IsNullOrWhiteSpace(currentText))
        {
            AddRepoCombo.Text = currentText;
        }
        else if (candidates.Count > 0)
        {
            AddRepoCombo.Text = candidates[0];
        }
    }

    private void RefreshAddTaskTagCombo(string? preferredKey = null)
    {
        var currentSelected = preferredKey
            ?? (AddTagCombo.SelectedItem as WpfComboBoxItem)?.Tag as string
            ?? TaskKindNormalizer.General;

        AddTagCombo.Items.Clear();

        var noneItem = new WpfComboBoxItem
        {
            Content = "无标签 (general)",
            Tag = TaskKindNormalizer.General
        };
        AddTagCombo.Items.Add(noneItem);

        int selectedIndex = 0;
        var tags = _tagStore.GetTags();
        for (int i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            var style = TagColorHelper.DeriveVisualStyle(tag.Key, tag.Label, tag.Color, tag.HighlightRing);
            var panel = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = WpfVerticalAlignment.Center };
            panel.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = style.CreateAccentBrush(),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = WpfVerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = tag.Label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = FreezeBrush("#3B312B"),
                VerticalAlignment = WpfVerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = $" ({tag.Key})",
                FontSize = 11,
                Foreground = FreezeBrush("#87796B"),
                VerticalAlignment = WpfVerticalAlignment.Center
            });

            var comboItem = new WpfComboBoxItem
            {
                Content = panel,
                Tag = tag.Key
            };
            AddTagCombo.Items.Add(comboItem);

            if (string.Equals(tag.Key, currentSelected, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = i + 1;
            }
        }

        AddTagCombo.SelectedIndex = selectedIndex;
    }

    private void AddTaskButton_Click(object sender, RoutedEventArgs e)
    {
        ClearHoverState();
        CloseSettingsModal();
        RefreshAddTaskRepoCombo(_selectedRepo != "all" ? _selectedRepo : null);

        AddNameBox.Text = string.Empty;
        AddDetailBox.Text = string.Empty;
        AddStatusCombo.SelectedIndex = 0;
        RefreshAddTaskTagCombo(TaskKindNormalizer.General);
        AddUrlBox.Text = string.Empty;
        AddTaskOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => AddNameBox.Focus());
    }

    private void CloseAddTaskModal()
    {
        AddTaskOverlay.Visibility = Visibility.Collapsed;
    }

    private void CancelAddTask_Click(object sender, RoutedEventArgs e) => CloseAddTaskModal();
    private void AddTaskScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseAddTaskModal();

    private void AddNameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == WpfKey.Enter)
        {
            SubmitManualTask();
            e.Handled = true;
        }
    }

    private void ConfirmAddTask_Click(object sender, RoutedEventArgs e) => SubmitManualTask();

    private void SubmitManualTask()
    {
        var name = (AddNameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            AddNameBox.Focus();
            return;
        }

        var repo = string.IsNullOrWhiteSpace(AddRepoCombo.Text) ? "other" : AddRepoCombo.Text.Trim();
        var detail = string.IsNullOrWhiteSpace(AddDetailBox.Text) ? null : AddDetailBox.Text.Trim();
        var status = (AddStatusCombo.SelectedItem as WpfComboBoxItem)?.Tag as string ?? "running";
        var selectedKind = (AddTagCombo.SelectedItem as WpfComboBoxItem)?.Tag as string ?? TaskKindNormalizer.General;
        var url = string.IsNullOrWhiteSpace(AddUrlBox.Text) ? null : AddUrlBox.Text.Trim();

        _store.UpsertTask(new CreateOrUpsertTaskRequest
        {
            Repo = repo,
            Name = name,
            Kind = selectedKind,
            Url = url,
            Detail = detail,
            Status = status,
            Source = "manual"
        });

        CloseAddTaskModal();
    }

    #endregion

    #region Unified Two-Tab Settings Modal (标签 / 项目 + 打开配置目录)

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsModal();
    }

    public void OpenSettingsModal(SettingsTab? initialTab = null)
    {
        ClearHoverState();
        CloseAddTaskModal();
        ResetTagFormToCreateMode();
        ResetRepoFormToCreateMode();
        RebuildTagManagerList();
        RebuildRepoManagerList();
        SwitchSettingsTab(initialTab ?? _activeSettingsTab);
        SettingsOverlay.Visibility = Visibility.Visible;
    }

    private void CloseSettingsModal()
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e) => CloseSettingsModal();
    private void SettingsScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseSettingsModal();

    private void TagsTabButton_Click(object sender, RoutedEventArgs e) => SwitchSettingsTab(SettingsTab.Tags);
    private void ReposTabButton_Click(object sender, RoutedEventArgs e) => SwitchSettingsTab(SettingsTab.Repos);

    private void OpenConfigDirButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _persistence.Paths.EnsureDirectoryExists();
            Process.Start(new ProcessStartInfo("explorer.exe", _persistence.Paths.DataDirectory)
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
        if (_activeSettingsTab == SettingsTab.Tags)
        {
            SettingsCountText.Text = $"{_tagStore.GetTags().Count} 项";
        }
        else
        {
            SettingsCountText.Text = $"{_repoStore.GetRepos().Count} 项";
        }
    }

    #region Tags Tab Logic

    private void ResetTagForm_Click(object sender, RoutedEventArgs e)
    {
        ResetTagFormToCreateMode();
        RebuildTagManagerList();
        TagLabelBox.Focus();
    }

    private void ResetTagFormToCreateMode()
    {
        _editingTagKey = null;
        _tagKeyManuallyEdited = false;
        _isUpdatingTagForm = true;
        try
        {
            TagFormModeText.Text = "新增标签";
            TagFormHintText.Text = "纯文字胶囊 · 保存即时生效";
            TagSaveButton.Content = "保存 / 新增";
            TagLabelBox.Text = string.Empty;
            TagKeyBox.Text = string.Empty;
            TagKeyBox.IsReadOnly = false;
            TagKeyBox.Background = FreezeBrush("#F4EDE0");
            TagColorBox.Text = "#C97E6D";
            TagHighlightRingCheckBox.IsChecked = false;
            ClearTagFormError();
        }
        finally
        {
            _isUpdatingTagForm = false;
        }

        UpdateTagFormPreview();
    }

    private void LoadTagIntoForm(TagDefinition tag)
    {
        _editingTagKey = tag.Key;
        _tagKeyManuallyEdited = true;
        _isUpdatingTagForm = true;
        try
        {
            TagFormModeText.Text = $"编辑标签 · {tag.Key}";
            TagFormHintText.Text = "可修改文案、颜色或双环开关";
            TagSaveButton.Content = "保存修改";
            TagLabelBox.Text = tag.Label;
            TagKeyBox.Text = tag.Key;
            TagKeyBox.IsReadOnly = true;
            TagKeyBox.Background = FreezeBrush("#EDE5D7");
            TagColorBox.Text = tag.Color;
            TagHighlightRingCheckBox.IsChecked = tag.HighlightRing;
            ClearTagFormError();
        }
        finally
        {
            _isUpdatingTagForm = false;
        }

        RebuildTagManagerList();
        UpdateTagFormPreview();
    }

    private void RebuildTagManagerList()
    {
        var tags = _tagStore.GetTags();

        if (_editingTagKey is not null && !tags.Any(t => string.Equals(t.Key, _editingTagKey, StringComparison.OrdinalIgnoreCase)))
        {
            ResetTagFormToCreateMode();
        }

        TagManagerListControl.Items.Clear();
        foreach (var tag in tags)
        {
            TagManagerListControl.Items.Add(BuildTagManagerRow(tag));
        }

        TagManagerEmptyText.Visibility = tags.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildTagManagerRow(TagDefinition tag)
    {
        var style = TagColorHelper.DeriveVisualStyle(tag.Key, tag.Label, tag.Color, tag.HighlightRing);
        bool isSelected = _editingTagKey is not null &&
                          string.Equals(_editingTagKey, tag.Key, StringComparison.OrdinalIgnoreCase);

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = isSelected ? FreezeBrush("#EDE3D2") : FreezeBrush("#FCF9F2"),
            BorderBrush = isSelected ? FreezeBrush("#C8B79E") : FreezeBrush("#EAE0CF"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4.5, 6, 4.5),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftPanel = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            VerticalAlignment = WpfVerticalAlignment.Center
        };

        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = style.CreateBadgeBackgroundBrush(),
            BorderBrush = style.CreateBadgeBorderBrush(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = WpfVerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = style.Label,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = style.CreateBadgeForegroundBrush(),
                MaxWidth = 84,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        leftPanel.Children.Add(pill);

        if (tag.HighlightRing)
        {
            var ringTag = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = FreezeBrush("#F0E8DA"),
                BorderBrush = style.CreateBadgeBorderBrush(),
                BorderThickness = new Thickness(0.8),
                Padding = new Thickness(4.5, 1, 4.5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = WpfVerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "双环",
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = style.CreateBadgeForegroundBrush()
                }
            };
            leftPanel.Children.Add(ringTag);
        }

        leftPanel.Children.Add(new TextBlock
        {
            Text = tag.Key,
            FontSize = 10.5,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
            Foreground = FreezeBrush("#87796B"),
            VerticalAlignment = WpfVerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 120
        });

        Grid.SetColumn(leftPanel, 0);
        grid.Children.Add(leftPanel);

        var deleteBtn = new WpfButton
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = FreezeBrush("#87796B"),
            FontSize = 13,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"删除标签 {tag.Key}"
        };
        deleteBtn.Template = BuildRoundedButtonTemplate(6);
        deleteBtn.Click += (_, e) =>
        {
            e.Handled = true;
            _tagStore.DeleteTag(tag.Key);
            if (string.Equals(_editingTagKey, tag.Key, StringComparison.OrdinalIgnoreCase))
            {
                ResetTagFormToCreateMode();
            }
        };

        Grid.SetColumn(deleteBtn, 1);
        grid.Children.Add(deleteBtn);

        row.Child = grid;
        row.MouseLeftButtonUp += (_, _) => LoadTagIntoForm(tag);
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

    private void TagLabelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        if (_editingTagKey is null && !_tagKeyManuallyEdited)
        {
            var suggested = SuggestKeyFromAsciiLabel(TagLabelBox.Text);
            if (!string.IsNullOrEmpty(suggested))
            {
                _isUpdatingTagForm = true;
                try
                {
                    TagKeyBox.Text = suggested;
                }
                finally
                {
                    _isUpdatingTagForm = false;
                }
            }
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        if (_editingTagKey is null)
        {
            _tagKeyManuallyEdited = !string.IsNullOrWhiteSpace(TagKeyBox.Text);
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagFormPreviewTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        UpdateTagFormPreview();
    }

    private void TagColorPickerButton_Click(object sender, RoutedEventArgs e)
    {
        var picked = PickColorWithDialog(TagColorBox.Text);
        if (picked is not null)
        {
            TagColorBox.Text = picked;
            ClearTagFormError();
        }
    }

    private void SaveTagButton_Click(object sender, RoutedEventArgs e)
    {
        var rawKey = _editingTagKey ?? TagKeyBox.Text;
        if (!TagStore.TryNormalizeTagKey(rawKey, out var normalizedKey, out var keyError))
        {
            ShowTagFormError(keyError);
            TagKeyBox.Focus();
            return;
        }

        if (!TagColorHelper.TryNormalizeHex(TagColorBox.Text, out var normalizedColor, out _))
        {
            ShowTagFormError("请输入合法的 #RGB 或 #RRGGBB Hex 颜色（例如 #C97E6D）");
            TagColorBox.Focus();
            return;
        }

        var rawLabel = (TagLabelBox.Text ?? string.Empty).Trim();
        bool highlightRing = TagHighlightRingCheckBox.IsChecked == true;

        try
        {
            var saved = _tagStore.UpsertTag(new UpsertTagRequest
            {
                Key = normalizedKey,
                Label = rawLabel,
                Color = normalizedColor,
                HighlightRing = highlightRing
            });

            if (_editingTagKey is null)
            {
                ResetTagFormToCreateMode();
            }
            else
            {
                LoadTagIntoForm(saved);
            }
        }
        catch (ArgumentException ex)
        {
            ShowTagFormError(ex.Message);
        }
    }

    private void UpdateTagFormPreview()
    {
        if (TagPreviewBadge is null || TagPresetColorsPanel is null || TagColorSwatchPreview is null)
        {
            return;
        }

        var labelText = (TagLabelBox.Text ?? string.Empty).Trim();
        var keyText = (TagKeyBox.Text ?? string.Empty).Trim();
        var previewLabel = !string.IsNullOrEmpty(labelText)
            ? labelText
            : (!string.IsNullOrEmpty(keyText) ? keyText : "预览");

        bool highlight = TagHighlightRingCheckBox.IsChecked == true;
        bool validColor = TagColorHelper.TryNormalizeHex(TagColorBox.Text, out var normalizedHex, out _);

        string effectiveHex = validColor ? normalizedHex : TagColorHelper.FallbackAccentHex;
        var style = TagColorHelper.DeriveVisualStyle(
            string.IsNullOrEmpty(keyText) ? "preview" : keyText,
            previewLabel,
            effectiveHex,
            highlight);

        TagColorSwatchPreview.Background = style.CreateAccentBrush();
        TagColorSwatchPreview.BorderBrush = validColor ? FreezeBrush("#D6C8B4") : FreezeBrush("#BC6C5E");

        TagPreviewBadgeText.Text = style.Label;
        TagPreviewBadgeText.Foreground = style.CreateBadgeForegroundBrush();
        TagPreviewBadge.Background = style.CreateBadgeBackgroundBrush();
        TagPreviewBadge.BorderBrush = style.CreateBadgeBorderBrush();

        if (highlight)
        {
            TagPreviewDoubleRing.Stroke = style.CreateAccentBrush();
            TagPreviewDoubleRing.Visibility = Visibility.Visible;
            TagPreviewGlowRing.Fill = BuildPreviewHaloBrush(style.AccentColor);
            TagPreviewGlowRing.Visibility = Visibility.Visible;
            TagPreviewRingText.Text = "双环已开";
        }
        else
        {
            TagPreviewDoubleRing.Visibility = Visibility.Collapsed;
            TagPreviewGlowRing.Visibility = Visibility.Collapsed;
            TagPreviewRingText.Text = "仅胶囊";
        }

        RebuildPresetColorDots(
            TagPresetColorsPanel,
            TagColorHelper.MorandiPresets,
            validColor ? normalizedHex : null,
            hex =>
            {
                TagColorBox.Text = hex;
                ClearTagFormError();
            });

        if (!validColor && !string.IsNullOrWhiteSpace(TagColorBox.Text))
        {
            ShowTagFormError("颜色格式应为 #RGB 或 #RRGGBB（例如 #C97E6D）");
        }
    }

    private void ShowTagFormError(string message)
    {
        TagFormErrorText.Text = message;
        TagFormErrorText.Visibility = Visibility.Visible;
    }

    private void ClearTagFormError()
    {
        TagFormErrorText.Text = string.Empty;
        TagFormErrorText.Visibility = Visibility.Collapsed;
    }

    #endregion

    #region Repos (Projects) Tab Logic

    private void ResetRepoForm_Click(object sender, RoutedEventArgs e)
    {
        ResetRepoFormToCreateMode();
        RebuildRepoManagerList();
        RepoKeyBox.Focus();
    }

    private void ResetRepoFormToCreateMode()
    {
        _editingRepoKey = null;
        _repoDisplayManuallyEdited = false;
        _isUpdatingRepoForm = true;
        try
        {
            RepoFormModeText.Text = "新增项目";
            RepoFormHintText.Text = "自定义配色与别名 · 即时生效";
            RepoSaveButton.Content = "保存 / 新增";
            RepoKeyBox.Text = string.Empty;
            RepoKeyBox.IsReadOnly = false;
            RepoKeyBox.Background = FreezeBrush("#F4EDE0");
            RepoDisplayNameBox.Text = string.Empty;
            RepoAliasesBox.Text = string.Empty;
            RepoColorBox.Text = "#7E93A6";
            RepoPinnedCheckBox.IsChecked = true;
            ClearRepoFormError();
        }
        finally
        {
            _isUpdatingRepoForm = false;
        }

        UpdateRepoFormPreview();
    }

    private void LoadRepoIntoForm(RepoDefinition repo)
    {
        _editingRepoKey = repo.Key;
        _repoDisplayManuallyEdited = true;
        _isUpdatingRepoForm = true;
        try
        {
            RepoFormModeText.Text = $"编辑项目 · {repo.Key}";
            RepoFormHintText.Text = "可修改展示名、别名路径、配色或常驻";
            RepoSaveButton.Content = "保存修改";
            RepoKeyBox.Text = repo.Key;
            RepoKeyBox.IsReadOnly = true;
            RepoKeyBox.Background = FreezeBrush("#EDE5D7");
            RepoDisplayNameBox.Text = repo.DisplayName;
            RepoAliasesBox.Text = string.Join(", ", repo.Aliases);
            RepoColorBox.Text = repo.Color;
            RepoPinnedCheckBox.IsChecked = repo.Pinned;
            ClearRepoFormError();
        }
        finally
        {
            _isUpdatingRepoForm = false;
        }

        RebuildRepoManagerList();
        UpdateRepoFormPreview();
    }

    private void RebuildRepoManagerList()
    {
        var repos = _repoStore.GetRepos();

        if (_editingRepoKey is not null && !repos.Any(r => string.Equals(r.Key, _editingRepoKey, StringComparison.OrdinalIgnoreCase)))
        {
            ResetRepoFormToCreateMode();
        }

        RepoManagerListControl.Items.Clear();
        foreach (var repo in repos)
        {
            RepoManagerListControl.Items.Add(BuildRepoManagerRow(repo));
        }

        RepoManagerEmptyText.Visibility = repos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildRepoManagerRow(RepoDefinition repo)
    {
        var theme = RepoPalette.FromHex(repo.Key, repo.DisplayName, repo.Color);
        bool isSelected = _editingRepoKey is not null &&
                          string.Equals(_editingRepoKey, repo.Key, StringComparison.OrdinalIgnoreCase);

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = isSelected ? FreezeBrush("#EDE3D2") : FreezeBrush("#FCF9F2"),
            BorderBrush = isSelected ? FreezeBrush("#C8B79E") : FreezeBrush("#EAE0CF"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4.5, 6, 4.5),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftPanel = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            VerticalAlignment = WpfVerticalAlignment.Center
        };

        // Color dot
        leftPanel.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = theme.CreateAccentBrush(),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = WpfVerticalAlignment.Center
        });

        // Display name capsule
        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = theme.CreateBadgeBgBrush(),
            BorderBrush = theme.CreateSoftBorderBrush(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6.5, 1.5, 6.5, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = WpfVerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = theme.DisplayName,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = theme.CreateTextBrush(),
                MaxWidth = 86,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        leftPanel.Children.Add(pill);

        if (repo.Pinned)
        {
            var pinnedTag = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = FreezeBrush("#F0E8DA"),
                BorderBrush = FreezeBrush("#D8C9B2"),
                BorderThickness = new Thickness(0.8),
                Padding = new Thickness(4.5, 1, 4.5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = WpfVerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "常驻",
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FreezeBrush("#6E5945")
                }
            };
            leftPanel.Children.Add(pinnedTag);
        }

        string metaText = repo.Aliases.Count > 0
            ? $"{repo.Key} · {repo.Aliases.Count} 别名"
            : repo.Key;

        leftPanel.Children.Add(new TextBlock
        {
            Text = metaText,
            FontSize = 10,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
            Foreground = FreezeBrush("#87796B"),
            VerticalAlignment = WpfVerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 110
        });

        Grid.SetColumn(leftPanel, 0);
        grid.Children.Add(leftPanel);

        var deleteBtn = new WpfButton
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = FreezeBrush("#87796B"),
            FontSize = 13,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"删除项目配置 {repo.Key}"
        };
        deleteBtn.Template = BuildRoundedButtonTemplate(6);
        deleteBtn.Click += (_, e) =>
        {
            e.Handled = true;
            _repoStore.DeleteRepo(repo.Key);
            if (string.Equals(_editingRepoKey, repo.Key, StringComparison.OrdinalIgnoreCase))
            {
                ResetRepoFormToCreateMode();
            }
        };

        Grid.SetColumn(deleteBtn, 1);
        grid.Children.Add(deleteBtn);

        row.Child = grid;
        row.MouseLeftButtonUp += (_, _) => LoadRepoIntoForm(repo);
        return row;
    }

    private void RepoKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        if (_editingRepoKey is null && !_repoDisplayManuallyEdited)
        {
            _isUpdatingRepoForm = true;
            try
            {
                RepoDisplayNameBox.Text = (RepoKeyBox.Text ?? string.Empty).Trim();
            }
            finally
            {
                _isUpdatingRepoForm = false;
            }
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoDisplayNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        if (_editingRepoKey is null)
        {
            _repoDisplayManuallyEdited = !string.IsNullOrWhiteSpace(RepoDisplayNameBox.Text);
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoFormPreviewTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        UpdateRepoFormPreview();
    }

    private void RepoColorPickerButton_Click(object sender, RoutedEventArgs e)
    {
        var picked = PickColorWithDialog(RepoColorBox.Text);
        if (picked is not null)
        {
            RepoColorBox.Text = picked;
            ClearRepoFormError();
        }
    }

    private void SaveRepoButton_Click(object sender, RoutedEventArgs e)
    {
        var rawKey = _editingRepoKey ?? RepoKeyBox.Text;
        if (!RepoStore.TryNormalizeRepoKey(rawKey, out var normalizedKey, out var keyError))
        {
            ShowRepoFormError(keyError);
            RepoKeyBox.Focus();
            return;
        }

        if (!TagColorHelper.TryNormalizeHex(RepoColorBox.Text, out var normalizedColor, out _))
        {
            ShowRepoFormError("请输入合法的 #RGB 或 #RRGGBB Hex 颜色（例如 #7E93A6）");
            RepoColorBox.Focus();
            return;
        }

        var displayName = (RepoDisplayNameBox.Text ?? string.Empty).Trim();
        var aliases = RepoStore.ParseAliasesText(RepoAliasesBox.Text);
        bool pinned = RepoPinnedCheckBox.IsChecked == true;

        try
        {
            var saved = _repoStore.UpsertRepo(new UpsertRepoRequest
            {
                Key = normalizedKey,
                DisplayName = displayName,
                Color = normalizedColor,
                Aliases = aliases,
                Pinned = pinned
            });

            if (_editingRepoKey is null)
            {
                ResetRepoFormToCreateMode();
            }
            else
            {
                LoadRepoIntoForm(saved);
            }
        }
        catch (ArgumentException ex)
        {
            ShowRepoFormError(ex.Message);
        }
    }

    private void UpdateRepoFormPreview()
    {
        if (RepoPreviewBadge is null || RepoPresetColorsPanel is null || RepoColorSwatchPreview is null)
        {
            return;
        }

        var keyText = (RepoKeyBox.Text ?? string.Empty).Trim();
        var displayText = (RepoDisplayNameBox.Text ?? string.Empty).Trim();
        var previewLabel = !string.IsNullOrEmpty(displayText)
            ? displayText
            : (!string.IsNullOrEmpty(keyText) ? keyText : "web-app");

        bool pinned = RepoPinnedCheckBox.IsChecked == true;
        bool validColor = TagColorHelper.TryNormalizeHex(RepoColorBox.Text, out var normalizedHex, out _);
        string effectiveHex = validColor ? normalizedHex : RepoPalette.DefaultAccentHex;

        var theme = RepoPalette.FromHex(
            string.IsNullOrEmpty(keyText) ? "preview" : keyText,
            previewLabel,
            effectiveHex);

        RepoColorSwatchPreview.Background = theme.CreateAccentBrush();
        RepoColorSwatchPreview.BorderBrush = validColor ? FreezeBrush("#D6C8B4") : FreezeBrush("#BC6C5E");

        RepoPreviewDisc.Fill = BuildMiniBubbleGradient(theme.GradientTopColor, theme.GradientMidColor, theme.GradientEdgeColor);
        RepoPreviewDisc.Stroke = theme.CreateAccentBrush();
        RepoPreviewGlow.Fill = BuildPreviewHaloBrush(theme.AccentColor);

        RepoPreviewBadgeText.Text = theme.DisplayName;
        RepoPreviewBadgeText.Foreground = theme.CreateTextBrush();
        RepoPreviewBadge.Background = theme.CreateBadgeBgBrush();
        RepoPreviewBadge.BorderBrush = theme.CreateSoftBorderBrush();
        RepoPreviewPinnedText.Text = pinned ? "常驻筛选" : "有任务显示";

        RebuildPresetColorDots(
            RepoPresetColorsPanel,
            RepoPalette.MorandiPresets,
            validColor ? normalizedHex : null,
            hex =>
            {
                RepoColorBox.Text = hex;
                ClearRepoFormError();
            });

        if (!validColor && !string.IsNullOrWhiteSpace(RepoColorBox.Text))
        {
            ShowRepoFormError("颜色格式应为 #RGB 或 #RRGGBB（例如 #7E93A6）");
        }
    }

    private void ShowRepoFormError(string message)
    {
        RepoFormErrorText.Text = message;
        RepoFormErrorText.Visibility = Visibility.Visible;
    }

    private void ClearRepoFormError()
    {
        RepoFormErrorText.Text = string.Empty;
        RepoFormErrorText.Visibility = Visibility.Collapsed;
    }

    #endregion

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

    private static string SuggestKeyFromAsciiLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        var chars = new List<char>(label.Length);
        bool lastUnderscore = false;
        foreach (char c in label.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                chars.Add(c);
                lastUnderscore = false;
            }
            else if ((c == '_' || c == '-' || c == ' ') && chars.Count > 0 && !lastUnderscore)
            {
                chars.Add('_');
                lastUnderscore = true;
            }
        }

        while (chars.Count > 0 && chars[^1] == '_')
        {
            chars.RemoveAt(chars.Count - 1);
        }

        return new string(chars.ToArray());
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

    #endregion

    #region Header Controls, Window Drag & Borderless Resizing

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.OriginalSource is not WpfButton)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BubbleCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && ReferenceEquals(e.OriginalSource, BubbleCanvas))
        {
            ClearHoverState();
            try { DragMove(); } catch { }
        }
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

    #endregion

    #region Visual Helpers

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(hex));
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }
        return brush;
    }

    private static ControlTemplate BuildRoundedButtonTemplate(double radius)
    {
        var template = new ControlTemplate(typeof(WpfButton));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, WpfHorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, WpfVerticalAlignment.Center);
        border.AppendChild(presenter);

        template.VisualTree = border;
        return template;
    }

    #endregion
}
