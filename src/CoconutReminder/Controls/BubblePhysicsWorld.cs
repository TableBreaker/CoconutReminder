using Box2D.NET;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace CoconutReminder.Controls;

// One board owns a zero-gravity world. The axes match WPF, but Box2D works in metres.
internal sealed class BubblePhysicsWorld : IDisposable
{
    private const float DipPerMetre = 64;
    internal const float WallMargin = 10;
    private const double ClockTolerance = 0.001; // WPF timestamps may be rounded to milliseconds.
    private const double StepSeconds = 1.0 / 60;
    private const int ShotHz = 240;
    private const double ShotStepSeconds = 1.0 / ShotHz;
    private const double ShotEndSpeed = 200;
    // Reduce the ambient forces in proportion to the lighter linear damping.
    // The idle drift keeps its cruising speed while a shot coasts farther.
    private const float LinearDamping = 1.0f;
    private const float DriftForceScale = LinearDamping / 1.28f;
    private static readonly object WorldRegistryLock = new();
    private readonly B2WorldId _world;
    private B2BodyId _walls;
    private double _width, _height, _remaining;
    private int _shotStepsLeft;
    private bool _disposed;

    internal bool IsShotBoosted => _shotStepsLeft > 0;
    private double NextStep => IsShotBoosted ? ShotStepSeconds : StepSeconds;
    internal double RemainingSeconds => _remaining;

    public BubblePhysicsWorld()
    {
        var def = b2DefaultWorldDef();
        def.gravity = default;
        def.enableSleep = false; // Even very slow bubbles keep drifting.
        def.enableContinuous = true;
        def.restitutionThreshold = 35 / DipPerMetre;
        def.contactSpeed = 4; // Resolve deep overlaps after a drag or resize at the normal 60 Hz rate.
        // Box2D allocates world handles from a process-wide table.
        lock (WorldRegistryLock) _world = b2CreateWorld(def);
        if (_world.index1 == 0)
            throw new InvalidOperationException("No Box2D world slots available.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (WorldRegistryLock) b2DestroyWorld(_world);
    }

    private static B2Vec2 Metres(double x, double y) => new((float)x / DipPerMetre, (float)y / DipPerMetre);

    private static B2ShapeDef Surface()
    {
        var shape = b2DefaultShapeDef();
        shape.material.friction = 0;
        shape.material.restitution = 0.84f;
        return shape;
    }

    private void Resize(double width, double height)
    {
        if (_walls.index1 != 0) b2DestroyBody(_walls);
        _width = width;
        _height = height;
        _walls = b2CreateBody(_world, b2DefaultBodyDef());
        var shape = Surface();
        float halfW = (float)width / 2, halfH = (float)height / 2;
        const float depth = DipPerMetre;
        AddRail(WallMargin - depth, halfH, depth, halfH);
        AddRail(width - WallMargin + depth, halfH, depth, halfH);
        AddRail(halfW, WallMargin - depth, halfW, depth);
        AddRail(halfW, height - WallMargin + depth, halfW, depth);

        void AddRail(double x, double y, float hx, float hy)
        {
            var box = b2MakeOffsetBox(hx / DipPerMetre, hy / DipPerMetre, Metres(x, y), new B2Rot(1, 0));
            b2CreatePolygonShape(_walls, shape, box);
        }
    }

    // Preserve mass as the adaptive layout changes the diameter.
    private static float Density(BubblePhysicsBody b, float radius) =>
        (b.IsSuspended ? 0.4f : 1f) / (MathF.PI * radius * radius);

    public void Add(BubblePhysicsBody b)
    {
        var def = b2DefaultBodyDef();
        def.type = B2BodyType.b2_dynamicBody;
        def.position = Metres(b.X, b.Y);
        def.linearVelocity = Metres(b.Vx, b.Vy);
        def.linearDamping = LinearDamping;
        def.motionLocks.angularZ = true;
        b.BodyId = b2CreateBody(_world, def);
        var shape = Surface();
        float radius = (float)b.ContactRadius / DipPerMetre;
        shape.density = Density(b, radius);
        b.ShapeId = b2CreateCircleShape(b.BodyId, shape, new B2Circle(default, radius));
    }

    public static void Remove(BubblePhysicsBody b)
    {
        if (b.BodyId.index1 == 0) return;
        b2DestroyBody(b.BodyId);
        b.BodyId = default;
        b.ShapeId = default;
    }

    public void Launch(BubblePhysicsBody b, double vx, double vy)
    {
        // Move from the reserved origin to the release point before applying J = m Δv.
        SyncPosition(b);
        b2Body_SetType(b.BodyId, B2BodyType.b2_dynamicBody);
        var desired = Metres(vx, vy);
        var impulse = b2Body_GetMass(b.BodyId) * (desired - b2Body_GetLinearVelocity(b.BodyId));
        b2Body_ApplyLinearImpulseToCenter(b.BodyId, impulse, true);
        b2Body_SetBullet(b.BodyId, true);
        ReadVelocity(b);
        // Partial time at either rate predates the impulse. Charging it to the
        // new velocity would make the first frame jump or fall behind.
        _remaining = 0;
        // Only a launch can start or renew the high-rate window, capped at one simulated second.
        _shotStepsLeft = ShotHz;
    }

    public void ResetTiming()
    {
        _remaining = 0;
        _shotStepsLeft = 0;
    }

    public void Advance(List<BubblePhysicsBody> bodies, double width, double height, double dt, double elapsed)
    {
        if (bodies.Count == 0)
        {
            ResetTiming();
            return;
        }

        _remaining += dt;
        // On render-only frames, keep pointer-controlled bodies inside the board
        // without touching Box2D or reprocessing contacts.
        if (_remaining + ClockTolerance < NextStep)
        {
            foreach (var b in bodies)
                if (b.IsLocked) ConstrainPosition(b, width, height);
            return;
        }

        if (_width != width || _height != height) Resize(width, height);
        foreach (var b in bodies) Synchronize(b);

        // Keep fractional time across rate changes. Advance only by complete fixed steps.
        while (_remaining + ClockTolerance >= NextStep)
        {
            double step = NextStep;
            _remaining -= step;
            foreach (var b in bodies)
                if (!b.IsLocked) ApplyDrift(b, elapsed - _remaining, step);
            b2World_Step(_world, (float)step, 2);
            if (IsShotBoosted) _shotStepsLeft--;
            ReadStep(bodies);
        }
    }

    private void ReadStep(List<BubblePhysicsBody> bodies)
    {
        // Momentum may have transferred from the launched bubble to another one.
        bool stillFast = false;
        foreach (var b in bodies)
        {
            if (b.IsLocked) continue;
            var position = b2Body_GetPosition(b.BodyId);
            b.X = position.X * DipPerMetre;
            b.Y = position.Y * DipPerMetre;
            ConstrainPosition(b, _width, _height);
            // Apply wall corrections before the next tick, even when several
            // ticks share one render callback.
            if (b.X != position.X * DipPerMetre || b.Y != position.Y * DipPerMetre)
                SyncPosition(b);
            ReadVelocity(b);
            if (b2Body_IsBullet(b.BodyId) && double.Hypot(b.Vx, b.Vy) < 60)
                b2Body_SetBullet(b.BodyId, false);
            if (IsShotBoosted && b.Vx * b.Vx + b.Vy * b.Vy >= ShotEndSpeed * ShotEndSpeed)
                stillFast = true;
            if (b.IsSuspended) ReflectDriftAtContacts(b);
        }
        if (!stillFast) _shotStepsLeft = 0;
    }

    private static void ConstrainPosition(BubblePhysicsBody b, double width, double height)
    {
        // Bound transient penetration at high speeds and on crowded boards, while
        // retaining Box2D's subpixel resting tolerance to preserve contact caches.
        double edge = b.ContactRadius + WallMargin;
        double tolerance = b.IsLocked ? 0 : 0.5;
        if (b.X < edge - tolerance || b.X > width - edge + tolerance)
            b.X = Math.Clamp(b.X, edge, width - edge);
        if (b.Y < edge - tolerance || b.Y > height - edge + tolerance)
            b.Y = Math.Clamp(b.Y, edge, height - edge);
    }

    private static void SyncPosition(BubblePhysicsBody b)
    {
        var position = Metres(b.X, b.Y);
        if (position != b2Body_GetPosition(b.BodyId))
            b2Body_SetTransform(b.BodyId, position, new B2Rot(1, 0));
    }

    private void Synchronize(BubblePhysicsBody b)
    {
        float radius = (float)b.ContactRadius / DipPerMetre;
        float previous = b2Shape_GetCircle(b.ShapeId).radius;
        // Changing the shape resets contact caches. Skip subpixel intermediate changes.
        if (radius != previous && (b.CurrentDiameter == b.TargetDiameter || Math.Abs(radius - previous) * DipPerMetre >= 0.25f))
        {
            b2Shape_SetCircle(b.ShapeId, new B2Circle(default, radius));
            previous = radius;
        }
        float density = Density(b, previous);
        if (density != b2Shape_GetDensity(b.ShapeId)) b2Shape_SetDensity(b.ShapeId, density, true);

        var type = b.IsLocked ? B2BodyType.b2_kinematicBody : B2BodyType.b2_dynamicBody;
        if (b2Body_GetType(b.BodyId) != type) b2Body_SetType(b.BodyId, type);

        ConstrainPosition(b, _width, _height);
        SyncPosition(b);

        var velocity = b.IsLocked ? default : Metres(b.Vx, b.Vy);
        if (velocity != b2Body_GetLinearVelocity(b.BodyId)) b2Body_SetLinearVelocity(b.BodyId, velocity);
    }

    private void ApplyDrift(BubblePhysicsBody b, double time, double step)
    {
        double ax, ay;
        if (b.IsSuspended)
        {
            // No centering force. The heading slowly turns at a cruising speed of ~4 DIP/s.
            b.DriftHeading += 0.24 * Math.Sin(time * b.DriftFreqX + b.Phase) * step;
            var (sin, cos) = Math.SinCos(b.DriftHeading);
            ax = cos * 5.3;
            ay = sin * 5.3;
        }
        else
        {
            ax = Math.Sin(time * b.DriftFreqX + b.Phase) * 14 + (_width * 0.5 - b.X) * 0.055;
            ay = Math.Cos(time * b.DriftFreqY + b.Phase * 1.37) * 12.5 + (_height * 0.48 - b.Y) * 0.045;
        }
        b2Body_ApplyForceToCenter(b.BodyId, b2Body_GetMass(b.BodyId) * DriftForceScale * Metres(ax, ay), true);
    }

    private static void ReadVelocity(BubblePhysicsBody b)
    {
        var velocity = b2Body_GetLinearVelocity(b.BodyId);
        b.Vx = velocity.X * DipPerMetre;
        b.Vy = velocity.Y * DipPerMetre;
    }

    // Box2D computes the bounce. Redirect just the driving force so a small bubble
    // doesn't spend subsequent frames pushing into a rail or a larger bubble.
    private static void ReflectDriftAtContacts(BubblePhysicsBody b)
    {
        if (b2Body_GetContactCapacity(b.BodyId) == 0) return;
        Span<B2ContactData> contacts = stackalloc B2ContactData[8];
        int count = b2Body_GetContactData(b.BodyId, contacts, contacts.Length);
        for (int i = 0; i < count; i++)
        {
            var normal = contacts[i].manifold.normal;
            if (contacts[i].shapeIdA.index1 == b.ShapeId.index1) normal = -normal;
            var (sin, cos) = Math.SinCos(b.DriftHeading);
            double dot = cos * normal.X + sin * normal.Y;
            if (dot < 0)
                b.DriftHeading = Math.Atan2(sin - 2 * dot * normal.Y, cos - 2 * dot * normal.X);
        }
    }
}
