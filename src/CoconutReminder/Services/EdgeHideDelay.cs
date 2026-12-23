namespace CoconutReminder.Services;

internal sealed class EdgeHideDelay
{
    private const int LeaveDelayMs = 450;
    private long _hideAfter;

    // When explicitly opened from the tray the pointer may be on a different monitor.
    internal void Reset(long now, bool explicitOpen = false) =>
        _hideAfter = now + (explicitOpen ? 2500 : LeaveDelayMs);

    internal bool ShouldHide(long now, ScreenRect bounds, int x, int y, bool busy)
    {
        if (busy || (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom))
        {
            Reset(now);
            return false;
        }
        return now >= _hideAfter;
    }
}
