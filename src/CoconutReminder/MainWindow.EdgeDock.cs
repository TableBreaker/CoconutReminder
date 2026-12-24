using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CoconutReminder.Controls;
using CoconutReminder.Services;

namespace CoconutReminder;

public partial class MainWindow
{
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly EdgeHideDelay _hideDelay = new();
    private EdgeDock? _dock;
    private EdgeStrip? _edgeStrip;
    private bool _inSizeMove;
    private bool _moving;

    public void SetEdgeAutoHide(bool enabled)
    {
        _windowState.EdgeAutoHide = enabled;
        if (!enabled)
        {
            ClearDock();
        }
        else
        {
            SnapToEdge();
        }
        PersistWindowState();
    }

    private void ClearDock()
    {
        _dock = null;
        _windowState.EdgeDocked = false;
        _edgeTimer.Stop();
        RevealFromEdge();
    }

    internal bool YieldToWindowsSnap(bool isArranged)
    {
        if (!isArranged) return false;
        if (_dock.HasValue || _windowState.EdgeDocked)
        {
            ClearDock();
            ScheduleWindowStateSave();
        }
        return true;
    }

    // WindowChrome caption drags and DragMove from the board both run the native
    // move/size loop. Wait for release so dragging through a screen edge still works.
    private IntPtr HandleEdgeDockMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int enterSizeMove = 0x0231, exitSizeMove = 0x0232, moving = 0x0216;
        const int displayChange = 0x007E, settingChange = 0x001A, setWorkArea = 0x002F;
        switch (message)
        {
            case enterSizeMove:
                _inSizeMove = true;
                _moving = false;
                _edgeTimer.Stop();
                break;
            case moving:
                _moving = true;
                break;
            case exitSizeMove:
                _inSizeMove = false;
                if (_moving || _dock.HasValue) OnUi(() => SnapToEdge());
                ScheduleWindowStateSave();
                break;
            case displayChange:
            case settingChange when wParam == setWorkArea:
                if (_dock.HasValue) OnUi(RefreshDockForDisplays);
                break;
        }
        return IntPtr.Zero;
    }

    private void SnapToEdge(bool restoring = false)
    {
        if (_inSizeMove || WindowState != WindowState.Normal || !_windowState.EdgeAutoHide) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (YieldToWindowsSnap(WindowBoundsHelper.IsWindowArranged(hwnd))) return;
        if (!WindowBoundsHelper.TryGetWindowPhysicalRect(hwnd, out var bounds)) return;
        _dock = EdgeDock.Find(bounds, WindowBoundsHelper.GetCurrentMonitors(), restoring);
        if (_dock is { } dock && dock.Bounds != bounds &&
            !WindowBoundsHelper.ApplyWindowPhysicalBounds(hwnd, dock.Bounds))
            _dock = null;

        _windowState.EdgeDocked = _dock.HasValue;
        UpdateEdgeTimer();
    }

    private void RefreshDockAfterBoundsChange()
    {
        // Snap can finish after the move loop exits, even without a change of bounds.
        if (_dock is not { } dock || !IsVisible || WindowState != WindowState.Normal) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (YieldToWindowsSnap(WindowBoundsHelper.IsWindowArranged(hwnd))) return;
        if (WindowBoundsHelper.TryGetWindowPhysicalRect(hwnd, out var bounds) && bounds != dock.Bounds)
            SnapToEdge();
    }

    private void RefreshDockForDisplays()
    {
        if (_inSizeMove || _dock is null || WindowState != WindowState.Normal) return;
        // A hidden HWND can be stranded on a disconnected monitor. Recover both
        // hidden states, but don't open a window explicitly minimized to the tray.
        if (!IsVisible)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (YieldToWindowsSnap(WindowBoundsHelper.IsWindowArranged(hwnd))) return;
            var restored = WindowBoundsHelper.ClampToCurrentMonitors(_windowState);
            WindowBoundsHelper.ApplyWindowPhysicalBounds(hwnd, restored.PhysicalBounds);
        }
        SnapToEdge();
        if (_edgeStrip is null) return;
        if (_dock is { } dock)
        {
            _edgeStrip.Dispose();
            _edgeStrip = new EdgeStrip(dock, RevealFromEdge);
        }
        else RevealFromEdge();
    }

    private void UpdateEdgeTimer(bool explicitOpen = false)
    {
        _hideDelay.Reset(Environment.TickCount64, explicitOpen);
        _edgeTimer.IsEnabled = _dock.HasValue && IsVisible && !_inSizeMove && WindowState == WindowState.Normal;
    }

    private void EdgeTimer_Tick(object? sender, EventArgs e)
    {
        if (_dock is not { } dock || !IsVisible || WindowState != WindowState.Normal || _inSizeMove)
        {
            _edgeTimer.Stop();
            return;
        }

        // WPF MouseLeave also fires over the non-client title bar and resize borders.
        var pointer = System.Windows.Forms.Cursor.Position;
        bool busy = Mouse.Captured != null || System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None
            || SettingsOverlay.IsOpen || TaskEditor.IsOpen || History.IsOpen;
        if (!_hideDelay.ShouldHide(Environment.TickCount64, dock.Bounds, pointer.X, pointer.Y, busy)) return;

        // A keyboard move or resize can precede the debounced save.
        RefreshDockAfterBoundsChange();
        if (_dock != dock) return;
        _edgeTimer.Stop();
        _edgeStrip = new EdgeStrip(dock, RevealFromEdge);
        Hide();
    }

    private void RevealFromEdge()
    {
        if (_edgeStrip is null) return;
        StopEdgeAutoHide();
        // Hover is a preview. Keep keyboard focus in the user's current app.
        ShowActivated = false;
        Show();
        ShowActivated = true;
        if (!Topmost) WindowBoundsHelper.RaiseWithoutActivation(new WindowInteropHelper(this).Handle);
        UpdateEdgeTimer();
    }

    private void StopEdgeAutoHide()
    {
        _edgeTimer.Stop();
        _edgeStrip?.Dispose();
        _edgeStrip = null;
    }
}
