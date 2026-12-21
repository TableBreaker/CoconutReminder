using System.Windows;
using System.Windows.Media;

namespace CoconutReminder.Controls;

public static class ArcGeometryHelper
{
    public static Geometry BuildArc(double diameter, double strokeThickness, double startAngleDeg, double sweepAngleDeg)
    {
        if (sweepAngleDeg <= 0.1 || diameter <= strokeThickness * 2)
        {
            return Geometry.Empty;
        }

        double clampedSweep = Math.Min(sweepAngleDeg, 359.6);
        double center = diameter / 2.0;
        double radius = Math.Max(1.0, (diameter - strokeThickness) / 2.0);

        double startRad = (startAngleDeg - 90.0) * Math.PI / 180.0;
        double endRad = (startAngleDeg + clampedSweep - 90.0) * Math.PI / 180.0;

        var startPoint = new System.Windows.Point(
            center + radius * Math.Cos(startRad),
            center + radius * Math.Sin(startRad));
        var endPoint = new System.Windows.Point(
            center + radius * Math.Cos(endRad),
            center + radius * Math.Sin(endRad));

        bool isLargeArc = clampedSweep > 180.0;

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new System.Windows.Size(radius, radius),
            IsLargeArc = isLargeArc,
            SweepDirection = SweepDirection.Clockwise,
            IsStroked = true
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        if (geometry.CanFreeze)
        {
            geometry.Freeze();
        }
        return geometry;
    }
}
