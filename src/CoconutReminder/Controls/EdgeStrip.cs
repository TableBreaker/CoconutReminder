using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CoconutReminder.Services;

namespace CoconutReminder.Controls;

// A separate, non-activating strip lets WPF really hide the board (and pause its
// rendering) without moving a full-size window onto an adjacent monitor.
internal sealed class EdgeStrip : IDisposable
{
    private readonly HwndSource _source;
    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(100) };

    internal EdgeStrip(EdgeDock dock, Action reveal)
    {
        bool vertical = dock.Edge is DockEdge.Left or DockEdge.Right;
        var grip = new Border
        {
            Background = UiHelpers.FreezeBrush("#CCB89A"),
            Child = new Border
            {
                Width = vertical ? 2 : 44,
                Height = vertical ? 44 : 2,
                CornerRadius = new CornerRadius(1),
                Background = UiHelpers.FreezeBrush("#705941")
            }
        };
        // Don't open just because the pointer crossed the edge between two screens.
        grip.MouseEnter += (_, _) => _hover.Start();
        grip.MouseLeave += (_, _) => _hover.Stop();
        _hover.Tick += (_, _) =>
        {
            _hover.Stop();
            if (grip.IsMouseOver) reveal();
        };

        const int popup = unchecked((int)0x80000000), visible = 0x10000000;
        const int noActivate = 0x08000000, topmost = 0x00000008;
        var strip = dock.Strip;
        var parameters = new HwndSourceParameters("CoconutReminder", (int)strip.Width, (int)strip.Height)
        {
            PositionX = (int)strip.Left,
            PositionY = (int)strip.Top,
            WindowStyle = popup | visible,
            ExtendedWindowStyle = noActivate | topmost | (int)WindowBoundsHelper.WsExToolWindow
        };
        _source = new HwndSource(parameters) { RootVisual = grip };
        WindowBoundsHelper.ApplySquareWindowCorners(_source.Handle);
    }

    public void Dispose()
    {
        _hover.Stop();
        _source.Dispose();
    }
}
