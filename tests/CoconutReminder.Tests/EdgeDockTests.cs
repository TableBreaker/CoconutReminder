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
    public void Snap_PreservesSizeAndPlacesStripInsideEachWorkAreaEdge()
    {
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Left, new(0, 150, 400, 660), new(0, 150, 4, 660)),
            EdgeDock.Find(new(12, 150, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Right, new(1520, 150, 400, 660), new(1916, 150, 4, 660)),
            EdgeDock.Find(new(1524, 150, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Top, new(300, 0, 400, 660), new(300, 0, 400, 4)),
            EdgeDock.Find(new(300, -48, 400, 660), [Primary]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Bottom, new(300, 380, 400, 660), new(300, 1036, 400, 4)),
            EdgeDock.Find(new(300, 386, 400, 660), [Primary]));
    }

    [TestMethod]
    public void Corner_ChoosesClosestEdgeAndClampsPerpendicularOvershoot()
    {
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Top, new(0, 0, 400, 660), new(0, 0, 400, 4)),
            EdgeDock.Find(new(-10, 3, 400, 660), [Primary]));
        Assert.AreEqual(DockEdge.Left, EdgeDock.Find(new(0, 0, 400, 660), [Primary])?.Edge);
    }

    [TestMethod]
    public void MixedDpi_UsesLargestOverlapForThresholdAndStripThickness()
    {
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Right, new(-500, 250, 500, 825), new(-5, 250, 5, 825)),
            EdgeDock.Find(new(-485, 250, 500, 825), [Primary, Secondary]));
        Assert.AreEqual<EdgeDock?>(
            new EdgeDock(DockEdge.Left, new(-2560, 250, 500, 825), new(-2560, 250, 5, 825)),
            EdgeDock.Find(new(-2545, 250, 500, 825), [Primary, Secondary]));
        Assert.IsNull(EdgeDock.Find(new(-2544, 250, 500, 825), [Primary, Secondary]));
    }

    [TestMethod]
    public void SpanningTwoMonitors_DoesNotSnapEvenWhenFlushWithTop()
    {
        Assert.IsNull(EdgeDock.Find(new(-484, 0, 500, 825), [Primary, Secondary]));
        Assert.IsNull(EdgeDock.Find(new(-200, 0, 400, 660), [Primary, Secondary]));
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
