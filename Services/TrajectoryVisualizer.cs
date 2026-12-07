using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Threading;
using MuAuto.Mouse;
using MuAuto.Views;
using MuAuto.Windows;

namespace MuAuto.Services;

public class TrajectoryVisualizer : ITrajectoryVisualizer
{
    private TrajectoryOverlayWindow? _window;
    private bool _isDisposed;

    public bool IsEnabled { get; set; } = true;

    public void ShowTrajectory(IReadOnlyList<Point2D> points, Point2D start, Point2D target)
    {
        if (!IsEnabled || _isDisposed) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEnabled || _isDisposed) return;

            EnsureWindow();
            _window?.ShowTrajectory(points, start, target);
        });
    }

    public void UpdatePosition(Point2D current)
    {
        if (!IsEnabled || _isDisposed) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEnabled || _isDisposed) return;

            _window?.UpdatePosition(current);
        });
    }

    public void Clear()
    {
        if (_isDisposed) return;

        Dispatcher.UIThread.Post(() =>
        {
            _window?.Clear();
        });
    }

    public void Close()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window != null)
            {
                _window.Clear();
                _window.Close();
                _window = null;
            }
        });
    }

    private void EnsureWindow()
    {
        if (_window != null) return;

        int vLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (vWidth <= 0) vWidth = 1920;
        if (vHeight <= 0) vHeight = 1080;

        _window = new TrajectoryOverlayWindow
        {
            Position = new PixelPoint(vLeft, vTop),
            Width = vWidth,
            Height = vHeight
        };
        _window.SetVirtualOrigin(vLeft, vTop);
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Close();
    }
}
