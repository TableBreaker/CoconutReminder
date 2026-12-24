using System.Runtime.InteropServices;
using System.Windows;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

public readonly record struct MonitorWorkArea(
    ScreenRect PhysicalWorkArea,
    double DpiScaleX,
    double DpiScaleY,
    bool IsPrimary);

public readonly record struct ClampedWindowBounds(
    ScreenRect DipBounds,
    ScreenRect PhysicalBounds,
    double TargetDpiScaleX,
    double TargetDpiScaleY);

public static class WindowBoundsHelper
{
    public const double MinWidth = 330;
    public const double MinHeight = 480;

    private const uint MonitorInfoPrimary = 1;
    private const int MdtEffectiveDpi = 0;
    private const int GwlExStyle = -20;
    private const uint GwHwndPrev = 3;
    private const int DwmwaCloaked = 14;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    public const long WsExToolWindow = 0x00000080L;
    public const long WsExAppWindow = 0x00040000L;

    private static readonly HashSet<string> ShellIgnoreClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Progman",
        "WorkerW",
        "Windows.UI.Core.CoreWindow"
    };

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int CbSize;
        public NativeRect RcMonitor;
        public NativeRect RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    // Custom-chrome tool windows otherwise maximize over the taskbar or overflow by the
    // thick-frame inset. All values here use physical pixels relative to the current monitor,
    // including negative origins, and also preserve the DIP minimum size for native resizing.
    public static IntPtr ConstrainMaximizedBounds(IntPtr hwnd, int message, IntPtr wParam,
        IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        const uint nearestMonitor = 2;
        if (message != wmGetMinMaxInfo || lParam == IntPtr.Zero) return IntPtr.Zero;
        IntPtr hMonitor = MonitorFromWindow(hwnd, nearestMonitor);
        var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(hMonitor, ref info)) return IntPtr.Zero;

        double scaleX = 1.0;
        double scaleY = 1.0;
        try
        {
            if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 &&
                dpiX > 0 && dpiY > 0)
            {
                scaleX = dpiX / 96.0;
                scaleY = dpiY / 96.0;
            }
        }
        catch
        {
            // Fallback to 96 DPI if GetDpiForMonitor is unavailable
        }

        var bounds = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        bounds.MaxPosition = new(info.RcWork.Left - info.RcMonitor.Left, info.RcWork.Top - info.RcMonitor.Top);
        bounds.MaxSize = new(info.RcWork.Right - info.RcWork.Left, info.RcWork.Bottom - info.RcWork.Top);
        var (minTrackW, minTrackH) = ComputeMinTrackSize(scaleX, scaleY);
        bounds.MinTrackSize = new(
            Math.Max(bounds.MinTrackSize.X, minTrackW),
            Math.Max(bounds.MinTrackSize.Y, minTrackH));
        Marshal.StructureToPtr(bounds, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    public static (int Width, int Height) ComputeMinTrackSize(double dpiScaleX, double dpiScaleY)
    {
        double sx = NormalizeScale(dpiScaleX);
        double sy = NormalizeScale(dpiScaleY);
        return ((int)Math.Ceiling(MinWidth * sx), (int)Math.Ceiling(MinHeight * sy));
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", EntryPoint = "IsWindowArranged", ExactSpelling = true)]
    private static extern bool IsWindowArrangedNative(IntPtr hwnd);

    // Windows Snap leaves WPF's WindowState at Normal, even for a full-height tile.
    internal static bool IsWindowArranged(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) &&
        IsWindowArrangedNative(hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public static ScreenRect ClampToWorkAreas(
        double? savedLeft,
        double? savedTop,
        double savedWidth,
        double savedHeight,
        IReadOnlyList<ScreenRect> workAreas,
        ScreenRect primaryWorkArea)
    {
        var areas = workAreas.Count > 0 ? workAreas : [primaryWorkArea];

        var width = double.IsFinite(savedWidth) && savedWidth >= MinWidth ? savedWidth : WindowStateData.DefaultWidth;
        var height = double.IsFinite(savedHeight) && savedHeight >= MinHeight ? savedHeight : WindowStateData.DefaultHeight;

        // First launch: place neatly near right side of primary work area
        if (savedLeft is null || savedTop is null || !double.IsFinite(savedLeft.Value) || !double.IsFinite(savedTop.Value))
        {
            width = Math.Min(width, Math.Max(MinWidth, primaryWorkArea.Width - 32));
            height = Math.Min(height, Math.Max(MinHeight, primaryWorkArea.Height - 32));
            var defaultLeft = primaryWorkArea.Right - width - 24;
            var defaultTop = primaryWorkArea.Top + Math.Max(24, (primaryWorkArea.Height - height) / 2.0);
            return new ScreenRect(
                Math.Max(primaryWorkArea.Left, defaultLeft),
                Math.Max(primaryWorkArea.Top, defaultTop),
                width,
                height);
        }

        var candidate = new ScreenRect(savedLeft.Value, savedTop.Value, width, height);

        ScreenRect targetArea = primaryWorkArea;
        double bestArea = 0;
        foreach (var area in areas)
        {
            var overlap = ComputeOverlapArea(candidate, area);
            if (overlap > bestArea)
            {
                bestArea = overlap;
                targetArea = area;
            }
        }

        var clampedWidth = Math.Min(width, Math.Max(MinWidth, targetArea.Width));
        var clampedHeight = Math.Min(height, Math.Max(MinHeight, targetArea.Height));

        var maxLeft = Math.Max(targetArea.Left, targetArea.Right - clampedWidth);
        var maxTop = Math.Max(targetArea.Top, targetArea.Bottom - clampedHeight);

        var clampedLeft = Math.Clamp(candidate.Left, targetArea.Left, maxLeft);
        var clampedTop = Math.Clamp(candidate.Top, targetArea.Top, maxTop);

        return new ScreenRect(clampedLeft, clampedTop, clampedWidth, clampedHeight);
    }

    public static ClampedWindowBounds ClampToMonitors(
        WindowStateData state,
        IReadOnlyList<MonitorWorkArea> monitors)
    {
        var list = monitors.Count > 0
            ? monitors
            : [new MonitorWorkArea(new ScreenRect(0, 0, 1920, 1040), 1.0, 1.0, true)];

        var primary = list.FirstOrDefault(m => m.IsPrimary);
        if (primary.PhysicalWorkArea.Width <= 0)
        {
            primary = list[0];
        }

        double dipWidth = double.IsFinite(state.Width) && state.Width >= MinWidth
            ? state.Width
            : WindowStateData.DefaultWidth;
        double dipHeight = double.IsFinite(state.Height) && state.Height >= MinHeight
            ? state.Height
            : WindowStateData.DefaultHeight;

        bool hasPhysical = state.PhysicalLeft is double pLeft && double.IsFinite(pLeft) &&
                           state.PhysicalTop is double pTop && double.IsFinite(pTop);
        bool hasLegacyDip = state.Left is double lLeft && double.IsFinite(lLeft) &&
                            state.Top is double lTop && double.IsFinite(lTop);

        // First launch: place neatly near right edge of primary monitor in primary's physical pixels
        if (!hasPhysical && !hasLegacyDip)
        {
            double sx = NormalizeScale(primary.DpiScaleX);
            double sy = NormalizeScale(primary.DpiScaleY);
            var wa = primary.PhysicalWorkArea;

            double maxDipW = Math.Max(MinWidth, wa.Width / sx - 32);
            double maxDipH = Math.Max(MinHeight, wa.Height / sy - 32);
            double finalDipW = Math.Min(dipWidth, maxDipW);
            double finalDipH = Math.Min(dipHeight, maxDipH);

            double physW = Math.Round(finalDipW * sx);
            double physH = Math.Round(finalDipH * sy);
            double marginX = Math.Round(24 * sx);
            double marginY = Math.Round(24 * sy);

            double physLeft = Math.Max(wa.Left, wa.Right - physW - marginX);
            double physTop = Math.Max(wa.Top, wa.Top + Math.Max(marginY, Math.Round((wa.Height - physH) / 2.0)));

            return new ClampedWindowBounds(
                new ScreenRect(physLeft / sx, physTop / sy, finalDipW, finalDipH),
                new ScreenRect(physLeft, physTop, physW, physH),
                sx,
                sy);
        }

        // Project saved position into physical virtual-screen coordinates
        double savedScaleX = NormalizeScale(state.SavedDpiScaleX ?? primary.DpiScaleX);
        double savedScaleY = NormalizeScale(state.SavedDpiScaleY ?? primary.DpiScaleY);

        double candPhysLeft = hasPhysical ? state.PhysicalLeft!.Value : Math.Round(state.Left!.Value * savedScaleX);
        double candPhysTop = hasPhysical ? state.PhysicalTop!.Value : Math.Round(state.Top!.Value * savedScaleY);
        double candPhysW = Math.Round(dipWidth * savedScaleX);
        double candPhysH = Math.Round(dipHeight * savedScaleY);
        var candidatePhys = new ScreenRect(candPhysLeft, candPhysTop, candPhysW, candPhysH);

        // Find the monitor whose physical work area overlaps most with the saved physical rect
        MonitorWorkArea target = primary;
        double bestOverlap = 0;
        foreach (var mon in list)
        {
            var overlap = ComputeOverlapArea(candidatePhys, mon.PhysicalWorkArea);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                target = mon;
            }
        }

        double targetSx = NormalizeScale(target.DpiScaleX);
        double targetSy = NormalizeScale(target.DpiScaleY);
        var targetWa = target.PhysicalWorkArea;

        double targetDipW = Math.Min(dipWidth, Math.Max(MinWidth, targetWa.Width / targetSx));
        double targetDipH = Math.Min(dipHeight, Math.Max(MinHeight, targetWa.Height / targetSy));
        double finalPhysW = Math.Min(targetWa.Width, Math.Round(targetDipW * targetSx));
        double finalPhysH = Math.Min(targetWa.Height, Math.Round(targetDipH * targetSy));

        double maxPhysLeft = Math.Max(targetWa.Left, targetWa.Right - finalPhysW);
        double maxPhysTop = Math.Max(targetWa.Top, targetWa.Bottom - finalPhysH);

        double finalPhysLeft = Math.Clamp(candPhysLeft, targetWa.Left, maxPhysLeft);
        double finalPhysTop = Math.Clamp(candPhysTop, targetWa.Top, maxPhysTop);

        return new ClampedWindowBounds(
            new ScreenRect(finalPhysLeft / targetSx, finalPhysTop / targetSy, finalPhysW / targetSx, finalPhysH / targetSy),
            new ScreenRect(finalPhysLeft, finalPhysTop, finalPhysW, finalPhysH),
            targetSx,
            targetSy);
    }

    public static IReadOnlyList<MonitorWorkArea> GetCurrentMonitors()
    {
        var monitors = new List<MonitorWorkArea>();

        try
        {
            EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMonitor, IntPtr _, ref NativeRect _, IntPtr _) =>
                {
                    var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfo(hMonitor, ref info))
                    {
                        double scaleX = 1.0;
                        double scaleY = 1.0;
                        try
                        {
                            if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 &&
                                dpiX > 0 && dpiY > 0)
                            {
                                scaleX = dpiX / 96.0;
                                scaleY = dpiY / 96.0;
                            }
                        }
                        catch
                        {
                            // Fallback to 96 DPI if GetDpiForMonitor is unavailable
                        }

                        var wa = info.RcWork;
                        monitors.Add(new MonitorWorkArea(
                            new ScreenRect(wa.Left, wa.Top, wa.Right - wa.Left, wa.Bottom - wa.Top),
                            scaleX,
                            scaleY,
                            (info.DwFlags & MonitorInfoPrimary) != 0));
                    }
                    return true;
                },
                IntPtr.Zero);
        }
        catch
        {
            // Fallback below
        }

        if (monitors.Count == 0)
        {
            var wa = SystemParameters.WorkArea;
            monitors.Add(new MonitorWorkArea(new ScreenRect(wa.Left, wa.Top, wa.Width, wa.Height), 1.0, 1.0, true));
        }

        return monitors;
    }

    public static ClampedWindowBounds ClampToCurrentMonitors(WindowStateData state) =>
        ClampToMonitors(state, GetCurrentMonitors());

    public static ScreenRect ClampToCurrentScreens(
        double? savedLeft,
        double? savedTop,
        double savedWidth,
        double savedHeight,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0)
    {
        var tempState = new WindowStateData
        {
            Left = savedLeft,
            Top = savedTop,
            Width = savedWidth,
            Height = savedHeight,
            SavedDpiScaleX = dpiScaleX > 0 ? dpiScaleX : null,
            SavedDpiScaleY = dpiScaleY > 0 ? dpiScaleY : null
        };
        return ClampToCurrentMonitors(tempState).DipBounds;
    }

    public static bool TryGetWindowPhysicalRect(IntPtr hwnd, out ScreenRect rect)
    {
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var native))
        {
            rect = new ScreenRect(native.Left, native.Top, native.Right - native.Left, native.Bottom - native.Top);
            return true;
        }

        rect = default;
        return false;
    }

    public static bool ApplyWindowPhysicalBounds(IntPtr hwnd, ScreenRect physicalBounds)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        return SetWindowPos(
            hwnd,
            IntPtr.Zero,
            (int)Math.Round(physicalBounds.Left),
            (int)Math.Round(physicalBounds.Top),
            (int)Math.Round(physicalBounds.Width),
            (int)Math.Round(physicalBounds.Height),
            SwpNoZOrder | SwpNoActivate);
    }

    public static long ComputeToolWindowExStyle(long currentExStyle) =>
        (currentExStyle | WsExToolWindow) & ~WsExAppWindow;

    public static long GetWindowExStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return 0;
        }

        return IntPtr.Size == 8
            ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64()
            : GetWindowLong32(hwnd, GwlExStyle);
    }

    /// <summary>
    /// Ensures WS_EX_TOOLWINDOW is set and WS_EX_APPWINDOW is cleared, then forces a shell frame refresh
    /// so the window stays hidden from Taskbar, Alt+Tab, and Win+Tab (Task View).
    /// </summary>
    public static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        long current = GetWindowExStyle(hwnd);
        long updated = ComputeToolWindowExStyle(current);

        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(updated));
        }
        else
        {
            SetWindowLong32(hwnd, GwlExStyle, unchecked((int)updated));
        }

        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    /// <summary>
    /// Requests crisp square window corners on Windows 11 (no-op on older Windows versions).
    /// </summary>
    public static void ApplySquareWindowCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int preference = DwmwcpDoNotRound;
        try
        {
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch
        {
            // Older Windows versions without DWMWA_WINDOW_CORNER_PREFERENCE already render square corners.
        }
    }

    internal static void RaiseWithoutActivation(IntPtr hwnd) =>
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    public static void TrySetForeground(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    /// <summary>
    /// Returns true if any non-shell visible application window sits above hwnd in Z-order and overlaps its bounds.
    /// </summary>
    public static bool IsWindowOccluded(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var myNative))
        {
            return false;
        }

        var myRect = new ScreenRect(
            myNative.Left,
            myNative.Top,
            myNative.Right - myNative.Left,
            myNative.Bottom - myNative.Top);

        if (myRect.Width <= 0 || myRect.Height <= 0)
        {
            return false;
        }

        var classBuf = new System.Text.StringBuilder(128);
        IntPtr cur = GetWindow(hwnd, GwHwndPrev);
        int safety = 0;

        while (cur != IntPtr.Zero && safety++ < 512)
        {
            if (IsWindowVisible(cur) && !IsIconic(cur))
            {
                bool cloaked = DwmGetWindowAttribute(cur, DwmwaCloaked, out int cloakedVal, sizeof(int)) == 0 && cloakedVal != 0;
                if (!cloaked)
                {
                    long exStyle = GetWindowExStyle(cur);
                    bool isToolWindow = (exStyle & WsExToolWindow) != 0;
                    if (!isToolWindow)
                    {
                        classBuf.Clear();
                        GetClassName(cur, classBuf, classBuf.Capacity);
                        string cls = classBuf.ToString();
                        if (!ShellIgnoreClasses.Contains(cls) && GetWindowRect(cur, out var otherNative))
                        {
                            var otherRect = new ScreenRect(
                                otherNative.Left,
                                otherNative.Top,
                                otherNative.Right - otherNative.Left,
                                otherNative.Bottom - otherNative.Top);

                            if (ComputeOverlapArea(myRect, otherRect) > 100.0)
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            cur = GetWindow(cur, GwHwndPrev);
        }

        return false;
    }

    private static double NormalizeScale(double scale) =>
        double.IsFinite(scale) && scale is >= 0.5 and <= 6.0 ? scale : 1.0;

    internal static double ComputeOverlapArea(ScreenRect a, ScreenRect b)
    {
        var overlapW = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var overlapH = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        if (overlapW <= 0 || overlapH <= 0)
        {
            return 0;
        }
        return overlapW * overlapH;
    }
}
