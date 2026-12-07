using System;
using System.Collections.Generic;

namespace MuAuto.Mouse;

public class LinearTrajectoryGenerator : IMouseTrajectoryGenerator
{
    public IReadOnlyList<Point2D> Generate(Point2D start, Point2D target, MouseTrajectoryOptions options)
    {
        double distance = start.DistanceTo(target);
        if (distance < 2)
        {
            return [target];
        }

        // Generate points with ~8-12px step
        int steps = Math.Max(2, (int)Math.Ceiling(distance / 10.0));
        var points = new List<Point2D>(steps);

        for (int i = 1; i <= steps; i++)
        {
            double t = (double)i / steps;
            points.Add(Point2D.Lerp(start, target, t));
        }

        return points;
    }
}
