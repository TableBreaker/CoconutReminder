using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Controls;
using CoconutReminder.Models;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class BubblePhysicsEngineTests
{
    private sealed class FakeBubbleVisual : IBubbleVisual
    {
        public TaskItem TaskData { get; private set; } = new();
        public double Opacity { get; set; } = 1.0;
        public double Diameter { get; private set; } = 132;
        public double LastX { get; private set; }
        public double LastY { get; private set; }
        public bool LastSnapToDevicePixels { get; private set; }
        public double LastScale { get; private set; } = 1.0;
        public int PositionUpdateCount { get; private set; }
        public int FrameAnimationCount { get; private set; }
        public BubbleTaskStatus? ArchivedWithStatus { get; private set; }

        public void BindTask(TaskItem item) => TaskData = item.Clone();
        public void SetDiameter(double diameter) => Diameter = diameter;

        public void SetPosition(
            double centerX,
            double centerY,
            double dpiScaleX = 1.0,
            double dpiScaleY = 1.0,
            bool snapToDevicePixels = false)
        {
            LastX = centerX;
            LastY = centerY;
            LastSnapToDevicePixels = snapToDevicePixels;
            PositionUpdateCount++;
        }

        public void SetScale(double scale) => LastScale = scale;

        public void UpdateFrameAnimation(double dtSeconds, double phaseRad, DateTimeOffset nowUtc)
        {
            FrameAnimationCount++;
        }

        public void EnterArchivingVisual(BubbleTaskStatus terminalStatus)
        {
            ArchivedWithStatus = terminalStatus;
        }
    }

    [TestMethod]
    public void ClampDeltaTime_GuardsTinyHugeAndNonFiniteIntervals()
    {
        Assert.AreEqual(0.0, BubblePhysicsEngine.ClampDeltaTime(0.0));
        Assert.AreEqual(0.0, BubblePhysicsEngine.ClampDeltaTime(-0.01));
        Assert.AreEqual(0.0, BubblePhysicsEngine.ClampDeltaTime(0.0001));
        Assert.AreEqual(0.0, BubblePhysicsEngine.ClampDeltaTime(double.NaN));
        Assert.AreEqual(0.0, BubblePhysicsEngine.ClampDeltaTime(double.PositiveInfinity));

        Assert.AreEqual(1.0 / 240.0, BubblePhysicsEngine.ClampDeltaTime(1.0 / 240.0), 1e-9);
        Assert.AreEqual(1.0 / 144.0, BubblePhysicsEngine.ClampDeltaTime(1.0 / 144.0), 1e-9);
        Assert.AreEqual(1.0 / 60.0, BubblePhysicsEngine.ClampDeltaTime(1.0 / 60.0), 1e-9);

        Assert.AreEqual(BubblePhysicsEngine.MaxStepDtSeconds, BubblePhysicsEngine.ClampDeltaTime(0.5), 1e-9);
        Assert.AreEqual(BubblePhysicsEngine.MaxStepDtSeconds, BubblePhysicsEngine.ClampDeltaTime(5.0), 1e-9);
    }

    [TestMethod]
    public void Step_UsesSubPixelPositionsWhileFloatingAndSnapsOnlyWhenHovered()
    {
        var engine = new BubblePhysicsEngine(seed: 42);
        var visual = new FakeBubbleVisual();
        var task = new TaskItem { Id = "t1", Repo = "web-app", Name = "编译", Status = BubbleTaskStatus.Running };
        var body = engine.AddOrUpdateBody(task, visual, 380, 560);
        body.X = 180.25;
        body.Y = 240.75;
        body.Vx = 18.0;
        body.Vy = -12.0;

        var now = DateTimeOffset.UtcNow;

        engine.Step(1.0 / 144.0, 380, 560, now, dpiScaleX: 1.5, dpiScaleY: 1.5);
        Assert.IsFalse(visual.LastSnapToDevicePixels);
        Assert.AreNotEqual(Math.Round(visual.LastX), visual.LastX);

        body.IsHovered = true;
        engine.Step(1.0 / 144.0, 380, 560, now, dpiScaleX: 1.5, dpiScaleY: 1.5);
        Assert.IsTrue(visual.LastSnapToDevicePixels);

        body.IsDragging = true;
        engine.Step(1.0 / 144.0, 380, 560, now, dpiScaleX: 1.5, dpiScaleY: 1.5);
        Assert.IsFalse(visual.LastSnapToDevicePixels);
    }

    [TestMethod]
    public void Step_FrameRateIndependence_60HzAnd144HzStaySmoothAndConsistent()
    {
        static (double x, double y, double scale) RunSim(int hz)
        {
            var engine = new BubblePhysicsEngine(seed: 123);
            var visual = new FakeBubbleVisual();
            var task = new TaskItem { Id = "t1", Repo = "api-server", Name = "同步", Status = BubbleTaskStatus.Running, NormX = 0.45, NormY = 0.40 };
            var body = engine.AddOrUpdateBody(task, visual, 380, 560);
            body.Vx = 24.0;
            body.Vy = -18.0;

            double dt = 1.0 / hz;
            var t0 = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            for (int i = 0; i < hz; i++)
            {
                engine.Step(dt, 380, 560, t0.AddSeconds(i * dt));
            }

            Assert.IsTrue(double.IsFinite(body.X) && double.IsFinite(body.Y));
            Assert.IsTrue(body.X > 40 && body.X < 340);
            Assert.IsTrue(body.Y > 40 && body.Y < 520);
            return (body.X, body.Y, body.CurrentScale);
        }

        var sim60 = RunSim(60);
        var sim144 = RunSim(144);

        Assert.AreEqual(sim60.x, sim144.x, 1.5, "1-second X trajectory should be consistent across 60Hz and 144Hz");
        Assert.AreEqual(sim60.y, sim144.y, 1.5, "1-second Y trajectory should be consistent across 60Hz and 144Hz");
        Assert.AreEqual(1.0, sim60.scale, 0.002);
        Assert.AreEqual(1.0, sim144.scale, 0.002);
    }

    [TestMethod]
    public void Step_AntiOverlapRepulsionSeparatesOverlappingBubblesAt144Hz()
    {
        var engine = new BubblePhysicsEngine(seed: 7);
        var v1 = new FakeBubbleVisual();
        var v2 = new FakeBubbleVisual();

        var b1 = engine.AddOrUpdateBody(new TaskItem { Id = "a", Repo = "web-app", Name = "A" }, v1, 380, 560);
        var b2 = engine.AddOrUpdateBody(new TaskItem { Id = "b", Repo = "api-server", Name = "B" }, v2, 380, 560);

        b1.X = 190; b1.Y = 280; b1.Vx = 0; b1.Vy = 0;
        b2.X = 190; b2.Y = 280; b2.Vx = 0; b2.Vy = 0;

        var t0 = DateTimeOffset.UtcNow;
        for (int i = 0; i < 144; i++)
        {
            engine.Step(1.0 / 144.0, 380, 560, t0.AddSeconds(i / 144.0));
        }

        double dist = double.Hypot(b2.X - b1.X, b2.Y - b1.Y);
        double minExpected = (b1.CurrentDiameter + b2.CurrentDiameter) * 0.5;
        Assert.IsTrue(dist >= minExpected * 0.95, $"Expected separated bubbles (>= {minExpected * 0.95:F1}), got {dist:F1}");
    }

    [TestMethod]
    public void Step_ArchiveAnimationCompletesSmoothlyAt144HzAndRemovesBody()
    {
        var engine = new BubblePhysicsEngine(seed: 9);
        var visual = new FakeBubbleVisual();
        engine.AddOrUpdateBody(new TaskItem { Id = "arc-1", Repo = "docs", Name = "生成文档" }, visual, 380, 560);

        Assert.IsTrue(engine.BeginArchiveAnimation("arc-1", BubbleTaskStatus.Done));
        Assert.AreEqual(BubbleTaskStatus.Done, visual.ArchivedWithStatus);

        var t0 = DateTimeOffset.UtcNow;
        int finishedCount = 0;
        for (int i = 0; i < 150; i++)
        {
            var finished = engine.Step(1.0 / 144.0, 380, 560, t0.AddSeconds(i / 144.0));
            finishedCount += finished.Count;
            Assert.IsFalse(visual.LastSnapToDevicePixels);
        }

        Assert.AreEqual(1, finishedCount);
        Assert.AreEqual(0, engine.Bodies.Count);
        Assert.AreEqual(0.0, visual.Opacity, 0.01);
    }

    [TestMethod]
    public void Step_IgnoresZeroOrDuplicateTinyDeltaTimeWithoutStepping()
    {
        var engine = new BubblePhysicsEngine(seed: 11);
        var visual = new FakeBubbleVisual();
        var body = engine.AddOrUpdateBody(new TaskItem { Id = "dup-1", Repo = "web-app", Name = "T" }, visual, 380, 560);
        int initialUpdates = visual.PositionUpdateCount;
        double startX = body.X;
        double startY = body.Y;

        engine.Step(0.0, 380, 560, DateTimeOffset.UtcNow);
        engine.Step(0.0001, 380, 560, DateTimeOffset.UtcNow);

        Assert.AreEqual(initialUpdates, visual.PositionUpdateCount);
        Assert.AreEqual(startX, body.X);
        Assert.AreEqual(startY, body.Y);
    }
}
