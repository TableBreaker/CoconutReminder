namespace CoconutReminder.Services;

// Bounds and Strip are in virtual-screen pixels. Only the snap distance and grip size use DIPs.
internal readonly record struct EdgeDock(ScreenRect Bounds, ScreenRect Strip)
{
    private const double SnapDistance = 12;
    private const double MaxOvershoot = 48;
    private const double StripThickness = 4;

    internal static EdgeDock? Find(ScreenRect window, IReadOnlyList<MonitorWorkArea> monitors, bool restoring = false)
    {
        window = new ScreenRect(Math.Round(window.Left), Math.Round(window.Top),
            Math.Round(window.Width), Math.Round(window.Height));
        MonitorWorkArea target = default;
        int overlappingMonitors = 0;
        double best = 0;
        foreach (var monitor in monitors)
        {
            double overlap = WindowBoundsHelper.ComputeOverlapArea(window, monitor.PhysicalWorkArea);
            if (overlap <= 0) continue;
            overlappingMonitors++;
            if (overlap > best)
            {
                target = monitor;
                best = overlap;
            }
        }

        var work = target.PhysicalWorkArea;
        if (best == 0 || window.Width > work.Width || window.Height > work.Height) return null;

        // Older versions saved side-by-side tiles as docked. A newly created HWND
        // has lost the Snap flag, so ignore that stale hint only during startup.
        if (restoring && window.Top == work.Top && window.Bottom == work.Bottom &&
            (window.Left == work.Left || window.Right == work.Right)) return null;

        double sx = target.DpiScaleX > 0 ? target.DpiScaleX : 1;
        double sy = target.DpiScaleY > 0 ? target.DpiScaleY : 1;
        // Only the top edge triggers docking. Keep the existing cross-monitor guard.
        double overshoot = overlappingMonitors > 1 ? SnapDistance : MaxOvershoot;
        double topGap = (window.Top - work.Top) / sy;
        if (topGap < -overshoot || topGap > SnapDistance) return null;
        if (window.Left < work.Left - overshoot * sx || window.Right > work.Right + overshoot * sx)
            return null;

        var bounds = window with
        {
            Left = Math.Clamp(window.Left, work.Left, work.Right - window.Width),
            Top = work.Top
        };
        double stripHeight = Math.Max(1, Math.Round(StripThickness * sy));
        return new EdgeDock(bounds, bounds with { Height = stripHeight });
    }
}
