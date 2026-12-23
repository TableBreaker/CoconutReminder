namespace CoconutReminder.Services;

internal enum DockEdge { Left, Top, Right, Bottom }

// Bounds and Strip are in virtual-screen pixels. Only the snap distance and grip size use DIPs.
internal readonly record struct EdgeDock(DockEdge Edge, ScreenRect Bounds, ScreenRect Strip)
{
    private const double SnapDistance = 12;
    private const double MaxOvershoot = 48;
    private const double StripThickness = 4;

    internal static EdgeDock? Find(ScreenRect window, IReadOnlyList<MonitorWorkArea> monitors)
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

        double sx = target.DpiScaleX > 0 ? target.DpiScaleX : 1;
        double sy = target.DpiScaleY > 0 ? target.DpiScaleY : 1;
        (DockEdge Edge, double Gap)[] edges =
        [
            (DockEdge.Left, (window.Left - work.Left) / sx),
            (DockEdge.Right, (work.Right - window.Right) / sx),
            (DockEdge.Top, (window.Top - work.Top) / sy),
            (DockEdge.Bottom, (work.Bottom - window.Bottom) / sy)
        ];

        // Allow dragging a title bar past the edge, but don't pull a window off a second screen.
        double overshoot = overlappingMonitors > 1 ? SnapDistance : MaxOvershoot;
        if (edges.Any(e => e.Gap < -overshoot)) return null;
        var nearest = edges.MinBy(e => e.Gap <= SnapDistance ? Math.Abs(e.Gap) : double.PositiveInfinity);
        if (nearest.Gap > SnapDistance) return null;

        var bounds = window with
        {
            Left = nearest.Edge switch
            {
                DockEdge.Left => work.Left,
                DockEdge.Right => work.Right - window.Width,
                _ => Math.Clamp(window.Left, work.Left, work.Right - window.Width)
            },
            Top = nearest.Edge switch
            {
                DockEdge.Top => work.Top,
                DockEdge.Bottom => work.Bottom - window.Height,
                _ => Math.Clamp(window.Top, work.Top, work.Bottom - window.Height)
            }
        };
        double stripWidth = Math.Max(1, Math.Round(StripThickness * sx));
        double stripHeight = Math.Max(1, Math.Round(StripThickness * sy));
        var strip = nearest.Edge switch
        {
            DockEdge.Left => bounds with { Width = stripWidth },
            DockEdge.Right => bounds with { Left = bounds.Right - stripWidth, Width = stripWidth },
            DockEdge.Top => bounds with { Height = stripHeight },
            _ => bounds with { Top = bounds.Bottom - stripHeight, Height = stripHeight }
        };
        return new EdgeDock(nearest.Edge, bounds, strip);
    }
}
