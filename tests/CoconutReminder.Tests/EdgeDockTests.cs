using CoconutReminder.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class EdgeDockTests
{
    private static readonly MonitorWorkArea Primary = new(new(0, 0, 1920, 1040), 1, 1, true);
    private static readonly MonitorWorkArea Secondary = new(new(-2560, 0, 2560, 1400), 1.25, 1.25, false);

    [TestMethod]
    public void HideDelay_ReenteringOrInteractingRestartsTheDelay()
    {
        var delay = new EdgeHideDelay();
        var bounds = new ScreenRect(-500, 100, 500, 825);
        delay.Reset(0);
        Assert.IsFalse(delay.ShouldHide(300, bounds, 0, 100, false));
        Assert.IsFalse(delay.ShouldHide(400, bounds, -500, 100, false));
        Assert.IsFalse(delay.ShouldHide(800, bounds, -1, 925, false));
        Assert.IsFalse(delay.ShouldHide(900, bounds, 25, 50, true));
        Assert.IsFalse(delay.ShouldHide(1300, bounds, 25, 50, false));
        Assert.IsTrue(delay.ShouldHide(1350, bounds, 25, 50, false));
    }

    [TestMethod]
    public void HideDelay_TrayOpenAllowsTimeToReachWindowUntilPointerEnters()
    {
        var delay = new EdgeHideDelay();
        var bounds = new ScreenRect(0, 0, 400, 660);
        delay.Reset(0, explicitOpen: true);
        Assert.IsFalse(delay.ShouldHide(1600, bounds, 1900, 1040, false));
        Assert.IsTrue(delay.ShouldHide(2500, bounds, 1900, 1040, false));
        delay.Reset(3000, explicitOpen: true);
        Assert.IsFalse(delay.ShouldHide(3100, bounds, 399, 659, false));
        Assert.IsTrue(delay.ShouldHide(3550, bounds, 400, 659, false));
    }

    [TestMethod]
    public void Snap_OnlyTopTriggersAndPreservesWindowSize()
    {
        var expected = new EdgeDock(new(300, 0, 400, 660), new(300, 0, 400, 4));
        Assert.AreEqual<EdgeDock?>(expected, EdgeDock.Find(new(300, 12, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(expected, EdgeDock.Find(new(300, -48, 400, 660), [Primary]));
        Assert.IsNull(EdgeDock.Find(new(300, 13, 400, 660), [Primary]));
    }

    [DataTestMethod]
    [DataRow(0, 150)]
    [DataRow(12, 150)]
    [DataRow(1520, 150)]
    [DataRow(1524, 150)]
    [DataRow(300, 380)]
    [DataRow(300, 386)]
    [DataRow(0, 380)]
    [DataRow(1520, 380)]
    public void SidesBottomAndLowerCorners_DoNotDock(int left, int top)
    {
        Assert.IsNull(EdgeDock.Find(new(left, top, 400, 660), [Primary]));
    }

    [TestMethod]
    public void TopCorners_AlwaysUseHorizontalStripAndClampOvershoot()
    {
        var left = new EdgeDock(new(0, 0, 400, 660), new(0, 0, 400, 4));
        Assert.AreEqual<EdgeDock?>(left, EdgeDock.Find(new(0, 0, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(left, EdgeDock.Find(new(-10, 3, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(new(1520, 0, 400, 660), new(1520, 0, 400, 4)),
            EdgeDock.Find(new(1521, 12, 400, 660), [Primary]));
    }

    [TestMethod]
    public void Top_UsesWorkAreaBelowTaskbar()
    {
        var monitor = new MonitorWorkArea(new(0, 40, 1920, 1040), 1, 1, true);
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(new(300, 40, 400, 660), new(300, 40, 400, 4)),
            EdgeDock.Find(new(300, 52, 400, 660), [monitor]));
        Assert.IsNull(EdgeDock.Find(new(0, 53, 400, 660), [monitor]));
    }

    [TestMethod]
    public void MixedDpi_UsesLargestOverlapForThresholdAndStripThickness()
    {
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(new(-500, 0, 500, 825), new(-500, 0, 500, 5)),
            EdgeDock.Find(new(-485, 15, 500, 825), [Primary, Secondary]));
        Assert.IsNull(EdgeDock.Find(new(-500, 16, 500, 825), [Primary, Secondary]));
        Assert.IsNull(EdgeDock.Find(new(-2560, 250, 500, 825), [Primary, Secondary]));
    }

    [TestMethod]
    public void SpanningTwoMonitors_DoesNotSnapEvenWhenFlushWithTop()
    {
        Assert.IsNull(EdgeDock.Find(new(-484, 0, 500, 825), [Primary, Secondary]));
        Assert.IsNull(EdgeDock.Find(new(-200, 0, 400, 660), [Primary, Secondary]));
        var above = new MonitorWorkArea(new(0, -1080, 1920, 1080), 1, 1, false);
        Assert.IsNull(EdgeDock.Find(new(300, -13, 400, 660), [Primary, above]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(new(300, -1080, 400, 660), new(300, -1080, 400, 4)),
            EdgeDock.Find(new(300, -1070, 400, 660), [Primary, above]));
    }

    [TestMethod]
    public void Restore_IgnoresOldDockFlagForFullHeightSideTilesOnly()
    {
        var left = new MonitorWorkArea(new(-2560, 0, 2560, 1380), 1.25, 1.25, false);
        var tile = new ScreenRect(-2560, 0, 902, 1380);
        Assert.IsNull(EdgeDock.Find(tile, [left, Primary], restoring: true));
        Assert.IsNull(EdgeDock.Find(new(960, 0, 960, 1040), [Primary], restoring: true));

        // A new, deliberate top-edge drag can dock the same normal window.
        Assert.IsNotNull(EdgeDock.Find(tile, [left, Primary]));
        Assert.IsNotNull(EdgeDock.Find(tile with { Height = 825 }, [left, Primary], restoring: true));
        Assert.IsNotNull(EdgeDock.Find(new(300, 0, 400, 1040), [Primary], restoring: true));
    }

    [TestMethod]
    public void OutsideSnapRangeOrUnableToFit_LeavesWindowAlone()
    {
        Assert.IsNull(EdgeDock.Find(new(13, 150, 400, 660), [Primary]));
        Assert.IsNull(EdgeDock.Find(new(300, -49, 400, 660), [Primary]));
        Assert.IsNull(EdgeDock.Find(new(0, 0, 400, 1050), [Primary]));
        Assert.IsNull(EdgeDock.Find(new(0, 0, 400, 660), []));
    }
}
