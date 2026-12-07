using System;
using System.Collections.Generic;

namespace MuAuto.Mouse;

public class HumanMouseTrajectoryGenerator : IMouseTrajectoryGenerator
{
    private readonly Random _random = new();

    public IReadOnlyList<Point2D> Generate(Point2D start, Point2D target, MouseTrajectoryOptions options)
    {
        Point2D finalTarget = target;

        // Apply endpoint jitter if enabled（与连点器共用 Jitter 实现）
        if (options.EndpointJitter)
        {
            finalTarget = Jitter.Apply(target, options.EndpointJitterRadius, _random);
        }

        double distance = start.DistanceTo(finalTarget);
        if (distance < 4)
        {
            return [finalTarget];
        }

        double dx = finalTarget.X - start.X;
        double dy = finalTarget.Y - start.Y;

        // Normal vector perpendicular to movement line
        double length = Math.Max(1.0, distance);
        double nx = -dy / length;
        double ny = dx / length;

        // Calculate a visibly distinct arc amplitude proportional to distance
        // For short moves (100-300px), guarantee a healthy arc of 40-70px
        // For medium/long moves (400-1000px), arc scales up to 80-180px
        double maxAllowedOffset = Math.Max(60.0, options.ControlPointOffset * 1.8);
        double distanceScale = Math.Max(40.0, distance * 0.40);
        double baseOffset = Math.Min(maxAllowedOffset, distanceScale);
        double effectiveRandomness = Math.Clamp(options.Randomness, 0.15, 1.0);
        double arcMagnitude = baseOffset * (0.50 + 0.70 * effectiveRandomness);

        // Pick a dominant arc side (-1 or +1) so the curve visibly bows in one direction like a real human arm/wrist sweep
        double dominantSide = _random.Next(2) == 0 ? 1.0 : -1.0;

        // Add variation to P1 and P2 along the dominant arc
        double p1Factor = 0.75 + _random.NextDouble() * 0.50; // 0.75 ~ 1.25
        double p2Factor = 0.70 + _random.NextDouble() * 0.60; // 0.70 ~ 1.30

        // In about 25% of moves with higher randomness, allow a gentle S-curve inflection
        if (options.Randomness >= 0.35 && _random.NextDouble() < 0.25)
        {
            p2Factor = -p2Factor * 0.6;
        }

        double offset1 = dominantSide * arcMagnitude * p1Factor;
        double offset2 = dominantSide * arcMagnitude * p2Factor;

        // Position control points along 25-35% and 65-75% of travel
        double t1 = 0.25 + _random.NextDouble() * 0.10;
        double t2 = 0.65 + _random.NextDouble() * 0.10;

        double p1x = start.X + dx * t1 + nx * offset1;
        double p1y = start.Y + dy * t1 + ny * offset1;

        double p2x = start.X + dx * t2 + nx * offset2;
        double p2y = start.Y + dy * t2 + ny * offset2;

        // Step count based on distance
        int steps = Math.Max(4, (int)Math.Ceiling(distance / 7.0));
        var points = new List<Point2D>(steps);

        for (int i = 1; i <= steps; i++)
        {
            double progress = (double)i / steps;

            // Human neuromuscular ease-in-out (smoothstep acceleration and deceleration)
            double t = SmoothStep(progress);

            // Subtle speed micro-jitter
            if (options.SpeedRandomness > 0 && i < steps)
            {
                double speedNoise = (_random.NextDouble() * 2.0 - 1.0) * (options.SpeedRandomness * 0.04);
                t = Math.Clamp(t + speedNoise, 0.0, 1.0);
            }

            double u = 1.0 - t;
            double tt = t * t;
            double uu = u * u;
            double uuu = uu * u;
            double ttt = tt * t;

            double x = uuu * start.X + 3 * uu * t * p1x + 3 * u * tt * p2x + ttt * finalTarget.X;
            double y = uuu * start.Y + 3 * uu * t * p1y + 3 * u * tt * p2y + ttt * finalTarget.Y;

            points.Add(new Point2D((int)Math.Round(x), (int)Math.Round(y)));
        }

        if (points.Count > 0 && points[^1] != finalTarget)
        {
            points[^1] = finalTarget;
        }

        return points;
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }
}
