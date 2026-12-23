using System.Windows;
using System.Windows.Media;
using CoconutReminder.Models;
using CoconutReminder.Services;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace CoconutReminder.Controls;

// The physical circle stays at the origin while aiming. Only its visual follows the pointer.
internal sealed class BowGuide : FrameworkElement
{
    private const double DeadZone = 6;
    private const double FullDraw = 270;
    private const double MaxSpeed = 2000;

    private readonly Point _pointerStart;
    private readonly Pen _outline;
    private readonly Pen _string;
    private readonly Pen _limbs;
    private Point _origin;
    private double _radius;
    private Vector _pull;

    public BubblePhysicsBody Body { get; }
    public Vector Velocity { get; private set; }
    public Point DrawnCenter => _origin + _pull;

    public BowGuide(BubblePhysicsBody body, Point pointer, RepoTheme theme, double width, double height)
    {
        Body = body;
        _pointerStart = pointer;
        Width = width;
        Height = height;
        IsHitTestVisible = false;
        var ink = TagColorHelper.Blend(theme.TextColor, theme.AccentColor, 0.45);
        Pen Stroke(double width, double opacity, bool dashed = false)
        {
            var pen = new Pen(new SolidColorBrush(ink) { Opacity = opacity }, width)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            if (dashed) pen.DashStyle = new DashStyle(new[] { 4.0, 4.0 }, 0);
            pen.Freeze();
            return pen;
        }
        _outline = Stroke(1, 0.48, dashed: true);
        _string = Stroke(1, 0.58, dashed: true);
        _limbs = Stroke(1.25, 0.76);
    }

    public void Aim(Point pointer)
    {
        Vector drag = pointer - _pointerStart;
        double length = drag.Length;
        if (length <= DeadZone)
        {
            Velocity = _pull = default;
        }
        else
        {
            var direction = drag / length;
            double power = Math.Min(1, (length - DeadZone) / (FullDraw - DeadZone));
            Velocity = -direction * (MaxSpeed * power);

            // Keep both tangent points on the board. Pointer travel still controls the impulse.
            double inset = Math.Max(Body.Control.OutlineRadius * Body.CurrentScale + 1,
                Body.ContactRadius + BubblePhysicsWorld.WallMargin);
            double limitX = EdgeDistance(Body.X, direction.X, Width, inset);
            double limitY = EdgeDistance(Body.Y, direction.Y, Height, inset);
            _pull = direction * Math.Min(Math.Min(length, FullDraw), Math.Min(limitX, limitY));
        }
        InvalidateVisual();
        PositionVisual();
    }

    private static double EdgeDistance(double position, double direction, double extent, double inset) =>
        Math.Abs(direction) < 1e-6 ? double.PositiveInfinity :
        Math.Max(0, ((direction > 0 ? extent - inset : inset) - position) / direction);

    public void PositionVisual()
    {
        var origin = new Point(Body.X, Body.Y);
        var radius = Body.Control.OutlineRadius * Body.CurrentScale;
        if (origin != _origin || radius != _radius)
        {
            _origin = origin;
            _radius = radius;
            InvalidateVisual();
        }
        Body.Visual.SetPosition(DrawnCenter.X, DrawnCenter.Y);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_pull.LengthSquared == 0) return;

        // Work in a local frame where the pull is down and the two limbs are symmetric.
        dc.PushTransform(new TranslateTransform(_origin.X, _origin.Y));
        dc.PushTransform(new RotateTransform(Math.Atan2(-_pull.X, _pull.Y) * (180 / Math.PI)));
        double tension = Velocity.Length / MaxSpeed;
        double span = _radius + 56 - 10 * tension;
        double bend = Math.Min(_pull.Length * 0.57, span * (0.045 + 0.78 * tension));
        var left = new Point(-span, bend);
        var right = new Point(span, bend);
        var tangent = OuterTangent(right, _pull.Length, _radius);
        dc.DrawEllipse(null, _outline, new Point(), _radius, _radius);
        dc.DrawLine(_string, new Point(-tangent.X, tangent.Y), left);
        dc.DrawLine(_string, tangent, right);

        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(left, false, false);
            path.QuadraticBezierTo(new Point(0, -bend), right, true, true);
        }
        dc.DrawGeometry(null, _limbs, arc);
        dc.Pop();
        dc.Pop();
    }

    // The radius at the contact point is perpendicular to the string.
    internal static Point OuterTangent(Point rightTip, double pull, double radius)
    {
        var center = new Point(0, pull);
        Vector toTip = rightTip - center;
        double distanceSquared = toTip.LengthSquared;
        double stringLength = Math.Sqrt(distanceSquared - radius * radius);
        var perpendicular = new Vector(-toTip.Y, toTip.X);
        return center + (radius * toTip + stringLength * perpendicular) * (radius / distanceSquared);
    }
}
