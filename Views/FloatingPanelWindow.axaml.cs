using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MuAuto.ViewModels;
using MuAuto.Windows;

namespace MuAuto.Views;

/// <summary>
/// 常驻悬浮控制台：录制 / 回放 / 暂停 / 停止 / 连点 / 急停。
///
/// 三条硬约束（缺一条就会"自动消失"）：
/// 1. 绝不能给主窗口当 Owner —— Avalonia 里 owner 隐藏时 owned window 会跟着隐藏；
/// 2. 关闭按钮只做 Hide，不销毁实例；
/// 3. OnClosing 拦截真实关闭，除非 App 正在整体退出。
/// </summary>
public partial class FloatingPanelWindow : Window
{
    /// <summary>App 整体退出前置为 true，否则窗口关不掉。</summary>
    public bool AllowClose { get; set; }

    public FloatingPanelWindow()
    {
        InitializeComponent();

        var dragArea = this.FindControl<Grid>("DragArea");
        if (dragArea != null)
        {
            dragArea.PointerPressed += OnDragAreaPointerPressed;
        }

        var hideButton = this.FindControl<Button>("HideButton");
        if (hideButton != null)
        {
            hideButton.Click += OnHideClicked;
        }

        // 面板上的操作也算"用户还在"：否则鼠标停在面板上不动时，
        // 最小进程模式会把用户正在用的控制器收走。
        AddHandler(PointerMovedEvent, OnPanelActivity, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPanelActivity, RoutingStrategies.Tunnel);
    }

    private void OnPanelActivity(object? sender, PointerEventArgs e)
        => (DataContext as MainViewModel)?.NotifyUserActivity();

    private void OnDragAreaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        try
        {
            BeginMoveDrag(e);
        }
        catch
        {
            // 拖动失败（例如指针已释放）不应影响面板本身
        }
    }

    private void OnHideClicked(object? sender, RoutedEventArgs e) => HidePanel();

    public void HidePanel()
    {
        Hide();

        if (DataContext is MainViewModel vm)
        {
            vm.ShowFloatingPanel = false;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // 从 Alt+Tab 与任务栏里剔除：常驻小面板不该混在窗口列表里
        var handle = TryGetPlatformHandle()?.Handle;
        if (handle is { } h && h != IntPtr.Zero)
        {
            try
            {
                long exStyle = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64();
                exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                NativeMethods.SetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
            }
            catch
            {
                // 改扩展样式失败不影响功能
            }
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HidePanel();
            return;
        }

        base.OnClosing(e);
    }
}
