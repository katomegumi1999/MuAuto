using System;
using System.Collections.Generic;

namespace MuAuto.Mouse;

public class BezierTrajectoryGenerator : IMouseTrajectoryGenerator
{
    private readonly Random _random = new();

    public IReadOnlyList<Point2D> Generate(Point2D start, Point2D target, MouseTrajectoryOptions options)
    {
        double distance = start.DistanceTo(target);
        if (distance < 4)
        {
            return [target];
        }

        double dx = target.X - start.X;
        double dy = target.Y - start.Y;

        // Normal vector perpendicular to trajectory
        double length = Math.Max(1.0, distance);
        double nx = -dy / length;
        double ny = dx / length;

        // Calculate arc magnitude
        double maxAllowedOffset = Math.Max(60.0, options.ControlPointOffset * 1.8);
        double distanceScale = Math.Max(40.0, distance * 0.40);
        double baseOffset = Math.Min(maxAllowedOffset, distanceScale);
        double effectiveRandomness = Math.Clamp(options.Randomness, 0.15, 1.0);
        double arcMagnitude = baseOffset * (0.50 + 0.70 * effectiveRandomness);

        // Dominant arc side
        double dominantSide = _random.Next(2) == 0 ? 1.0 : -1.0;

        double offset1 = dominantSide * arcMagnitude * (0.75 + _random.NextDouble() * 0.50);
        double offset2 = dominantSide * arcMagnitude * (0.70 + _random.NextDouble() * 0.60);

        if (options.Randomness >= 0.35 && _random.NextDouble() < 0.25)
        {
            offset2 = -offset2 * 0.6;
        }

        // Control points
        double t1 = 0.25 + _random.NextDouble() * 0.10;
        double t2 = 0.65 + _random.NextDouble() * 0.10;
        double p1x = start.X + dx * t1 + nx * offset1;
        double p1y = start.Y + dy * t1 + ny * offset1;

        double p2x = start.X + dx * t2 + nx * offset2;
        double p2y = start.Y + dy * t2 + ny * offset2;

        int steps = Math.Max(4, (int)Math.Ceiling(distance / 7.0));
        var points = new List<Point2D>(steps);

        for (int i = 1; i <= steps; i++)
        {
            double progress = (double)i / steps;
            double t = SmoothStep(progress);
            double u = 1.0 - t;
            double tt = t * t;
            double uu = u * u;
            double uuu = uu * u;
            double ttt = tt * t;

            double x = uuu * start.X + 3 * uu * t * p1x + 3 * u * tt * p2x + ttt * target.X;
            double y = uuu * start.Y + 3 * uu * t * p1y + 3 * u * tt * p2y + ttt * target.Y;

            points.Add(new Point2D((int)Math.Round(x), (int)Math.Round(y)));
        }

        if (points.Count > 0 && points[^1] != target)
        {
            points[^1] = target;
        }

        return points;
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }
}
