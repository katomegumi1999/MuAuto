using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MuAuto.Mouse;

namespace MuAuto.Views;

public class TrajectoryOverlayCanvas : Control
{
    private IReadOnlyList<Point2D>? _pathPoints;
    private Point2D _startPoint;
    private Point2D _targetPoint;
    private Point2D _currentPoint;
    private bool _isActive;
    private int _vLeft;
    private int _vTop;

    private static readonly SolidColorBrush PathGlowBrush = new(Color.FromArgb(70, 0, 229, 255));
    private static readonly SolidColorBrush PathMainBrush = new(Color.FromArgb(230, 0, 229, 255));
    private static readonly Pen PathGlowPen = new(PathGlowBrush, 7.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly Pen PathMainPen = new(PathMainBrush, 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private static readonly SolidColorBrush StartFillBrush = new(Color.FromArgb(240, 0, 229, 255));
    private static readonly Pen StartBorderPen = new(Brushes.White, 1.5);

    private static readonly SolidColorBrush TargetStrokeBrush = new(Color.FromArgb(240, 255, 64, 128));
    private static readonly Pen TargetOuterPen = new(TargetStrokeBrush, 2.0);
    private static readonly SolidColorBrush TargetInnerBrush = new(Color.FromArgb(240, 255, 64, 128));

    private static readonly SolidColorBrush CursorGlowBrush = new(Color.FromArgb(90, 255, 214, 0));
    private static readonly SolidColorBrush CursorCoreBrush = new(Color.FromArgb(255, 255, 214, 0));
    private static readonly Pen CursorBorderPen = new(Brushes.White, 1.5);

    private static readonly SolidColorBrush BadgeBgBrush = new(Color.FromArgb(210, 18, 19, 31));
    private static readonly Pen BadgeBorderPen = new(new SolidColorBrush(Color.FromArgb(120, 0, 229, 255)), 1.0);
    private static readonly SolidColorBrush BadgeTextBrush = new(Color.FromArgb(255, 0, 240, 255));
    private static readonly Typeface BadgeTypeface = new("Segoe UI", FontStyle.Normal, FontWeight.SemiBold);

    public void SetVirtualOrigin(int vLeft, int vTop)
    {
        _vLeft = vLeft;
        _vTop = vTop;
    }

    public void ShowTrajectory(IReadOnlyList<Point2D> points, Point2D start, Point2D target)
    {
        _pathPoints = points;
        _startPoint = start;
        _targetPoint = target;
        _currentPoint = start;
        _isActive = true;
        InvalidateVisual();
    }

    public void UpdateCurrentPoint(Point2D current)
    {
        _currentPoint = current;
        _isActive = true;
        InvalidateVisual();
    }

    public void Clear()
    {
        _isActive = false;
        _pathPoints = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (!_isActive) return;

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (scale <= 0.01) scale = 1.0;

        double ToDipX(double x) => (x - _vLeft) / scale;
        double ToDipY(double y) => (y - _vTop) / scale;

        // 1. Draw Curve Trajectory Path
        if (_pathPoints != null && _pathPoints.Count >= 2)
        {
            var geometry = new StreamGeometry();
            using (var sgc = geometry.Open())
            {
                double firstX = ToDipX(_pathPoints[0].X);
                double firstY = ToDipY(_pathPoints[0].Y);
                sgc.BeginFigure(new Point(firstX, firstY), false);

                for (int i = 1; i < _pathPoints.Count; i++)
                {
                    double px = ToDipX(_pathPoints[i].X);
                    double py = ToDipY(_pathPoints[i].Y);
                    sgc.LineTo(new Point(px, py));
                }
                sgc.EndFigure(false);
            }

            // Draw glowing under-layer and crisp main line
            context.DrawGeometry(null, PathGlowPen, geometry);
            context.DrawGeometry(null, PathMainPen, geometry);

            // 2. Draw Start Point (Cyan dot)
            double startX = ToDipX(_startPoint.X);
            double startY = ToDipY(_startPoint.Y);
            context.DrawEllipse(StartFillBrush, StartBorderPen, new Point(startX, startY), 4.5, 4.5);

            // 3. Draw Target Point (Pink/Red reticle)
            double targetX = ToDipX(_targetPoint.X);
            double targetY = ToDipY(_targetPoint.Y);
            context.DrawEllipse(null, TargetOuterPen, new Point(targetX, targetY), 7.0, 7.0);
            context.DrawEllipse(TargetInnerBrush, null, new Point(targetX, targetY), 2.5, 2.5);
        }

        // 4. Draw Current Cursor Position (Golden ripple & Coordinates Badge)
        double curX = ToDipX(_currentPoint.X);
        double curY = ToDipY(_currentPoint.Y);

        // Outer glow & Core dot
        context.DrawEllipse(CursorGlowBrush, null, new Point(curX, curY), 9.0, 9.0);
        context.DrawEllipse(CursorCoreBrush, CursorBorderPen, new Point(curX, curY), 4.5, 4.5);

        // Coordinate Badge Tooltip
        string coordText = $"X:{_currentPoint.X}  Y:{_currentPoint.Y}";
        var formatted = new FormattedText(
            coordText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            BadgeTypeface,
            11,
            BadgeTextBrush);

        double badgeWidth = formatted.Width + 14;
        double badgeHeight = formatted.Height + 8;
        double badgeX = curX + 14;
        double badgeY = curY - 26;

        // Ensure badge stays within screen edges
        if (badgeX + badgeWidth > Bounds.Width)
        {
            badgeX = curX - badgeWidth - 14;
        }
        if (badgeY < 6)
        {
            badgeY = curY + 16;
        }

        var badgeRect = new Rect(badgeX, badgeY, badgeWidth, badgeHeight);
        context.DrawRectangle(BadgeBgBrush, BadgeBorderPen, badgeRect, 4, 4);
        context.DrawText(formatted, new Point(badgeX + 7, badgeY + 4));
    }
}
