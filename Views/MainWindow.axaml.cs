using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MuAuto.Services;
using MuAuto.ViewModels;

namespace MuAuto.Views;

public partial class MainWindow : Window
{
    public bool IsExplicitExit { get; set; }

    /// <summary>初始尺寸是否已按屏幕算过（之后用户自己拖的大小不再覆盖）。</summary>
    private bool _initialSizeApplied;

    /// <summary>是否已挂上 Screens.Changed（改系统缩放 / 换显示器时重新收拢窗口）。</summary>
    private bool _screenHooksAttached;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // App 在 Show 之前能拿到 Screens 时已经算过了；拿不到时这里兜底
        FitToScreen();
        AttachScreenHooks();
    }

    /// <summary>
    /// 按当前屏幕的 DPI 缩放比例与工作区重算窗口初始尺寸（见 AdaptiveWindowSizing）。
    ///
    /// XAML 里的 Width=1180 Height=720 只是设计基准：在 1080p@150%（逻辑分辨率 1280×720）
    /// 这类缩放下窗口会比工作区还高，标题栏/底部按钮被挤出屏幕。这里按"工作区 ÷ 缩放"的
    /// DIP 尺寸夹到屏幕内；大屏则等比放大一些，不至于在 2K/4K 上显得太小。
    /// 由 App 在显示主窗口之前调用，保证用户看到的第一帧就是合适尺寸。
    /// </summary>
    public void FitToScreen()
    {
        if (_initialSizeApplied) return;

        try
        {
            Screen? screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen is null) return;

            double scale = screen.Scaling > 0 ? screen.Scaling : (RenderScaling > 0 ? RenderScaling : 1.0);
            AdaptiveWindowSize size = AdaptiveWindowSizing.ComputeForScreen(screen.WorkingArea, scale);

            Width = size.Width;
            Height = size.Height;
            _initialSizeApplied = true;
        }
        catch
        {
            // 拿不到屏幕信息就沿用 XAML 里的设计尺寸，不影响启动
        }
    }

    private void AttachScreenHooks()
    {
        if (_screenHooksAttached) return;
        _screenHooksAttached = true;

        try
        {
            Screens.Changed += OnScreensChanged;
        }
        catch
        {
            // 平台不支持屏幕变化通知时忽略
        }
    }

    /// <summary>
    /// 改系统缩放 / 换分辨率 / 把窗口拖到更小的显示器后，窗口若比新工作区还大就收拢回来。
    /// 只收不放：用户自己调小的尺寸不会被重置。
    /// </summary>
    private void OnScreensChanged(object? sender, EventArgs e)
    {
        try
        {
            if (WindowState != WindowState.Normal) return;

            Screen? screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen is null) return;

            double scale = screen.Scaling > 0 ? screen.Scaling : (RenderScaling > 0 ? RenderScaling : 1.0);
            double workWidth = screen.WorkingArea.Width / scale;
            double workHeight = screen.WorkingArea.Height / scale;

            if (!AdaptiveWindowSizing.ExceedsWorkArea(Width, Height, workWidth, workHeight)) return;

            AdaptiveWindowSize size = AdaptiveWindowSizing.Compute(workWidth, workHeight);
            Width = Math.Min(Width, size.Width);
            Height = Math.Min(Height, size.Height);
        }
        catch
        {
            // 尺寸收拢失败不应影响窗口继续使用
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_screenHooksAttached)
        {
            try
            {
                Screens.Changed -= OnScreensChanged;
            }
            catch
            {
                // ignore
            }

            _screenHooksAttached = false;
        }

        base.OnClosed(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is MainViewModel vm)
        {
            vm.RequestWindowMinimizeChanged += OnRequestWindowMinimizeChanged;
            vm.RequestWindowHideChanged += OnRequestWindowHideChanged;

            // 日志自动滚动：只在一批日志刷完时滚一次。
            // 之前订阅 CollectionChanged 是每条滚一次，日志一密就把 UI 拖垮 —— 那正是"日志太快会卡"的根源。
            vm.LogFlushed += OnLogFlushed;

            AttachMinimalModeHooks();
        }
    }

    // ================= 最小进程模式：活跃度与前后台状态 =================

    private bool _minimalModeHooksAttached;

    /// <summary>
    /// 挂上"用户还在"的探测与前后台状态同步。
    ///
    /// 用隧道（Tunnel）而不是冒泡：任何一个子控件处理掉事件（按钮、输入框、列表）都不影响我们收到，
    /// 否则点按钮、敲字、拖滚动条这些动作会被漏掉，导致明明在操作却被判为"空闲"。
    /// </summary>
    private void AttachMinimalModeHooks()
    {
        if (_minimalModeHooksAttached) return;
        _minimalModeHooksAttached = true;

        AddHandler(PointerMovedEvent, OnPointerActivity, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPointerActivity, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnPointerActivity, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyActivity, RoutingStrategies.Tunnel);

        Activated += (_, _) => UpdateWindowBackgroundState();
        Deactivated += (_, _) => UpdateWindowBackgroundState();
        Opened += (_, _) => UpdateWindowBackgroundState();

        // 显示/隐藏、最大化/最小化都会动这两个属性，覆盖所有入口（含右上角 ✕ 与托盘恢复）
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty || args.Property == WindowStateProperty)
            {
                UpdateWindowBackgroundState();
            }
        };

        UpdateWindowBackgroundState();
    }

    private void OnPointerActivity(object? sender, PointerEventArgs e)
        => (DataContext as MainViewModel)?.NotifyUserActivity();

    private void OnKeyActivity(object? sender, KeyEventArgs e)
        => (DataContext as MainViewModel)?.NotifyUserActivity();

    /// <summary>
    /// 后台 = 不可见 / 最小化 / 没激活。最小进程模式只在这种状态下自动进入 ——
    /// 用户正盯着窗口看的时候把窗口收走，是很糟糕的体验。
    /// </summary>
    private void UpdateWindowBackgroundState()
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsWindowBackground = !IsVisible || WindowState == WindowState.Minimized || !IsActive;
        }
    }

    private void OnLogFlushed(bool runtimeChanged, bool autoClickerChanged, bool taskChanged)
    {
        if (runtimeChanged)
        {
            ScrollLogToEnd("RuntimeLogScroll");
        }

        if (autoClickerChanged)
        {
            ScrollLogToEnd("AutoClickerLogScroll");
        }

        if (taskChanged)
        {
            ScrollLogToEnd("TaskLogScroll");
        }
    }

    /// <summary>
    /// 新日志写入后滚到底。延到 Background 优先级再滚，是因为此刻条目刚进集合、
    /// 布局还没重新测量，立刻 ScrollToEnd 会停在旧的末尾。
    /// </summary>
    private void ScrollLogToEnd(string scrollViewerName)
    {
        Dispatcher.UIThread.Post(
            () => this.FindControl<ScrollViewer>(scrollViewerName)?.ScrollToEnd(),
            DispatcherPriority.Background);
    }

    private void OnRequestWindowMinimizeChanged(bool isMinimized)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (isMinimized)
            {
                WindowState = WindowState.Minimized;
            }
            else
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            }
        });
    }

    /// <summary>
    /// 拾取屏幕坐标专用：把主窗口从屏幕上彻底移除（Hide），而不是最小化。
    /// 最小化仍会在任务栏留按钮、且还原时有系统动画，拾取场景下 Hide/Show 更干净。
    /// </summary>
    private void OnRequestWindowHideChanged(bool hide)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (hide)
            {
                Hide();
            }
            else
            {
                Show();
                Activate();
            }
        });
    }

    private async void OnSaveActionsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存动作文件",
            DefaultExtension = "json",
            SuggestedFileName = $"{vm.ActionFileName}.json",
            FileTypeChoices =
            [
                new FilePickerFileType("MuAuto 动作文件 (*.json)")
                {
                    Patterns = ["*.json"]
                }
            ]
        });

        if (file != null)
        {
            await vm.SaveActionFileAsync(file.Path.LocalPath);
        }
    }

    /// <summary>
    /// 日期输入框回车提交。
    /// 绑定用的是 <c>UpdateSourceTrigger=LostFocus</c>（这样打字途中不会一边报"格式错"一边描红），
    /// 所以回车时得把焦点挪走才会写回模型。挪到"保存任务"按钮上，顺手就能接着保存。
    /// </summary>
    private void OnStartDateKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        this.FindControl<Button>("TaskSaveButton")?.Focus();
    }

    private async void OnLoadActionsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "加载动作文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("MuAuto 动作文件 (*.json)")
                {
                    Patterns = ["*.json"]
                }
            ]
        });

        if (files != null && files.Count > 0)
        {
            await vm.LoadActionFileAsync(files[0].Path.LocalPath);
        }
    }

    private async void OnSaveConfigClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            await vm.SaveConfigAsync();
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!IsExplicitExit)
        {
            e.Cancel = true;
            Hide();
            if (DataContext is MainViewModel vm)
            {
                await vm.SaveConfigAsync();
            }
            return;
        }

        if (DataContext is MainViewModel mainVm)
        {
            await mainVm.SaveConfigAsync();
        }
        base.OnClosing(e);
    }
}