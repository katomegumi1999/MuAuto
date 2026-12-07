using System.Collections.Generic;

namespace MuAuto.Mouse;

public interface IMouseTrajectoryGenerator
{
    IReadOnlyList<Point2D> Generate(Point2D start, Point2D target, MouseTrajectoryOptions options);
}
