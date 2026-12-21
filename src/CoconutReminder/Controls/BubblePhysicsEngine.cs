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
    public bool IsHovered { get; set; }
    public bool IsDragging { get; set; }
    public bool IsArchiving { get; set; }
    public double ArchiveElapsed { get; set; }
    public double ArchiveDuration { get; set; } = 1.0;
    public double ArchiveStartX { get; set; }
    public double ArchiveStartY { get; set; }
}

public sealed class BubblePhysicsEngine
{
    public const double MinStepDtSeconds = 0.0002;
    public const double MaxStepDtSeconds = 0.05;

    private readonly List<BubblePhysicsBody> _bodies = new();
    private readonly List<BubblePhysicsBody> _activeScratch = new();
    private readonly List<BubblePhysicsBody> _finishedScratch = new();
    private readonly Random _rng;
    private double _elapsedTime;

    public BubblePhysicsEngine(int? seed = null)
    {
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public IReadOnlyList<BubblePhysicsBody> Bodies => _bodies;

    public BubblePhysicsBody? Find(string taskId) =>
        _bodies.FirstOrDefault(b => b.Id == taskId);

    public BubblePhysicsBody AddOrUpdateBody(
        TaskItem task,
        IBubbleVisual visual,
        double canvasWidth,
        double canvasHeight)
    {
        var existing = Find(task.Id);
        if (existing is not null)
        {
            existing.Visual.BindTask(task);
            RecalculateTargetDiameters();
            return existing;
        }

        double w = Math.Max(220, canvasWidth);
        double h = Math.Max(260, canvasHeight);
        double baseDiameter = ComputeBaseDiameter(_bodies.Count(b => !b.IsArchiving) + 1);
        double diameter = task.Status == BubbleTaskStatus.Queued ? baseDiameter * 0.88 : baseDiameter;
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
            Vx = (_rng.NextDouble() - 0.5) * 14,
            Vy = (_rng.NextDouble() - 0.5) * 14,
            TargetDiameter = diameter,
            CurrentDiameter = diameter,
            CurrentScale = 0.85,
            Phase = _rng.NextDouble() * Math.PI * 2.0,
            DriftFreqX = 0.35 + _rng.NextDouble() * 0.28,
            DriftFreqY = 0.30 + _rng.NextDouble() * 0.26
        };

        visual.BindTask(task);
        visual.SetDiameter(diameter);
        visual.SetPosition(x, y, snapToDevicePixels: false);
        visual.SetScale(body.CurrentScale);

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

        _bodies.RemoveAt(idx);
        RecalculateTargetDiameters();
        return true;
    }

    public bool BeginArchiveAnimation(string taskId, BubbleTaskStatus terminalStatus)
    {
        var body = Find(taskId);
        if (body is null)
        {
            return false;
        }

        body.IsArchiving = true;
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

        // 2. Smooth frame-rate-independent diameter & scale interpolation + organic drift for active bubbles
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

            double targetScale = b.IsHovered ? 1.05 : 1.0;
            if (Math.Abs(targetScale - b.CurrentScale) > 0.0001)
            {
                b.CurrentScale += (targetScale - b.CurrentScale) * scaleLerp;
                if (Math.Abs(targetScale - b.CurrentScale) < 0.0015)
                {
                    b.CurrentScale = targetScale;
                }
                b.Visual.SetScale(b.CurrentScale);
            }

            if (b.IsHovered || b.IsDragging)
            {
                b.Vx *= lockVelocityDamp;
                b.Vy *= lockVelocityDamp;
                continue;
            }

            // Gentle organic floating acceleration
            double ax = Math.Sin(_elapsedTime * b.DriftFreqX + b.Phase) * 14.0;
            double ay = Math.Cos(_elapsedTime * b.DriftFreqY + b.Phase * 1.37) * 12.5;

            // Very mild centering pull so bubbles remain gracefully composed on the vertical board
            ax += (w * 0.5 - b.X) * 0.055;
            ay += (h * 0.48 - b.Y) * 0.045;

            b.Vx += ax * dt;
            b.Vy += ay * dt;
        }

        // 3. Soft circular repulsion (anti-overlap, frame-rate independent)
        const double padding = 12.0;
        double freeSepFactor = 1.0 - Math.Exp(-7.5 * dt);
        double lockedSepFactor = 1.0 - Math.Exp(-14.0 * dt);

        for (int i = 0; i < _activeScratch.Count; i++)
        {
            var a = _activeScratch[i];
            for (int j = i + 1; j < _activeScratch.Count; j++)
            {
                var b = _activeScratch[j];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double distSq = dx * dx + dy * dy;
                double minDist = (a.CurrentDiameter + b.CurrentDiameter) * 0.5 + padding;

                if (distSq < minDist * minDist)
                {
                    double dist = Math.Sqrt(distSq);
                    double nx, ny;
                    if (dist < 0.001)
                    {
                        double angle = (i * 2.17 + j * 1.31) % (Math.PI * 2);
                        nx = Math.Cos(angle);
                        ny = Math.Sin(angle);
                        dist = 0.001;
                    }
                    else
                    {
                        nx = dx / dist;
                        ny = dy / dist;
                    }

                    double overlap = minDist - dist;
                    double pushForce = overlap * 5.2;

                    bool aLocked = a.IsHovered || a.IsDragging;
                    bool bLocked = b.IsHovered || b.IsDragging;

                    if (!aLocked && !bLocked)
                    {
                        a.Vx -= nx * pushForce * dt;
                        a.Vy -= ny * pushForce * dt;
                        b.Vx += nx * pushForce * dt;
                        b.Vy += ny * pushForce * dt;

                        double posFix = overlap * 0.5 * freeSepFactor;
                        a.X -= nx * posFix;
                        a.Y -= ny * posFix;
                        b.X += nx * posFix;
                        b.Y += ny * posFix;
                    }
                    else if (aLocked && !bLocked)
                    {
                        b.Vx += nx * pushForce * 1.6 * dt;
                        b.Vy += ny * pushForce * 1.6 * dt;
                        double posFix = overlap * lockedSepFactor;
                        b.X += nx * posFix;
                        b.Y += ny * posFix;
                    }
                    else if (!aLocked && bLocked)
                    {
                        a.Vx -= nx * pushForce * 1.6 * dt;
                        a.Vy -= ny * pushForce * 1.6 * dt;
                        double posFix = overlap * lockedSepFactor;
                        a.X -= nx * posFix;
                        a.Y -= ny * posFix;
                    }
                }
            }
        }

        // 4. Integrate velocities, damp, soft wall bounce, and commit render transforms
        const double wallMargin = 10.0;
        double damping = Math.Pow(0.28, dt);

        for (int i = 0; i < _activeScratch.Count; i++)
        {
            var b = _activeScratch[i];
            double radius = b.CurrentDiameter * 0.5 + wallMargin;
            double minX = Math.Min(w * 0.5, radius);
            double maxX = Math.Max(w * 0.5, w - radius);
            double minY = Math.Min(h * 0.5, radius);
            double maxY = Math.Max(h * 0.5, h - radius);

            if (!b.IsHovered && !b.IsDragging)
            {
                b.Vx *= damping;
                b.Vy *= damping;

                double speed = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
                const double maxSpeed = 48.0;
                if (speed > maxSpeed)
                {
                    b.Vx = b.Vx / speed * maxSpeed;
                    b.Vy = b.Vy / speed * maxSpeed;
                }

                b.X += b.Vx * dt;
                b.Y += b.Vy * dt;

                if (b.X < minX) { b.X = minX; b.Vx = Math.Abs(b.Vx) * 0.55; }
                if (b.X > maxX) { b.X = maxX; b.Vx = -Math.Abs(b.Vx) * 0.55; }
                if (b.Y < minY) { b.Y = minY; b.Vy = Math.Abs(b.Vy) * 0.55; }
                if (b.Y > maxY) { b.Y = maxY; b.Vy = -Math.Abs(b.Vy) * 0.55; }
            }
            else if (b.IsDragging)
            {
                b.X = Math.Clamp(b.X, minX, maxX);
                b.Y = Math.Clamp(b.Y, minY, maxY);
            }

            // Snap to physical pixels ONLY when stationary on hover; keep continuous sub-pixel motion while drifting/dragging
            bool snap = b.IsHovered && !b.IsDragging;
            b.Visual.SetPosition(b.X, b.Y, dpiScaleX, dpiScaleY, snapToDevicePixels: snap);
            b.Visual.UpdateFrameAnimation(dt, _elapsedTime + b.Phase, nowUtc);
        }

        return _finishedScratch;
    }

    public void ResnapAllPositions(double dpiScaleX, double dpiScaleY)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            bool snap = b.IsHovered && !b.IsDragging && !b.IsArchiving;
            b.Visual.SetPosition(b.X, b.Y, dpiScaleX, dpiScaleY, snapToDevicePixels: snap);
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

    public void RecalculateTargetDiameters()
    {
        int activeCount = _bodies.Count(b => !b.IsArchiving);
        double baseDiameter = ComputeBaseDiameter(activeCount);
        foreach (var body in _bodies)
        {
            if (body.IsArchiving)
            {
                continue;
            }

            body.TargetDiameter = body.Visual.TaskData.Status == BubbleTaskStatus.Queued
                ? baseDiameter * 0.88
                : baseDiameter;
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
