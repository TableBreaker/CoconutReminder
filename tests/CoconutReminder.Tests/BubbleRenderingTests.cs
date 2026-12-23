using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CoconutReminder.Controls;
using CoconutReminder.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class BubbleRenderingTests
{
    [STATestMethod]
    public void NaturalRest_RestoresSharpTextWithoutHoverAndWakesOnMovement()
    {
        var bubble = new BubbleControl();
        bubble.BindTask(new TaskItem { Id = "still", Name = "Review", IsSuspended = true });
        bubble.SetDiameter(64);
        var body = new BubblePhysicsBody { Id = "still", Visual = bubble, X = 112.39, Y = 125.33,
            CurrentDiameter = 64, TargetDiameter = 64 };
        var face = (Grid)bubble.FindName("BubbleFace");
        var translation = (TranslateTransform)bubble.FindName("BubbleTranslate");
        void Present(double dx) => body.PresentPosition(body.X + dx, body.Y, 1.0 / 60, 1.25, 1.25);

        Present(0);
        var cache = (BitmapCache)face.CacheMode;
        Assert.IsNotNull(cache);
        for (int i = 0; i < 14; i++) Present(i % 2 * 0.02);
        Assert.IsFalse(body.IsHovered);
        Assert.IsNull(face.CacheMode);
        Assert.AreEqual(100, translation.X * 1.25, 1e-8);
        Assert.AreEqual(112.39, body.X);

        Present(0.05);
        Assert.IsNull(face.CacheMode);
        Assert.AreEqual(100, translation.X * 1.25, 1e-8);
        body.PresentPosition(body.X, body.Y, 0, 1.5, 1.5);
        Assert.IsNull(face.CacheMode);
        Assert.AreEqual(Math.Round(translation.X * 1.5), translation.X * 1.5, 1e-8);
        Present(0.25);
        Assert.AreSame(cache, face.CacheMode);
        Assert.AreEqual(112.39 + 0.25 - 32, translation.X, 1e-8);
    }

    [STATestMethod]
    public void SlowDrift_UsesCumulativeTravelToAvoidSwitchingCacheEveryFewFrames()
    {
        var visual = new BubbleControl();
        var face = (Grid)visual.FindName("BubbleFace");
        var body = new BubblePhysicsBody { Id = "drifting", Visual = visual };
        foreach (int hz in new[] { 60, 240 })
        {
            for (int i = 0; i < hz; i++)
            {
                body.PresentPosition(100 + 0.5 * i / hz, 100, 1.0 / hz, 1.25, 1.25);
                Assert.IsNotNull(face.CacheMode);
            }
        }
    }

    [STATestMethod]
    public void HoverZoom_AlignsTheScaledVisualToPhysicalPixels()
    {
        var canvas = new Canvas();
        var bubble = new BubbleControl();
        canvas.Children.Add(bubble);
        bubble.SetScale(1.05);
        canvas.Measure(new Size(400, 520));
        canvas.Arrange(new Rect(0, 0, 400, 520));
        bubble.SetPosition(176.34, 201.92, 1.25, 1.25, snapToDevicePixels: true);
        canvas.UpdateLayout();
        var origin = bubble.TranslatePoint(new Point(0, 0), canvas);
        Assert.AreEqual(Math.Round(origin.X * 1.25), origin.X * 1.25, 1e-8);
        Assert.AreEqual(Math.Round(origin.Y * 1.25), origin.Y * 1.25, 1e-8);
    }

    [STATestMethod]
    public void Moving_CachesTheFaceSeparatelyFromAnimatedLayersAndRestoresNativeHover()
    {
        var bubble = new BubbleControl();
        bubble.BindTask(new TaskItem { Id = "build", Name = "构建资源" });
        bubble.SetPosition(120.25, 121.75);
        var face = (Grid)bubble.FindName("BubbleFace");
        var cache = (BitmapCache)face.CacheMode;
        Assert.IsFalse(cache.EnableClearType);
        Assert.IsFalse(cache.SnapsToDevicePixels);
        Assert.IsNull(bubble.CacheMode);
        foreach (var name in new[] { "BubbleBody", "TrackRing", "ActiveContent", "SuspendedContent", "ArchiveOverlay" })
            Assert.IsTrue(face.IsAncestorOf((Visual)bubble.FindName(name)), name);
        foreach (var name in new[] { "GlowRing", "TagGlowRing", "ProgressArc" })
            Assert.IsFalse(face.IsAncestorOf((Visual)bubble.FindName(name)), name);

        bubble.UpdateFrameAnimation(1.0 / 60, 1, DateTimeOffset.UtcNow);
        bubble.SetPosition(120.375, 121.75);
        Assert.AreSame(cache, face.CacheMode);
        var translation = (TranslateTransform)bubble.FindName("BubbleTranslate");
        Assert.AreEqual(120.375 - bubble.Diameter / 2, translation.X, 1e-8);

        bubble.SetPosition(120.375, 121.75, 1.25, 1.25, snapToDevicePixels: true);
        Assert.IsNull(face.CacheMode);
        Assert.AreEqual(Math.Round(translation.X * 1.25), translation.X * 1.25, 1e-8);
        bubble.SetPosition(120.5, 121.75);
        Assert.AreSame(cache, face.CacheMode);
    }

    [STATestMethod]
    public void Moving_CacheScaleFollowsMonitorDpiRelativeToSystemDpi()
    {
        var bubble = new BubbleControl();
        var systemDpi = VisualTreeHelper.GetDpi(bubble);
        bubble.SetPosition(110, 110);
        var face = (Grid)bubble.FindName("BubbleFace");
        Assert.AreEqual(1d, ((BitmapCache)face.CacheMode).RenderAtScale);

        // SetRootDpi can alter the first entry in WPF's process-wide DPI table on headless test hosts.
        bubble.UpdateCacheScale(1.25);
        Assert.AreEqual(1.25, ((BitmapCache)face.CacheMode).RenderAtScale * systemDpi.DpiScaleX, 1e-8);
        bubble.SetPosition(110, 110, 1.25, 1.25, snapToDevicePixels: true);
        bubble.UpdateCacheScale(2);
        Assert.IsNull(face.CacheMode);
        bubble.SetPosition(110, 110);
        Assert.AreEqual(2d, ((BitmapCache)face.CacheMode).RenderAtScale * systemDpi.DpiScaleX, 1e-8);
    }
}
