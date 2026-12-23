using Box2D.NET;
using CoconutReminder.Models;

namespace CoconutReminder.Controls;

public interface IBubbleVisual
{
    TaskItem TaskData { get; }
    double Opacity { get; set; }
    void BindTask(TaskItem item);
    void SetDiameter(double diameter);
    void SetPosition(double centerX, double centerY, double dpiScaleX = 1.0, double dpiScaleY = 1.0, bool snapToDevicePixels = false);
    void SetScale(double scale);
    void UpdateFrameAnimation(double dtSeconds, double phaseRad, DateTimeOffset nowUtc);
    void EnterArchivingVisual(BubbleTaskStatus terminalStatus);
}

public sealed class BubblePhysicsBody
{
    public required string Id { get; init; }
    public required IBubbleVisual Visual { get; init; }
    public BubbleControl Control => (BubbleControl)Visual;
    public bool IsSuspended => Visual.TaskData.IsSuspended;
    public double X { get; set; }
    public double Y { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
    public double TargetDiameter { get; set; } = 132;
    public double CurrentDiameter { get; set; } = 132;
    public double CurrentScale { get; set; } = 1.0;
    public double Phase { get; set; }
    public double DriftFreqX { get; set; }
    public double DriftFreqY { get; set; }
    internal double DriftHeading { get; set; }
    public bool IsHovered { get; set; }
    public bool IsDragging { get; set; }
    public bool IsAiming { get; set; }
    internal bool IsLocked => IsHovered || IsDragging || IsAiming;
    internal B2BodyId BodyId { get; set; }
    internal B2ShapeId ShapeId { get; set; }
    // Clip off the inset of a normal ring or queued disc. The compact layout
    // uses the full width, so the radius never shrinks below the compact radius.
    internal double ContactRadius => Math.Max(BubblePhysicsEngine.SuspendedDiameter / 2,
        CurrentDiameter / 2 - (Visual.TaskData.Status == BubbleTaskStatus.Queued ? 4 : 2));
    public bool IsArchiving { get; set; }
    public double ArchiveElapsed { get; set; }
    public double ArchiveDuration { get; set; } = 1.0;
    public double ArchiveStartX { get; set; }
    public double ArchiveStartY { get; set; }

    private const double SettleSeconds = 0.2;
    private double _anchorX, _anchorY, _stillSeconds;

    internal void PresentPosition(double x, double y, double dt, double dpiX, double dpiY)
    {
        // Compare cumulative travel against a fixed point, not individual frame deltas.
        // A slowly drifting bubble can move less than a hundredth of a pixel per tick.
        double dx = (x - _anchorX) * dpiX, dy = (y - _anchorY) * dpiY;
        double tolerance = _stillSeconds >= SettleSeconds ? 0.15 : 0.04;
        bool snap = IsHovered && !IsDragging && !IsAiming && !IsArchiving;
        if (IsLocked || IsArchiving || CurrentScale != 1 || CurrentDiameter != TargetDiameter ||
            dx * dx + dy * dy > tolerance * tolerance)
        {
            _stillSeconds = 0;
            _anchorX = x;
            _anchorY = y;
        }
        else
        {
            _stillSeconds = Math.Min(SettleSeconds, _stillSeconds + dt);
            if (_stillSeconds >= SettleSeconds)
            {
                // Hold only the displayed position steady, including across a half-pixel boundary.
                x = _anchorX;
                y = _anchorY;
                snap = true;
            }
        }
        Visual.SetPosition(x, y, dpiX, dpiY, snapToDevicePixels: snap);
    }
}

public sealed class BubblePhysicsEngine : IDisposable
{
    public const double MinStepDtSeconds = 0.0002;
    public const double MaxStepDtSeconds = 0.05;
    public const double SuspendedDiameter = 64;

    private readonly List<BubblePhysicsBody> _bodies = new();
    private readonly List<BubblePhysicsBody> _activeScratch = new();
    private readonly List<BubblePhysicsBody> _finishedScratch = new();
    private readonly Random _rng;
    private readonly BubblePhysicsWorld _world = new();
    private double _elapsedTime;
    private bool _disposed;

    public BubblePhysicsEngine(int? seed = null)
    {
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public IReadOnlyList<BubblePhysicsBody> Bodies => _bodies;
    internal bool IsShotBoosted => _world.IsShotBoosted;
    internal double RemainingSeconds => _world.RemainingSeconds;

    public BubblePhysicsBody? Find(string taskId) =>
        _bodies.FirstOrDefault(b => b.Id == taskId);

    public BubblePhysicsBody AddOrUpdateBody(
        TaskItem task,
        IBubbleVisual visual,
        double canvasWidth,
        double canvasHeight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var existing = Find(task.Id);
        if (existing is { IsArchiving: true })
        {
            RemoveBody(task.Id);
            existing = null;
        }
        if (existing is not null)
        {
            existing.Visual.BindTask(task);
            RecalculateTargetDiameters();
            return existing;
        }

        double w = Math.Max(220, canvasWidth);
        double h = Math.Max(260, canvasHeight);
        double diameter = TargetDiameter(task, RegularCount + (task.IsSuspended ? 0 : 1));
        double margin = diameter / 2.0 + 16;

        double x, y;
        if (task.NormX.HasValue && task.NormY.HasValue)
        {
            x = Math.Clamp(task.NormX.Value * w, margin, Math.Max(margin, w - margin));
            y = Math.Clamp(task.NormY.Value * h, margin, Math.Max(margin, h - margin));
        }
        else
        {
            (x, y) = FindNonOverlappingSpawn(w, h, diameter / 2.0);
        }

        var body = new BubblePhysicsBody
        {
            Id = task.Id,
            Visual = visual,
            X = x,
            Y = y,
            Vx = task.IsSuspended ? 0 : (_rng.NextDouble() - 0.5) * 14,
            Vy = task.IsSuspended ? 0 : (_rng.NextDouble() - 0.5) * 14,
            TargetDiameter = diameter,
            CurrentDiameter = diameter,
            CurrentScale = 0.85,
            Phase = _rng.NextDouble() * Math.PI * 2.0,
            DriftFreqX = 0.35 + _rng.NextDouble() * 0.28,
            DriftFreqY = 0.30 + _rng.NextDouble() * 0.26
        };
        body.DriftHeading = body.Phase;

        visual.BindTask(task);
        visual.SetDiameter(diameter);
        visual.SetPosition(x, y, snapToDevicePixels: false);
        visual.SetScale(body.CurrentScale);

        _world.Add(body);
        _bodies.Add(body);
        RecalculateTargetDiameters();
        return body;
    }

    public bool RemoveBody(string taskId)
    {
        var idx = _bodies.FindIndex(b => b.Id == taskId);
        if (idx < 0)
        {
            return false;
        }

        var body = _bodies[idx];
        _bodies.RemoveAt(idx);
        DetachBody(body);
        RecalculateTargetDiameters();
        return true;
    }

    private void DetachBody(BubblePhysicsBody body)
    {
        BubblePhysicsWorld.Remove(body);
        // An empty board may unsubscribe before the next physics step. Archive
        // animations don't participate in collisions or keep the shot rate active.
        if (_bodies.TrueForAll(b => b.IsArchiving)) _world.ResetTiming();
    }

    public bool BeginArchiveAnimation(string taskId, BubbleTaskStatus terminalStatus)
    {
        var body = Find(taskId);
        if (body is null || body.IsArchiving)
        {
            return false;
        }

        body.IsArchiving = true;
        DetachBody(body);
        body.IsAiming = false;
        body.IsHovered = false;
        body.IsDragging = false;
        body.ArchiveElapsed = 0;
        body.ArchiveDuration = 1.0;
        body.ArchiveStartX = body.X;
        body.ArchiveStartY = body.Y;
        body.Visual.EnterArchivingVisual(terminalStatus);
        RecalculateTargetDiameters();
        return true;
    }

    public void Launch(BubblePhysicsBody body, double velocityX, double velocityY)
    {
        if (body is null || body.IsLocked || body.IsArchiving || !_bodies.Contains(body) ||
            !float.IsFinite((float)velocityX) || !float.IsFinite((float)velocityY)) return;
        double speed = double.Hypot(velocityX, velocityY);
        if (speed == 0) return;

        // Coincident centers have no unique contact normal. Start one DIP behind the
        // target so Box2D can transfer the impulse in the intended direction.
        foreach (var other in _bodies)
        {
            if (other == body || other.IsArchiving || double.Hypot(other.X - body.X, other.Y - body.Y) >= 1) continue;
            body.X = other.X - velocityX / speed;
            body.Y = other.Y - velocityY / speed;
            break;
        }
        _world.Launch(body, velocityX, velocityY);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _world.Dispose();
        _bodies.Clear();
        _activeScratch.Clear();
        _finishedScratch.Clear();
    }

    public static double ClampDeltaTime(double dtSeconds)
    {
        if (!double.IsFinite(dtSeconds) || dtSeconds <= MinStepDtSeconds)
        {
            return 0.0;
        }

        return Math.Min(dtSeconds, MaxStepDtSeconds);
    }

    public IReadOnlyList<BubblePhysicsBody> Step(
        double dtSeconds,
        double canvasWidth,
        double canvasHeight,
        DateTimeOffset nowUtc,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0)
    {
        _finishedScratch.Clear();

        double dt = ClampDeltaTime(dtSeconds);
        if (dt <= 0.0)
        {
            return _finishedScratch;
        }

        _elapsedTime += dt;

        double w = Math.Max(220, canvasWidth);
        double h = Math.Max(260, canvasHeight);

        // 1. Update archiving bodies (shrink + drift smoothly down to bottom archive bar)
        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            var body = _bodies[i];
            if (!body.IsArchiving)
            {
                continue;
            }

            body.ArchiveElapsed += dt;
            double t = Math.Clamp(body.ArchiveElapsed / body.ArchiveDuration, 0.0, 1.0);
            // Smooth ease-in-out cubic for falling into archive drawer
            double ease = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2.0;

            double targetX = w * 0.5;
            double targetY = h + 12.0;

            body.X = body.ArchiveStartX + (targetX - body.ArchiveStartX) * ease;
            body.Y = body.ArchiveStartY + (targetY - body.ArchiveStartY) * ease;
            body.CurrentScale = 1.0 - 0.72 * ease;
            body.Visual.Opacity = Math.Clamp(1.0 - Math.Max(0, (t - 0.35) / 0.65), 0.0, 1.0);
            body.Visual.SetScale(body.CurrentScale);
            body.Visual.SetPosition(body.X, body.Y, dpiScaleX, dpiScaleY, snapToDevicePixels: false);

            if (t >= 1.0)
            {
                _finishedScratch.Add(body);
                _bodies.RemoveAt(i);
            }
        }

        // Match the collision shape to the visible diameter. Hover enlargement is decorative.
        _activeScratch.Clear();
        for (int i = 0; i < _bodies.Count; i++)
        {
            if (!_bodies[i].IsArchiving)
            {
                _activeScratch.Add(_bodies[i]);
            }
        }

        double diameterLerp = 1.0 - Math.Exp(-6.5 * dt);
        double scaleLerp = 1.0 - Math.Exp(-14.0 * dt);
        double lockVelocityDamp = Math.Exp(-16.0 * dt);

        for (int i = 0; i < _activeScratch.Count; i++)
        {
            var b = _activeScratch[i];

            if (Math.Abs(b.TargetDiameter - b.CurrentDiameter) > 0.05)
            {
                b.CurrentDiameter += (b.TargetDiameter - b.CurrentDiameter) * diameterLerp;
                if (Math.Abs(b.TargetDiameter - b.CurrentDiameter) < 0.05)
                {
                    b.CurrentDiameter = b.TargetDiameter;
                }
                b.Visual.SetDiameter(b.CurrentDiameter);
            }

            double targetScale = b.IsHovered && !b.IsAiming ? 1.05 : 1.0;
            if (Math.Abs(targetScale - b.CurrentScale) > 0.0001)
            {
                b.CurrentScale += (targetScale - b.CurrentScale) * scaleLerp;
                if (Math.Abs(targetScale - b.CurrentScale) < 0.0015)
                {
                    b.CurrentScale = targetScale;
                }
                b.Visual.SetScale(b.CurrentScale);
            }

            if (b.IsDragging)
            {
                // Keep the mouse's release velocity separate from the locked collision body.
                b.Vx *= lockVelocityDamp;
                b.Vy *= lockVelocityDamp;
            }
            else if (b.IsLocked)
            {
                b.Vx = b.Vy = 0;
            }
        }

        _world.Advance(_activeScratch, w, h, dt, _elapsedTime);
        PresentFrame(w, h, dt, nowUtc, dpiScaleX, dpiScaleY);
        return _finishedScratch;
    }

    // Presentation runs once for each WPF timestamp, even when the world advanced zero ticks.
    private void PresentFrame(double w, double h, double dt, DateTimeOffset nowUtc, double dpiScaleX, double dpiScaleY)
    {
        double remainder = _world.RemainingSeconds;
        foreach (var b in _activeScratch)
        {
            // Smooth the fractional step left between WPF timestamps and fixed physics ticks.
            // Keep input, collision and saved positions on the actual body.
            double x = b.X, y = b.Y;
            if (!b.IsLocked)
            {
                double inset = b.ContactRadius + BubblePhysicsWorld.WallMargin;
                x = Math.Clamp(x + b.Vx * remainder, inset, w - inset);
                y = Math.Clamp(y + b.Vy * remainder, inset, h - inset);
            }
            b.PresentPosition(x, y, dt, dpiScaleX, dpiScaleY);
            b.Visual.UpdateFrameAnimation(dt, _elapsedTime + b.Phase, nowUtc);
        }
    }

    public void ResnapAllPositions(double dpiScaleX, double dpiScaleY)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            b.PresentPosition(b.X, b.Y, 0, dpiScaleX, dpiScaleY);
        }
    }

    public Dictionary<string, (double NormX, double NormY)> CaptureNormalizedPositions(double canvasWidth, double canvasHeight)
    {
        var result = new Dictionary<string, (double, double)>();
        if (canvasWidth < 40 || canvasHeight < 40)
        {
            return result;
        }

        foreach (var b in _bodies)
        {
            if (b.IsArchiving)
            {
                continue;
            }

            result[b.Id] = (
                Math.Clamp(b.X / canvasWidth, 0.05, 0.95),
                Math.Clamp(b.Y / canvasHeight, 0.05, 0.95));
        }

        return result;
    }

    private int RegularCount => _bodies.Count(b => !b.IsArchiving && !b.IsSuspended);

    private static double TargetDiameter(TaskItem task, int regularCount) =>
        task.IsSuspended ? SuspendedDiameter :
        ComputeBaseDiameter(regularCount) * (task.Status == BubbleTaskStatus.Queued ? 0.88 : 1.0);

    public void RecalculateTargetDiameters()
    {
        int regularCount = RegularCount;
        foreach (var body in _bodies)
        {
            if (body.IsArchiving)
            {
                continue;
            }

            body.TargetDiameter = TargetDiameter(body.Visual.TaskData, regularCount);
        }
    }

    public static double ComputeBaseDiameter(int activeCount)
    {
        return activeCount switch
        {
            <= 1 => 144,
            2 => 140,
            3 => 136,
            4 => 130,
            5 => 122,
            6 => 112,
            7 => 106,
            8 => 100,
            _ => 92
        };
    }

    private (double X, double Y) FindNonOverlappingSpawn(double width, double height, double radius)
    {
        double margin = radius + 14;
        double minX = Math.Min(width * 0.5, margin);
        double maxX = Math.Max(width * 0.5, width - margin);
        double minY = Math.Min(height * 0.5, margin);
        double maxY = Math.Max(height * 0.5, height - margin);

        double bestX = width * 0.5;
        double bestY = height * 0.45;
        double bestClearance = -1;

        for (int attempt = 0; attempt < 24; attempt++)
        {
            double cx = minX + _rng.NextDouble() * Math.Max(1, maxX - minX);
            double cy = minY + _rng.NextDouble() * Math.Max(1, maxY - minY);

            double minClearance = double.MaxValue;
            foreach (var other in _bodies)
            {
                if (other.IsArchiving) continue;
                double d = double.Hypot(cx - other.X, cy - other.Y) - (radius + other.CurrentDiameter * 0.5);
                if (d < minClearance) minClearance = d;
            }

            if (minClearance > 14)
            {
                return (cx, cy);
            }

            if (minClearance > bestClearance)
            {
                bestClearance = minClearance;
                bestX = cx;
                bestY = cy;
            }
        }

        return (bestX, bestY);
    }
}
