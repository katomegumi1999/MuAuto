using System;

namespace MuAuto.Mouse;

public readonly record struct Point2D(int X, int Y)
{
    public double DistanceTo(Point2D other)
    {
        double dx = other.X - X;
        double dy = other.Y - Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static Point2D Lerp(Point2D a, Point2D b, double t)
    {
        int x = (int)Math.Round(a.X + (b.X - a.X) * t);
        int y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
        return new Point2D(x, y);
    }
}
