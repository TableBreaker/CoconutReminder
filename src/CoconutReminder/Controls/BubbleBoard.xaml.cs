using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CoconutReminder.Models;
using CoconutReminder.Services;
using static CoconutReminder.Controls.UiHelpers;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPanel = System.Windows.Controls.Panel;
using WpfPoint = System.Windows.Point;

namespace CoconutReminder.Controls;

public partial class BubbleBoard : System.Windows.Controls.UserControl
{
    private readonly BubblePhysicsEngine _physics = new();
    private readonly FramePacer _framePacer = new();
    private readonly DispatcherTimer _hoverCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(170) };
    private readonly Stopwatch _dragClock = Stopwatch.StartNew();
    private TaskStore _store = null!;
    private TagStore _tagStore = null!;
    private RepoStore _repoStore = null!;
    private string _selectedRepo = "all";
    private Window? _host;
    private DpiScale _currentDpiScale = new(1.0, 1.0);
    private bool _isRenderingHooked;
    private bool _stopped;
    private BubblePhysicsBody? _hoveredBody;
    private string? _hoveredSafeUrl;
    private long _lastHoverElapsedUnixSec;
    private BubblePhysicsBody? _draggingBody;
    private WpfPoint _dragOffset;
    private bool _hasMovedWhileDragging;
    private double _lastDragMoveSeconds;
    private BowGuide? _bow;

    public event Action? AddRequested;
    public event Action? DragRequested;
    internal IReadOnlyCollection<TaskItem> AgentTasks { get; set; } = [];

    internal IEnumerable<TaskItem> ActiveTasks() => _store.GetTasks("active").Concat(AgentTasks);

    public BubbleBoard()
    {
        InitializeComponent();
        _hoverCloseTimer.Tick += (_, _) =>
        {
            _hoverCloseTimer.Stop();
            if (!HoverCard.IsMouseOver && _hoveredBody?.Control.IsMouseOver != true)
                ClearHoverState();
        };
        Loaded += (_, _) =>
        {
            if (_stopped) return;
            _currentDpiScale = VisualTreeHelper.GetDpi(this);
            SetHost(Window.GetWindow(this));
        };
        Unloaded += (_, _) => SetHost(null);
        IsVisibleChanged += (_, _) => UpdateRendering();
    }

    public void Initialize(TaskStore store, TagStore tagStore, RepoStore repoStore)
    {
        _store = store;
        _tagStore = tagStore;
        _repoStore = repoStore;
    }

    public void Sync(string selectedRepo)
    {
        if (selectedRepo != _selectedRepo) CancelAim();
        _selectedRepo = selectedRepo;
        var tasks = ActiveTasks().Where(t => MatchesSelectedRepo(t.Repo)).ToList();
        var visible = tasks.Select(t => t.Id).ToHashSet();
        for (int i = _physics.Bodies.Count - 1; i >= 0; i--)
        {
            var body = _physics.Bodies[i];
            if (!visible.Contains(body.Id) && (!body.IsArchiving || !MatchesSelectedRepo(body.Control.TaskData.Repo)))
                RemoveBubble(body);
        }
        foreach (var task in tasks) AddOrUpdateBubble(task);
        UpdateBoard();
    }

    public void Upsert(TaskItem item)
    {
        if (!item.IsActive) return;
        if (!MatchesSelectedRepo(item.Repo))
        {
            Remove(item.Id);
            return;
        }
        if (AddOrUpdateBubble(item)) UpdateBoard();
    }

    public void Complete(TaskTransitionEventArgs args)
    {
        var body = _physics.Find(args.Task.Id);
        if (body is null || body.IsArchiving) return;
        if (_bow?.Body == body) CancelAim();
        if (body == _hoveredBody) ClearHoverState();
        if (CanAnimate && body != _draggingBody)
            _physics.BeginArchiveAnimation(body.Id, args.Task.Status);
        else
            RemoveBubble(body);
        UpdateBoard();
    }

    public void Remove(string id)
    {
        if (_physics.Find(id) is not { } body) return;
        RemoveBubble(body);
        UpdateBoard();
    }

    public void RefreshStyles()
    {
        foreach (var body in _physics.Bodies) body.Control.RefreshVisual();
        if (_hoveredBody is not null) ShowHoverCardForBody(_hoveredBody);
        UpdateEmptyState();
    }

    public void SavePositions()
    {
        var positions = _physics.CaptureNormalizedPositions(BubbleCanvas.ActualWidth, BubbleCanvas.ActualHeight);
        if (positions.Count > 0) _store.UpdateNormalizedPositions(positions);
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        SetHost(null);
        _physics.Dispose();
    }

    private bool MatchesSelectedRepo(string repo) =>
        _selectedRepo.Equals("all", StringComparison.OrdinalIgnoreCase) ||
        repo.Equals(_selectedRepo, StringComparison.OrdinalIgnoreCase);

    // Return true only for changes to the set of bubbles. Progress and heartbeat
    // updates don't require checking the empty state or rendering subscription.
    private bool AddOrUpdateBubble(TaskItem task)
    {
        var existing = _physics.Find(task.Id);
        if (existing is { IsArchiving: false })
        {
            var previous = existing.Control.TaskData;
            existing.Control.BindTask(task);
            if (previous.Status != task.Status || previous.IsSuspended != task.IsSuspended)
                _physics.RecalculateTargetDiameters();
            if (existing == _hoveredBody) ShowHoverCardForBody(existing);
            return false;
        }

        // A restart with the same ID must outlive the previous run's animation.
        if (existing is not null) RemoveBubble(existing);
        var control = new BubbleControl(_tagStore.ResolveVisualStyle, _repoStore.ResolveTheme);
        control.MouseEnter += BubbleControl_MouseEnter;
        control.MouseLeave += ScheduleHoverClose;
        control.MouseLeftButtonDown += BubbleControl_MouseLeftButtonDown;
        control.MouseRightButtonDown += BubbleControl_MouseRightButtonDown;
        control.MouseRightButtonUp += BubbleControl_MouseRightButtonUp;
        control.MouseMove += BubbleControl_MouseMove;
        control.MouseLeftButtonUp += BubbleControl_MouseLeftButtonUp;
        control.LostMouseCapture += BubbleControl_LostMouseCapture;
        BubbleCanvas.Children.Add(control);
        _physics.AddOrUpdateBody(task, control, BubbleCanvas.ActualWidth, BubbleCanvas.ActualHeight);
        return true;
    }

    private void RemoveBubble(BubblePhysicsBody body)
    {
        if (_bow?.Body == body) CancelAim();
        if (body == _hoveredBody) ClearHoverState();
        if (body == _draggingBody) EndDrag();
        BubbleCanvas.Children.Remove(body.Control);
        _physics.RemoveBody(body.Id);
    }

    private void UpdateBoard()
    {
        UpdateEmptyState();
        UpdateRendering();
    }

    private void UpdateEmptyState()
    {
        bool empty = !_physics.Bodies.Any(b => !b.IsArchiving);
        EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            EmptyTitleText.Text = _selectedRepo == "all"
                ? L.Get("Str_Board_EmptyAll")
                : L.Format("Str_Board_EmptyProject", _repoStore.ResolveTheme(_selectedRepo).DisplayName);
        }
    }

    private void EmptyAddButton_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke();

    private void BubbleCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && ReferenceEquals(e.OriginalSource, BubbleCanvas))
        {
            ClearHoverState();
            DragRequested?.Invoke();
        }
    }

    private bool CanAnimate => !_stopped && IsVisible && _host is { WindowState: not WindowState.Minimized };

    private void SetHost(Window? window)
    {
        if (_host is not null)
        {
            _host.StateChanged -= Host_StateChanged;
            _host.Deactivated -= Host_Deactivated;
        }
        _host = window;
        if (_host is not null)
        {
            _host.StateChanged += Host_StateChanged;
            _host.Deactivated += Host_Deactivated;
        }
        UpdateRendering();
    }

    private void Host_Deactivated(object? sender, EventArgs e) => CancelAim();

    private void Host_StateChanged(object? sender, EventArgs e) => UpdateRendering();

    private void UpdateRendering()
    {
        bool visible = CanAnimate;
        bool render = visible && _physics.Bodies.Count > 0;
        if (render != _isRenderingHooked)
        {
            _isRenderingHooked = render;
            if (render)
            {
                _framePacer.Reset();
                CompositionTarget.Rendering += CompositionTarget_Rendering;
            }
            else
            {
                CompositionTarget.Rendering -= CompositionTarget_Rendering;
            }
        }

        if (!visible)
        {
            CancelAim();
            ClearHoverState();
            EndDrag();
            // Hidden windows never receive the final animation frame.
            for (int i = _physics.Bodies.Count - 1; i >= 0; i--)
            {
                var body = _physics.Bodies[i];
                if (body.IsArchiving) RemoveBubble(body);
            }
        }
    }

    private void CompositionTarget_Rendering(object? sender, EventArgs e)
    {
        if (!_isRenderingHooked || e is not RenderingEventArgs frame ||
            !_framePacer.TryAdvance(frame.RenderingTime, out var dt))
        {
            return;
        }

        AdvanceFrame(dt, DateTimeOffset.UtcNow);
    }

    internal void AdvanceFrame(double dt, DateTimeOffset nowUtc)
    {
        var finished = _physics.Step(
            dt,
            BubbleCanvas.ActualWidth,
            BubbleCanvas.ActualHeight,
            nowUtc,
            _currentDpiScale.DpiScaleX,
            _currentDpiScale.DpiScaleY);

        _bow?.PositionVisual();
        if (finished.Count > 0)
        {
            for (int i = 0; i < finished.Count; i++)
                BubbleCanvas.Children.Remove(finished[i].Control);
            UpdateBoard();
        }

        if (_hoveredBody is not null && nowUtc.ToUnixTimeSeconds() != _lastHoverElapsedUnixSec)
        {
            RefreshHoverElapsed(_hoveredBody.Control.TaskData, nowUtc);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        CancelAim();
        base.OnDpiChanged(oldDpi, newDpi);
        _currentDpiScale = newDpi;
        _physics.ResnapAllPositions(newDpi.DpiScaleX, newDpi.DpiScaleY);
        if (_hoveredBody is not null) ShowHoverCardForBody(_hoveredBody);
    }

    private void BubbleCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        CancelAim();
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
        if (_hoveredBody is not null) ShowHoverCardForBody(_hoveredBody);
    }

    private void BubbleControl_MouseEnter(object sender, WpfMouseEventArgs e)
    {
        if (sender is BubbleControl { IsArchiving: false } control &&
            _bow is null && _draggingBody is null && _physics.Find(control.TaskId) is { } body &&
            double.Hypot(body.Vx, body.Vy) < 55)
            StartHover(body);
    }

    private void StartHover(BubblePhysicsBody body)
    {
        if (_hoveredBody != body) ClearHoverState();
        _hoverCloseTimer.Stop();
        _hoveredBody = body;
        body.IsHovered = true;
        WpfPanel.SetZIndex(body.Control, 10);
        ShowHoverCardForBody(body);
    }

    public void ClearHoverState()
    {
        if (_hoveredBody is not null)
        {
            _hoveredBody.IsHovered = false;
            WpfPanel.SetZIndex(_hoveredBody.Control, 0);
            _hoveredBody = null;
        }
        _hoveredSafeUrl = null;
        _hoverCloseTimer.Stop();
        HoverCard.Visibility = Visibility.Collapsed;
        HoverInfoScroll.ScrollToTop();
    }

    private void ScheduleHoverClose(object sender, WpfMouseEventArgs e)
    {
        if (_hoveredBody is null) return;
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void HoverCard_MouseEnter(object sender, WpfMouseEventArgs e) => _hoverCloseTimer.Stop();

    private void ShowHoverCardForBody(BubblePhysicsBody body)
    {
        PopulateHoverCard(body.Control.TaskData);

        // Keep the bubble reachable for dragging even in the middle of a small window.
        // Only the details scroll when space is tight. Actions stay visible.
        double canvasW = BubbleCanvas.ActualWidth;
        double canvasH = BubbleCanvas.ActualHeight;
        double radius = body.CurrentDiameter * 0.5;
        const double gap = 10;
        double below = canvasH - body.Y - radius - gap - 6;
        double above = body.Y - radius - gap - 6;
        HoverCard.MaxHeight = Math.Clamp(Math.Max(below, above), 134, 300);
        HoverCard.Visibility = Visibility.Visible;
        HoverCard.Measure(new System.Windows.Size(HoverCard.Width, HoverCard.MaxHeight));
        double cardW = HoverCard.Width;
        double cardH = HoverCard.DesiredSize.Height;
        double left = Math.Clamp(body.X - cardW / 2.0, 10, Math.Max(10, canvasW - cardW - 10));
        double top = below >= cardH || below >= above
            ? body.Y + radius + gap
            : body.Y - radius - gap - cardH;
        top = Math.Clamp(top, 6, Math.Max(6, canvasH - cardH - 6));

        double sx = _currentDpiScale.DpiScaleX > 0 ? _currentDpiScale.DpiScaleX : 1.0;
        double sy = _currentDpiScale.DpiScaleY > 0 ? _currentDpiScale.DpiScaleY : 1.0;
        Canvas.SetLeft(HoverCard, Math.Round(left * sx) / sx);
        Canvas.SetTop(HoverCard, Math.Round(top * sy) / sy);
    }

    private void RefreshHoverElapsed(TaskItem item, DateTimeOffset now)
    {
        _lastHoverElapsedUnixSec = now.ToUnixTimeSeconds();
        HoverElapsedText.Text = item.IsSuspended && item.SuspendedAt is { } since
            ? L.Format("Str_Hover_SuspendedFor", TaskItem.FormatDuration(now - since))
            : TaskItem.FormatDuration(item.GetDuration(now));
    }

    private void PopulateHoverCard(TaskItem item)
    {
        HoverActions.Visibility = AgentTasks.Any(t => t.Id == item.Id)
            ? Visibility.Collapsed : Visibility.Visible;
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

        HoverAgentLine.Bind(item.Agent, theme, expanded: true);
        HoverMetaText.Visibility = item.Agent is null ? Visibility.Visible : Visibility.Collapsed;
        HoverStatusText.Text = item.Agent is { } agent && !string.IsNullOrWhiteSpace(agent.Model)
            ? AgentBadge.HarnessName(agent.Harness)
            : item.Progress.HasValue && item.Status == BubbleTaskStatus.Running
                ? $"{item.Status.ToDisplayLabel()} {item.Progress.Value}%"
                : item.Status.ToDisplayLabel();

        HoverSuspendButton.Content = L.Get(item.IsSuspended ? "Str_Hover_Resume" : "Str_Hover_Suspend");
        RefreshHoverElapsed(item, DateTimeOffset.UtcNow);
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
        if (tagStyle is not null) metaParts.Add(L.Format("Str_Hover_MetaTag", tagStyle.Label));
        if (!string.IsNullOrWhiteSpace(item.Source)) metaParts.Add(L.Format("Str_Hover_MetaSource", item.Source));
        if (item.Pid is > 0) metaParts.Add($"PID {item.Pid}");
        if (item.TtlSeconds is > 0) metaParts.Add($"TTL {item.TtlSeconds}s");
        HoverMetaText.Text = metaParts.Count > 0 ? string.Join(" · ", metaParts) : $"ID: {item.Id}";

        if (TaskKindNormalizer.TryGetSafeHttpUrl(item.Url, out var safeUrl))
        {
            _hoveredSafeUrl = safeUrl;
            HoverOpenUrlButton.Content = tagStyle is not null
                ? L.Format("Str_Hover_OpenTagLink", tagStyle.Label)
                : L.Get("Str_Hover_OpenLink");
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

    private void HoverSuspendButton_Click(object sender, RoutedEventArgs e)
    {
        if (_hoveredBody is not { } body) return;
        ClearHoverState();
        _store.PatchTask(body.Id, new PatchTaskRequest { IsSuspended = !body.Control.TaskData.IsSuspended });
    }

    private void HoverCompleteButton_Click(object sender, RoutedEventArgs e) =>
        CompleteHovered(BubbleTaskStatus.Done);

    private void HoverFailButton_Click(object sender, RoutedEventArgs e) =>
        CompleteHovered(BubbleTaskStatus.Failed, L.Get("Str_Hover_ManualFailDetail"));

    private void CompleteHovered(BubbleTaskStatus status, string? detail = null)
    {
        if (_hoveredBody is not { } body) return;
        ClearHoverState();
        _store.CompleteTask(body.Id, status, detail);
    }

    private void BubbleControl_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not BubbleControl control || !BeginAim(control, e.GetPosition(BubbleCanvas))) return;
        e.Handled = true;
        if (!control.CaptureMouse()) CancelAim();
    }

    internal bool BeginAim(BubbleControl control, WpfPoint pointer)
    {
        if (_draggingBody is not null || _bow is not null || control.IsArchiving ||
            _physics.Find(control.TaskId) is not { } body || control != body.Control) return false;
        ClearHoverState();
        body.IsAiming = true;
        WpfPanel.SetZIndex(body.Control, 20);
        _bow = new BowGuide(body, pointer, _repoStore.ResolveTheme(body.Control.TaskData.Repo),
            BubbleCanvas.ActualWidth, BubbleCanvas.ActualHeight);
        WpfPanel.SetZIndex(_bow, 15);
        BubbleCanvas.Children.Add(_bow);
        return true;
    }

    private void BubbleControl_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_bow is not { } bow || sender != bow.Body.Control) return;
        e.Handled = true;
        ReleaseAim(e.GetPosition(BubbleCanvas));
    }

    internal void ReleaseAim(WpfPoint pointer)
    {
        if (_bow is not { } bow) return;
        bow.Aim(pointer);
        EndAim(launch: bow.Velocity.LengthSquared > 0);
    }

    internal bool CancelAim() => EndAim(launch: false);

    private bool EndAim(bool launch)
    {
        if (_bow is not { } bow) return false;
        // Clear the gesture before ReleaseMouseCapture raises LostMouseCapture.
        _bow = null;
        var body = bow.Body;
        body.IsAiming = false;
        BubbleCanvas.Children.Remove(bow);
        if (launch)
        {
            // Start at the visible circle, so Box2D resolves contacts on the way back as well.
            body.X = bow.DrawnCenter.X;
            body.Y = bow.DrawnCenter.Y;
            _physics.Launch(body, bow.Velocity.X, bow.Velocity.Y);
        }
        body.Control.SetPosition(body.X, body.Y);
        WpfPanel.SetZIndex(body.Control, 0);
        if (body.Control.IsMouseCaptured) body.Control.ReleaseMouseCapture();
        return true;
    }

    private void BubbleControl_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not BubbleControl ctrl || ctrl.IsArchiving || _bow is not null)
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
        _lastDragMoveSeconds = _dragClock.Elapsed.TotalSeconds;
        body.IsDragging = true;
        WpfPanel.SetZIndex(ctrl, 20);

        var pos = e.GetPosition(BubbleCanvas);
        _dragOffset = new WpfPoint(body.X - pos.X, body.Y - pos.Y);
        if (!ctrl.CaptureMouse()) EndDrag();
    }

    private void BubbleControl_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_bow is { } bow && sender == bow.Body.Control)
        {
            if (e.RightButton == MouseButtonState.Pressed)
                bow.Aim(e.GetPosition(BubbleCanvas));
            else
                CancelAim();
            e.Handled = true;
            return;
        }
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

        double nowSec = _dragClock.Elapsed.TotalSeconds;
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
        if (_draggingBody is not { } body) return;
        EndDrag();
        if (_hasMovedWhileDragging) SavePositions();
        else if (!body.IsArchiving) StartHover(body);
    }

    private void BubbleControl_LostMouseCapture(object sender, WpfMouseEventArgs e)
    {
        if (sender == _bow?.Body.Control) CancelAim();
        if (sender == _draggingBody?.Control) EndDrag();
    }

    private void EndDrag()
    {
        if (_draggingBody is not { } body) return;
        _draggingBody = null;
        body.IsDragging = false;
        // Left drag places a task. Keep its gentle release independent of the shot speed.
        double speed = double.Hypot(body.Vx, body.Vy);
        double limit = body.IsSuspended ? 0 : 48;
        if (speed > limit)
        {
            body.Vx *= limit / speed;
            body.Vy *= limit / speed;
        }
        WpfPanel.SetZIndex(body.Control, 0);
        if (body.Control.IsMouseCaptured) body.Control.ReleaseMouseCapture();
    }
}
