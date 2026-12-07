using System;
using System.Collections.Generic;
using MuAuto.Mouse;

namespace MuAuto.Services;

public interface ITrajectoryVisualizer : IDisposable
{
    bool IsEnabled { get; set; }
    void ShowTrajectory(IReadOnlyList<Point2D> points, Point2D start, Point2D target);
    void UpdatePosition(Point2D current);
    void Clear();
    void Close();
}
