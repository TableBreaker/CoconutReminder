using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Controls;
using CoconutReminder.Models;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class BubblePhysicsEngineTests
{
    internal sealed class FakeBubbleVisual : IBubbleVisual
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
        using var engine = new BubblePhysicsEngine(seed: 42);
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
            using var engine = new BubblePhysicsEngine(seed: 123);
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
    public void Step_SeparatesCoincidentBubblesAt144Hz()
    {
        using var engine = new BubblePhysicsEngine(seed: 7);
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
    public void SuspendAndResume_AnimateInPlaceAndPreserveRegularSizing()
    {
        using var engine = new BubblePhysicsEngine(seed: 42);
        var visual = new FakeBubbleVisual();
        var task = new TaskItem { Id = "mr", IsSuspended = true, Status = BubbleTaskStatus.Queued, NormX = 0, NormY = 0 };
        var mr = engine.AddOrUpdateBody(task, visual, 380, 560);
        var running = engine.AddOrUpdateBody(
            new TaskItem { Id = "run", NormX = 0.8, NormY = 0.8 }, new FakeBubbleVisual(), 380, 560);
        Assert.AreEqual(64.0, visual.Diameter);
        Assert.AreEqual(BubblePhysicsEngine.ComputeBaseDiameter(1), running.CurrentDiameter);

        // Restoring a hovered bubble at the edge must keep the growing circle in bounds.
        mr.IsHovered = true;
        task.IsSuspended = false;
        Assert.AreSame(mr, engine.AddOrUpdateBody(task, visual, 380, 560));
        Assert.AreEqual(BubblePhysicsEngine.ComputeBaseDiameter(2), running.TargetDiameter);
        for (int frame = 0; frame < 90; frame++)
        {
            engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(mr.X >= visual.Diameter / 2 && mr.Y >= visual.Diameter / 2);
        }
        Assert.AreEqual(running.TargetDiameter * 0.88, visual.Diameter, 1e-6);

        task.IsSuspended = true;
        engine.AddOrUpdateBody(task, visual, 380, 560);
        double x = mr.X, y = mr.Y, previousDiameter = visual.Diameter;
        engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(visual.Diameter > 64 && visual.Diameter < previousDiameter);
        for (int frame = 0; frame < 90; frame++)
            engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(64.0, visual.Diameter);
        Assert.AreEqual(BubblePhysicsEngine.ComputeBaseDiameter(1), running.CurrentDiameter);
        Assert.AreEqual(x, mr.X);
        Assert.AreEqual(y, mr.Y);
    }

    [TestMethod]
    public void SuspendedDrift_IsSlowAndIndependentOfDistanceFromCenter()
    {
        static (double dx, double dy) Travel(double start)
        {
            using var engine = new BubblePhysicsEngine(seed: 31);
            var task = new TaskItem { Id = "mr", IsSuspended = true, NormX = start, NormY = start };
            var body = engine.AddOrUpdateBody(task, new FakeBubbleVisual(), 900, 700);
            double x = body.X, y = body.Y;
            for (int frame = 0; frame < 12 * 60; frame++)
                engine.Step(1.0 / 60, 900, 700, DateTimeOffset.UnixEpoch);
            Assert.AreEqual(4.1, double.Hypot(body.Vx, body.Vy), 0.3, "Keep the pre-shot cruising speed.");
            return (body.X - x, body.Y - y);
        }

        var left = Travel(0.2);
        var right = Travel(0.8);
        // Box2D integrates single-precision coordinates, so allow a fraction of a DIP.
        Assert.AreEqual(left.dx, right.dx, 0.02);
        Assert.AreEqual(left.dy, right.dy, 0.02);
        Assert.IsTrue(double.Hypot(left.dx, left.dy) is > 25 and < 60);
    }

    [TestMethod]
    public void SuspendedDrag_ClampsToBoardAndReflectsOutwardLaunch()
    {
        using var engine = new BubblePhysicsEngine(seed: 9);
        var body = engine.AddOrUpdateBody(new TaskItem { Id = "mr", IsSuspended = true }, new FakeBubbleVisual(), 380, 560);
        body.X = body.Y = -10;
        body.IsDragging = true;
        engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        double edge = body.CurrentDiameter / 2 + 10;
        Assert.AreEqual(edge, body.X);
        Assert.AreEqual(edge, body.Y);

        body.IsDragging = false;
        engine.Launch(body, -250, -250);
        engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(body.Vx > 0 && body.Vy > 0);
        for (int frame = 0; frame < 120; frame++)
        {
            engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(double.Hypot(body.Vx, body.Vy) < 350);
            Assert.IsTrue(body.X >= edge - 0.5 && body.Y >= edge - 0.5);
        }
        Assert.IsTrue(double.Hypot(body.X - edge, body.Y - edge) > 4);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MixedCollision_SuspendedBubbleYieldsUnlessHovered(bool suspendedFirst)
    {
        using var engine = new BubblePhysicsEngine(seed: 21);
        var first = engine.AddOrUpdateBody(new TaskItem { Id = "a", IsSuspended = suspendedFirst }, new FakeBubbleVisual(), 380, 560);
        var second = engine.AddOrUpdateBody(new TaskItem { Id = "b", IsSuspended = !suspendedFirst }, new FakeBubbleVisual(), 380, 560);
        var mr = suspendedFirst ? first : second;
        var running = suspendedFirst ? second : first;
        mr.X = 230;
        running.X = 160;
        mr.Y = running.Y = 280;
        mr.Vx = mr.Vy = running.Vx = running.Vy = 0;
        engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(mr.X - 230 > 2 * Math.Abs(running.X - 160));

        mr.IsHovered = true;
        double x = mr.X, previousRunningX = running.X;
        engine.Step(1.0 / 60, 380, 560, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(x, mr.X);
        Assert.IsTrue(running.X < previousRunningX);
    }

    [TestMethod]
    public void Aiming_LocksWithoutMagnifyingThenLaunchesAtRequestedVelocity()
    {
        using var engine = new BubblePhysicsEngine(seed: 17);
        var visual = new FakeBubbleVisual();
        var body = engine.AddOrUpdateBody(
            new TaskItem { Id = "aim", NormX = 0.5, NormY = 0.5 }, visual, 700, 500);
        body.Vx = 400;
        body.IsAiming = true;
        for (int frame = 0; frame < 45; frame++)
            engine.Step(1.0 / 60, 700, 500, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(350.0, body.X);
        Assert.AreEqual(250.0, body.Y);
        Assert.AreEqual(1.0, visual.LastScale, 0.001);
        Assert.AreEqual(0.0, body.Vx);

        body.IsAiming = false;
        engine.Launch(body, 800, -600);
        engine.Step(1.0 / 60, 700, 500, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(body.Vx is > 750 and < 800);
        Assert.IsTrue(body.Vy is < -560 and > -600);
        Assert.IsTrue(body.X > 362 && body.Y < 241);
    }

    [TestMethod]
    public void Dragging_TracksPointerWithoutTransferringEstimatedReleaseSpeed()
    {
        using var engine = new BubblePhysicsEngine(seed: 13);
        var drag = AddAt(engine, "drag", 200);
        var neighbor = AddAt(engine, "neighbor", 264);
        drag.IsDragging = true;
        drag.Vx = 260;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(200.0, drag.X);
        Assert.IsTrue(Math.Abs(neighbor.Vx) < 1);
        drag.IsDragging = false;
        drag.Vx = -150;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(drag.Vx is > -150 and < -140);
    }

    [TestMethod]
    public void Launch_DirectlyOnAnotherCenterTransfersTheImpulseAlongTheShot()
    {
        using var engine = new BubblePhysicsEngine(seed: 11);
        var cue = AddAt(engine, "cue", 180);
        var target = AddAt(engine, "target", 340);
        cue.IsAiming = true;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        cue.IsAiming = false;
        cue.X = target.X;
        cue.Y = target.Y;
        engine.Launch(cue, 0, -1500);
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(target.Vy < -1000);
        Assert.IsTrue(target.Y < cue.Y);
    }

    [TestMethod]
    public void ShotBoost_OnlyLaunchChangesFixedStepAndSlowMotionRestoresIt()
    {
        using var engine = new BubblePhysicsEngine(seed: 14);
        var ball = AddAt(engine, "ball", 200);
        void Tick() => engine.Step(1.0 / 240, 900, 480, DateTimeOffset.UnixEpoch);

        Assert.IsFalse(engine.IsShotBoosted);
        ball.IsAiming = true;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsFalse(engine.IsShotBoosted);
        ball.IsAiming = false;
        ball.IsDragging = true;
        ball.Vx = 260;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsFalse(engine.IsShotBoosted);

        ball.IsDragging = false;
        ball.Vx = 400;
        double start = ball.X;
        for (int i = 0; i < 3; i++) Tick();
        Assert.AreEqual(start, ball.X);
        Tick();
        Assert.IsTrue(ball.X > start);
        Assert.IsFalse(engine.IsShotBoosted);

        engine.Launch(ball, 600, 0);
        Assert.IsTrue(engine.IsShotBoosted);
        double launched = ball.X;
        Tick();
        Assert.IsTrue(ball.X > launched);
        ball.Vx = 190;
        Tick();
        Assert.IsFalse(engine.IsShotBoosted);
        var visual = (FakeBubbleVisual)ball.Visual;
        double slowed = ball.X;
        for (int i = 1; i <= 3; i++)
        {
            Tick();
            Assert.AreEqual(slowed, ball.X);
            Assert.AreEqual(slowed + ball.Vx * i / 240, visual.LastX, 1e-6);
        }
        Tick();
        Assert.IsTrue(ball.X > slowed);
        Assert.AreEqual(ball.X, visual.LastX, 1e-6);
    }

    [TestMethod]
    public void NormalStep_RoundedRenderTimestampsAdvanceOncePerFrame()
    {
        using var engine = new BubblePhysicsEngine(seed: 4);
        var ball = AddAt(engine, "ball", 300);
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        for (int frame = 1; frame <= 120; frame++)
        {
            ball.Vx = 30;
            double x = ball.X;
            var time = TimeSpan.FromMilliseconds(frame * 1000 / 60);
            Assert.IsTrue(pacer.TryAdvance(time, out var dt));
            engine.Step(dt, 900, 480, DateTimeOffset.UnixEpoch);
            Assert.AreEqual(0.5, ball.X - x, 0.025);
        }
    }

    [DataTestMethod]
    [DataRow(120)]
    [DataRow(144)]
    [DataRow(240)]
    [DataRow(360)]
    public void NormalDrift_EveryRenderMovesTheVisualButOnlySixtyTicksMoveTheBody(int hz)
    {
        using var engine = new BubblePhysicsEngine(seed: 12);
        var ball = AddAt(engine, "drift", 200);
        var visual = (FakeBubbleVisual)ball.Visual;
        int initialUpdates = visual.PositionUpdateCount;
        ball.Vx = 150;
        ball.Vy = -45;
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        int moved = 0;
        for (int i = 1; i <= hz; i++)
        {
            double x = ball.X, y = ball.Y, previous = visual.LastX;
            Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromSeconds((double)i / hz), out var dt));
            engine.Step(dt, 900, 480, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(visual.LastX > previous, $"Presentation stalled at frame {i}.");
            if (ball.X != x)
            {
                moved++;
                continue;
            }

            Assert.AreEqual(y, ball.Y);
            Assert.AreEqual(x + ball.Vx * engine.RemainingSeconds, visual.LastX, 1e-6);
            Assert.AreEqual(y + ball.Vy * engine.RemainingSeconds, visual.LastY, 1e-6);
            var saved = engine.CaptureNormalizedPositions(900, 480)[ball.Id];
            Assert.AreEqual(x / 900, saved.NormX, 1e-9);
            Assert.AreEqual(y / 480, saved.NormY, 1e-9);
        }
        Assert.AreEqual(60, moved);
        Assert.AreEqual(hz, visual.PositionUpdateCount - initialUpdates);
        Assert.AreEqual(hz, visual.FrameAnimationCount);
        Assert.AreEqual(0.0, engine.RemainingSeconds, 1e-9);
    }

    [TestMethod]
    public void WallBounces_DoNotDependOnHowManyTicksShareARender()
    {
        static (double X, double Y, double Vx, double Vy) Simulate(int hz)
        {
            const double width = 716.8, height = 990;
            using var engine = new BubblePhysicsEngine(seed: 15);
            var visual = new FakeBubbleVisual();
            var ball = engine.AddOrUpdateBody(new TaskItem
            {
                Id = "cue", IsSuspended = true, NormX = 0.5, NormY = 0.28
            }, visual, width, height);
            engine.Launch(ball, 1600, 1200);
            for (int i = 0; i < 2 * hz; i++)
            {
                engine.Step(1.0 / hz, width, height, DateTimeOffset.UnixEpoch);
                Assert.IsTrue(visual.LastX >= 42 && visual.LastX <= width - 42);
                Assert.IsTrue(visual.LastY >= 42 && visual.LastY <= height - 42);
            }
            Assert.AreEqual(2 * hz, visual.FrameAnimationCount);
            return (ball.X, ball.Y, ball.Vx, ball.Vy);
        }

        var expected = Simulate(60);
        foreach (int hz in new[] { 20, 30, 120, 144, 240, 360 })
        {
            var actual = Simulate(hz);
            Assert.AreEqual(expected.X, actual.X, 0.01, $"X at {hz} Hz");
            Assert.AreEqual(expected.Y, actual.Y, 0.01, $"Y at {hz} Hz");
            Assert.AreEqual(expected.Vx, actual.Vx, 0.01);
            Assert.AreEqual(expected.Vy, actual.Vy, 0.01);
        }
    }

    [TestMethod]
    public void RenderOnlyFrame_TracksAndClampsDragWithoutProjectingReleaseVelocity()
    {
        using var engine = new BubblePhysicsEngine(seed: 8);
        var ball = AddAt(engine, "drag", 200);
        var visual = (FakeBubbleVisual)ball.Visual;
        ball.IsDragging = true;
        ball.Vx = 250;
        ball.X = 210;
        engine.Step(1.0 / 144, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(210.0, visual.LastX);
        ball.X = -20;
        engine.Step(1.0 / 144, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(42.0, visual.LastX);
        Assert.AreEqual(2.0 / 144, engine.RemainingSeconds, 1e-9);
    }

    [TestMethod]
    public void JitteredPresentation_MatchesFixedStepMotionAcrossShortAndLongFrames()
    {
        using var engine = new BubblePhysicsEngine(seed: 24);
        using var reference = new BubblePhysicsEngine(seed: 24);
        var ball = AddAt(engine, "drift", 200);
        var control = AddAt(reference, "drift", 200);
        var visual = (FakeBubbleVisual)ball.Visual;
        ball.Vx = control.Vx = 120;
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        int ms = 0;
        for (int cycle = 0; cycle < 20; cycle++)
        {
            foreach (int interval in new[] { 15, 18, 17 })
            {
                double previous = visual.LastX, expected = ball.Vx * interval / 1000;
                ms += interval;
                Assert.IsTrue(pacer.TryAdvance(TimeSpan.FromMilliseconds(ms), out var dt));
                engine.Step(dt, 900, 480, DateTimeOffset.UnixEpoch);
                Assert.AreEqual(expected, visual.LastX - previous, expected * 0.08);
                reference.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
            }
            // Both clocks have covered 50 ms, including the first 15 ms without a physics tick.
            Assert.AreEqual(control.X, ball.X, 0.001);
            Assert.AreEqual(control.Vx, ball.Vx, 0.001);
        }
        Assert.AreEqual(60, visual.FrameAnimationCount);
    }

    [DataTestMethod]
    [DataRow(59.951)]
    [DataRow(119.998)]
    [DataRow(120.0)]
    [DataRow(144.0)]
    public void ShotPresentation_TracksDisplayTimeAcrossReturnToNormalRate(double hz)
    {
        using var engine = new BubblePhysicsEngine(seed: 14);
        var visual = new FakeBubbleVisual();
        var ball = engine.AddOrUpdateBody(new TaskItem
        {
            Id = "shot", IsSuspended = true, NormX = 0.2, NormY = 0.5
        }, visual, 900, 480);
        var pacer = new FramePacer();
        Assert.IsFalse(pacer.TryAdvance(TimeSpan.Zero, out _));
        engine.Launch(ball, 250, 0);
        int normalFrames = 0;
        for (int i = 1; i <= hz * 1.5; i++)
        {
            var timestamp = TimeSpan.FromMilliseconds(Math.Round(i * 1000 / hz));
            bool fast = engine.IsShotBoosted;
            Assert.IsTrue(pacer.TryAdvance(timestamp, out double dt));
            double previous = visual.LastX;
            double expectedTravel = ball.Vx * dt;
            engine.Step(dt, 900, 480, DateTimeOffset.UnixEpoch);
            if (!fast) normalFrames++;

            Assert.AreEqual(expectedTravel, visual.LastX - previous, expectedTravel * 0.08,
                $"Irregular visible movement on frame {i} at {hz} Hz");
        }
        Assert.IsTrue(normalFrames > 50);
        Assert.AreEqual((int)(hz * 1.5), visual.FrameAnimationCount);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Launch_FirstFrameExcludesPositiveAndNegativeTimeBeforeRelease(bool fractionalDisplay)
    {
        using var engine = new BubblePhysicsEngine(seed: 15);
        var ball = AddAt(engine, "ball", 200);
        ball.IsAiming = true;
        const double period = 1.0 / 59.951;
        if (fractionalDisplay)
        {
            for (int frame = 0; frame < 1100; frame++)
                engine.Step(period, 900, 480, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(engine.RemainingSeconds > 0.014);
        }
        else
        {
            engine.Step(0.016, 900, 480, DateTimeOffset.UnixEpoch);
            Assert.IsTrue(engine.RemainingSeconds < 0);
        }

        ball.IsAiming = false;
        engine.Launch(ball, 2000, 0);
        Assert.AreEqual(0.0, engine.RemainingSeconds);
        double origin = ball.X;
        engine.Step(period, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(33.0, ball.X - origin, 0.1);
        Assert.AreEqual(period - 4.0 / 240, engine.RemainingSeconds, 1e-9);
    }

    [DataTestMethod]
    [DataRow(1000)]
    [DataRow(2000)]
    public void ShotBoost_ExpiresOneSimulatedSecondAfterLatestLaunchEvenAtHighSpeed(int launchSpeed)
    {
        using var engine = new BubblePhysicsEngine(seed: 37);
        var ball = AddAt(engine, "ball", 200);
        // A long lane avoids losing speed to the rails during the timer check.
        void Tick() => engine.Step(1.0 / 240, 3000, 480, DateTimeOffset.UnixEpoch);
        engine.Launch(ball, launchSpeed, 0);
        for (int i = 0; i < 120; i++) Tick();
        engine.Launch(ball, launchSpeed, 0);
        for (int i = 0; i < 239; i++) Tick();
        Assert.IsTrue(engine.IsShotBoosted);
        Tick();
        // Unit linear damping, allowing a few DIP/s for the ambient driving force.
        Assert.AreEqual(launchSpeed * Math.Exp(-1), ball.Vx, 6);
        Assert.IsFalse(engine.IsShotBoosted);
    }

    [DataTestMethod]
    [DataRow(1000, 15)]
    [DataRow(1001, 8)]
    [DataRow(999, 8)]
    public void ShotTimeout_ShortFramesPresentMotionWithoutTakingAPartialPhysicsStep(int lastMs, int firstIntervalMs)
    {
        using var engine = new BubblePhysicsEngine(seed: 9);
        var ball = AddAt(engine, "cue", 200);
        var visual = (FakeBubbleVisual)ball.Visual;
        var pacer = new FramePacer();
        bool Render(int ms)
        {
            if (!pacer.TryAdvance(TimeSpan.FromMilliseconds(ms), out var dt)) return false;
            engine.Step(dt, 3000, 480, DateTimeOffset.UnixEpoch);
            return true;
        }
        Assert.IsFalse(Render(0));
        engine.Launch(ball, 2000, 0);
        for (int t = 20; t < 1000; t += 20) Assert.IsTrue(Render(t));
        Assert.IsTrue(engine.IsShotBoosted);
        Assert.IsTrue(Render(lastMs));
        Assert.IsFalse(engine.IsShotBoosted);
        Assert.IsFalse(Render(lastMs));

        double before = ball.X, displayed = visual.LastX, speed = ball.Vx;
        double residual = (lastMs - 1000) / 1000.0;
        Assert.AreEqual(residual, engine.RemainingSeconds, 1e-9);
        int first = lastMs + firstIntervalMs;
        Assert.IsTrue(Render(first));
        Assert.AreEqual(before, ball.X);
        Assert.AreEqual(speed, ball.Vx);
        Assert.AreEqual(residual + firstIntervalMs / 1000.0, engine.RemainingSeconds, 1e-9);
        Assert.AreEqual(speed * firstIntervalMs / 1000.0, visual.LastX - displayed, 1e-6);

        displayed = visual.LastX;
        Assert.IsTrue(Render(first + 8));
        Assert.AreEqual(speed * 0.008, visual.LastX - displayed, 0.3);
        displayed = visual.LastX;
        Assert.IsTrue(Render(first + 18));
        Assert.AreEqual(speed * 0.010, visual.LastX - displayed, 0.3);
        double elapsed = residual + (firstIntervalMs + 18) / 1000.0;
        int ticks = firstIntervalMs == 15 ? 2 : 1;
        Assert.AreEqual(elapsed - ticks / 60.0, engine.RemainingSeconds, 1e-9);
        Assert.IsTrue(ball.X > before);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RemovingLastBubble_DiscardsShotRateAndFractionalTime(bool archive)
    {
        using var engine = new BubblePhysicsEngine(seed: 6);
        var first = AddAt(engine, "first", 200);
        engine.Launch(first, 800, 0);
        engine.Step(0.010, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(engine.IsShotBoosted);
        Assert.IsTrue(engine.RemainingSeconds > 0);
        if (archive) engine.BeginArchiveAnimation(first.Id, BubbleTaskStatus.Done);
        else engine.RemoveBody(first.Id);
        Assert.IsFalse(engine.IsShotBoosted);
        Assert.AreEqual(0.0, engine.RemainingSeconds);
        var next = AddAt(engine, "next", 200);
        engine.Step(1.0 / 240, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(200.0, next.X);
    }

    [TestMethod]
    public void ShotBoost_EarlyExitPreservesFractionalTimeForNextNormalFrame()
    {
        using var engine = new BubblePhysicsEngine(seed: 14);
        var ball = AddAt(engine, "ball", 200);
        engine.Launch(ball, 250, 0);
        engine.Step(0.010, 900, 480, DateTimeOffset.UnixEpoch);
        // A collision slows the ball in the next 144 Hz frame.
        ball.Vx = 190;
        engine.Step(1.0 / 144, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsFalse(engine.IsShotBoosted);
        // The first two ticks ran before the slowdown. The third tick sees it
        // immediately, even though this render interval could fit a fourth.
        double residual = 0.010 + 1.0 / 144 - 3.0 / 240;
        Assert.AreEqual(residual, engine.RemainingSeconds, 1e-9);

        double x = ball.X;
        engine.Step(1.0 / 60 - residual, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(0.0, engine.RemainingSeconds, 1e-9);
        Assert.AreEqual(3.1, ball.X - x, 0.1);
        double afterFullStep = ball.X;
        engine.Step(0.008, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(afterFullStep, ball.X);
        Assert.AreEqual(afterFullStep + ball.Vx * 0.008, ((FakeBubbleVisual)ball.Visual).LastX, 1e-6);
    }

    [TestMethod]
    public void SlowContact_ReachesPaintedEdgeWithoutBouncingApart()
    {
        using var engine = new BubblePhysicsEngine(seed: 42);
        var left = AddAt(engine, "left", 200);
        var right = AddAt(engine, "right", 268);
        left.Vx = 10;
        right.Vx = -10;
        double minimum = double.MaxValue;
        for (int frame = 0; frame < 30; frame++)
        {
            engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
            minimum = Math.Min(minimum, right.X - left.X);
        }
        Assert.AreEqual(64, minimum, 0.5);
        Assert.IsTrue(right.Vx - left.Vx < 5);
    }

    [DataTestMethod]
    [DataRow(20, 1000)]
    [DataRow(60, 1000)]
    [DataRow(144, 1000)]
    [DataRow(20, 1500)]
    [DataRow(60, 1500)]
    [DataRow(144, 1500)]
    [DataRow(20, 2000)]
    [DataRow(60, 2000)]
    [DataRow(144, 2000)]
    public void Launch_TransfersMomentumAlongRowWithoutTunnelling(int hz, int launchSpeed)
    {
        using var engine = new BubblePhysicsEngine(seed: 88);
        var cue = AddAt(engine, "cue", 200);
        var middle = AddAt(engine, "middle", 310);
        var last = AddAt(engine, "last", 400);
        engine.Launch(cue, launchSpeed, 0);
        // A discrete contact can overlap by up to one 240 Hz step before separation.
        double minSpacing = BubblePhysicsEngine.SuspendedDiameter - launchSpeed / 240.0;
        for (int frame = 0; frame < hz / 4; frame++)
        {
            engine.Step(1.0 / hz, 900, 480, DateTimeOffset.UnixEpoch);
            double spacing = Math.Min(middle.X - cue.X, last.X - middle.X);
            Assert.IsTrue(spacing > minSpacing, $"Frame {frame}: center spacing {spacing:F2} DIP");
        }
        Assert.IsTrue(last.Vx > launchSpeed * 0.45, $"Last speed {last.Vx:F2}");
        Assert.IsTrue(Math.Abs(cue.Vx) < 150 && Math.Abs(middle.Vx) < 150);
        Assert.IsTrue(engine.IsShotBoosted, "The last moving ball should keep the faster step after the cue slows.");
        last.IsDragging = true;
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsFalse(engine.IsShotBoosted, "A locked ball's release velocity must not extend the boost.");
    }

    [DataTestMethod]
    [DataRow(1000)]
    [DataRow(2000)]
    public void ResizeAndLaunch_RailsFollowCanvasAndReflectAtNewBoundary(int launchSpeed)
    {
        using var engine = new BubblePhysicsEngine(seed: 42);
        var body = AddAt(engine, "ball", 420);
        engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        engine.Launch(body, launchSpeed, 0);
        engine.Step(0.05, 500, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(body.X <= 458 && body.Vx < -0.6 * launchSpeed, $"Position {body.X:F2}, velocity {body.Vx:F2}");
        engine.Step(0.05, 300, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(body.X is >= 42 and <= 258);
    }

    [TestMethod]
    public void IndependentWorlds_KeepCrowdedBoardStableAcrossResumeAndRestart()
    {
        using var engine = new BubblePhysicsEngine(seed: 52);
        for (int i = 0; i < 8; i++)
            engine.AddOrUpdateBody(new TaskItem { Id = $"mr{i}", IsSuspended = true }, new FakeBubbleVisual(), 320, 420);
        var task = new TaskItem { Id = "mr0", NormX = 0.5, NormY = 0.5 };
        var resumed = engine.AddOrUpdateBody(task, new FakeBubbleVisual(), 320, 420);
        for (int i = 0; i < 8; i++)
        {
            using var other = new BubblePhysicsEngine(seed: i);
            var foreign = AddAt(other, task.Id, 200);
            engine.Launch(foreign, 1000, 0);
            Assert.AreEqual(0.0, foreign.Vx);
            other.Step(0.05, 900, 480, DateTimeOffset.UnixEpoch);
            engine.Launch(resumed, i % 2 == 0 ? 1000 : -1000, 0);
            for (int frame = 0; frame < 10; frame++)
            {
                engine.Step(0.05, 320, 420, DateTimeOffset.UnixEpoch);
                foreach (var b in engine.Bodies)
                {
                    double radius = b.CurrentDiameter / 2;
                    Assert.IsTrue(b.X >= radius && b.X <= 320 - radius);
                    Assert.IsTrue(b.Y >= radius && b.Y <= 420 - radius);
                    Assert.IsTrue(double.IsFinite(b.Vx) && double.IsFinite(b.Vy));
                }
            }
        }
        Assert.AreEqual(144.0, resumed.CurrentDiameter);
        Assert.IsTrue(engine.BeginArchiveAnimation(task.Id, BubbleTaskStatus.Done));
        var replacement = engine.AddOrUpdateBody(task, new FakeBubbleVisual(), 320, 420);
        Assert.AreNotSame(resumed, replacement);
        engine.Step(0.05, 320, 420, DateTimeOffset.UnixEpoch);
        Assert.AreSame(replacement, engine.Find(task.Id));
        Assert.AreEqual(8, engine.Bodies.Count);
    }

    [TestMethod]
    public void RemovalAndArchive_DetachImmediatelyAndIgnoreStaleLaunches()
    {
        using var engine = new BubblePhysicsEngine(seed: 5);
        var moving = AddAt(engine, "moving", 140);
        var old = AddAt(engine, "old", 260);
        var archived = AddAt(engine, "arc", 310);
        Assert.IsTrue(engine.RemoveBody(old.Id));
        Assert.IsTrue(engine.BeginArchiveAnimation(archived.Id, BubbleTaskStatus.Done));
        var replacement = AddAt(engine, "old", 700);
        engine.Launch(old, 900, 0);
        engine.Launch(archived, 900, 0);
        engine.Launch(replacement, double.NaN, 0);
        Assert.IsFalse(engine.IsShotBoosted);
        engine.Launch(moving, 1000, 0);
        for (int frame = 0; frame < 18; frame++)
            engine.Step(1.0 / 60, 900, 480, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(moving.X > 350 && moving.Vx > 600);
        Assert.IsTrue(Math.Abs(replacement.X - 700) < 1);
        Assert.AreEqual(0.0, old.Vx);
        Assert.AreEqual(0.0, archived.Vx);

        engine.Dispose();
        engine.Launch(moving, 900, 0);
        Assert.AreEqual(0, engine.Bodies.Count);
    }

    private static BubblePhysicsBody AddAt(BubblePhysicsEngine engine, string id, double x) =>
        engine.AddOrUpdateBody(new TaskItem { Id = id, IsSuspended = true, NormX = x / 900, NormY = 0.5 },
            new FakeBubbleVisual(), 900, 480);

    [TestMethod]
    public void Step_ArchiveAnimationCompletesSmoothlyAt144HzAndRemovesBody()
    {
        using var engine = new BubblePhysicsEngine(seed: 9);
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
        using var engine = new BubblePhysicsEngine(seed: 11);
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
