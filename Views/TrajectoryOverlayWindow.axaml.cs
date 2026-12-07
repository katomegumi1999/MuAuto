using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using MuAuto.Mouse;
using MuAuto.Windows;

namespace MuAuto.Views;

public partial class TrajectoryOverlayWindow : Window
{
    private TrajectoryOverlayCanvas? _canvas;

    public TrajectoryOverlayWindow()
    {
        InitializeComponent();
        _canvas = this.FindControl<TrajectoryOverlayCanvas>("Canvas");
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        var handle = TryGetPlatformHandle()?.Handle;
        if (handle.HasValue && handle.Value != IntPtr.Zero)
        {
            try
            {
                long exStyle = NativeMethods.GetWindowLongPtr(handle.Value, NativeMethods.GWL_EXSTYLE).ToInt64();
                exStyle |= NativeMethods.WS_EX_TRANSPARENT |
                           NativeMethods.WS_EX_LAYERED |
                           NativeMethods.WS_EX_TOOLWINDOW |
                           NativeMethods.WS_EX_NOACTIVATE;
                NativeMethods.SetWindowLongPtr(handle.Value, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

                int vLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                int vWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                int vHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

                if (vWidth > 0 && vHeight > 0)
                {
                    NativeMethods.SetWindowPos(handle.Value, NativeMethods.HWND_TOPMOST, vLeft, vTop, vWidth, vHeight, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                }
            }
            catch
            {
                // Silently continue if platform handle modification fails
            }
        }
    }

    public void SetVirtualOrigin(int vLeft, int vTop)
    {
        _canvas?.SetVirtualOrigin(vLeft, vTop);
    }

    public void ShowTrajectory(IReadOnlyList<Point2D> points, Point2D start, Point2D target)
    {
        _canvas?.ShowTrajectory(points, start, target);
    }

    public void UpdatePosition(Point2D current)
    {
        _canvas?.UpdateCurrentPoint(current);
    }

    public void Clear()
    {
        _canvas?.Clear();
    }
}
