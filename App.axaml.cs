using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using MuAuto.ViewModels;
using MuAuto.Views;

namespace MuAuto;

public partial class App : Application
{
    private MainViewModel? _viewModel;
    private FloatingPanelWindow? _floatingPanel;
    private bool _floatingPanelPlaced;
    private TrayIcon? _trayIcon;

    /// <summary>进最小进程模式时是我们把悬浮面板藏起来的 —— 退出时要还回去。</summary>
    private bool _floatingPanelHiddenByMinimalMode;

    /// <summary>
    /// 面板位置是否已有定论（来自配置里的保存位置，或已摆到默认角落）。
    /// 用于区分"还没摆过"和"摆在 (0,0)"——顶栏开关可能让面板在启动后才第一次 Show，
    /// 那时必须补一次默认角落定位，否则它会从屏幕左上角 (0,0) 冒出来，
    /// 而且退出时这个 (0,0) 还会被当成用户拖好的位置存进配置。
    /// </summary>
    private bool _floatingPanelPositioned;

    public override void Initialize()
    {
        // NumericUpDown.Value 的原生类型是 decimal?，用户把输入框清空时它会写 null。
        // 一旦绑定的属性不是可空类型，就会抛
        // "Could not convert '(null)' (null) to System.Int32"（延时的两个输入框已经踩过）。
        // 这里对所有 NumericUpDown 统一兜底：变 null 就回落到"允许的最小值"——
        // 注意不能一律用 0：连点间隔这类控件的 Minimum 是 1，回落成 0 会变成 0ms 疯狂连点。
        NumericUpDown.ValueProperty.Changed.AddClassHandler<NumericUpDown>((control, args) =>
        {
            if (args.NewValue is null)
            {
                control.Value = control.Minimum > 0m ? control.Minimum : 0m;
            }
        });

        try
        {
            AvaloniaXamlLoader.Load(this);
        }
        catch (XamlLoadException)
        {
            Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _viewModel = new MainViewModel();
            var window = new MainWindow
            {
                DataContext = _viewModel,
            };

            // 在显示之前就按屏幕缩放比例/工作区把窗口尺寸算好，避免第一帧超出屏幕后再跳回来
            window.FitToScreen();

            desktop.MainWindow = window;

            SetupFloatingPanel(_viewModel);

            // 最小进程模式：VM 只管"该缩了"，真正收窗口/收面板这类窗口操作归 App
            _viewModel.MinimalModeChanged += isMinimal => OnMinimalModeChanged(isMinimal, window);

            // Setup System Tray
            SetupSystemTray(desktop, _viewModel, window);

            desktop.Exit += async (s, e) =>
            {
                if (_viewModel != null)
                {
                    _viewModel.EmergencyStop();
                    SaveFloatingPanelPosition();
                    await _viewModel.SaveConfigAsync();
                    _viewModel.Dispose();
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 创建常驻悬浮面板。刻意不传 owner：一旦挂到主窗口下，
    /// 主窗口最小化/隐藏时（录制、回放、拾取都会触发）面板会跟着消失。
    /// </summary>
    private void SetupFloatingPanel(MainViewModel vm)
    {
        try
        {
            _floatingPanel = new FloatingPanelWindow
            {
                DataContext = vm,
            };

            vm.RequestFloatingPanelVisibilityChanged += OnFloatingPanelVisibilityChanged;

            bool hasSavedPosition = vm.FloatingPanelLeft is not null && vm.FloatingPanelTop is not null;
            _floatingPanelPositioned = hasSavedPosition;
            if (hasSavedPosition)
            {
                _floatingPanel.Position = new PixelPoint(
                    (int)Math.Round(vm.FloatingPanelLeft!.Value),
                    (int)Math.Round(vm.FloatingPanelTop!.Value));
            }

            if (vm.ShowFloatingPanel)
            {
                _floatingPanel.Show();
                _floatingPanelPlaced = true;

                if (!hasSavedPosition)
                {
                    PlaceFloatingPanelAtDefaultCorner(_floatingPanel);
                    _floatingPanelPositioned = true;
                }
            }
        }
        catch
        {
            // 悬浮面板失败不应拖垮主程序
            _floatingPanel = null;
        }
    }

    private static void PlaceFloatingPanelAtDefaultCorner(FloatingPanelWindow panel)
    {
        try
        {
            var screen = panel.Screens.Primary;
            if (screen is null)
            {
                return;
            }

            double scale = panel.RenderScaling > 0 ? panel.RenderScaling : 1.0;
            int panelWidth = (int)Math.Round((panel.Width > 0 ? panel.Width : 224) * scale);
            var work = screen.WorkingArea;

            panel.Position = new PixelPoint(work.X + work.Width - panelWidth - 20, work.Y + 20);
        }
        catch
        {
            // 定位失败就让它留在默认位置
        }
    }

    private void OnFloatingPanelVisibilityChanged(bool show)
    {
        var panel = _floatingPanel;
        if (panel is null)
        {
            return;
        }

        if (show)
        {
            panel.Show();

            // 启动时面板是关的 → 之前没摆过位置，第一次显示必须补定位，
            // 否则会从 (0,0) 冒出来（WindowStartupLocation="Manual" 的默认就是左上角）。
            if (!_floatingPanelPositioned)
            {
                PlaceFloatingPanelAtDefaultCorner(panel);
                _floatingPanelPositioned = true;
            }

            _floatingPanelPlaced = true;
            panel.Activate();
        }
        else
        {
            panel.Hide();
        }
    }

    private void SaveFloatingPanelPosition()
    {
        var panel = _floatingPanel;
        if (panel is null || _viewModel is null || !_floatingPanelPlaced)
        {
            return;
        }

        try
        {
            // 不看 IsVisible：用户拖好位置后先把面板收起来再退出，位置也得留住
            var position = panel.Position;
            _viewModel.SetFloatingPanelPosition(position.X, position.Y);
        }
        catch
        {
            // 窗口已销毁时读不到位置，忽略
        }
    }

    // ================= 最小进程模式 =================

    /// <summary>
    /// VM 决定缩下去之后，由 App 做真正的窗口操作：
    /// 主窗口 Hide（不是最小化 —— 最小化还会留任务栏按钮和一张窗口缩略图），悬浮面板一并收起。
    ///
    /// 面板的隐藏走 Hide() 而不是 vm.ShowFloatingPanel = false，
    /// 因为后者是"用户偏好"，缩下去只是临时收起，退出时还要按偏好还回去。
    /// </summary>
    private void OnMinimalModeChanged(bool isMinimal, MainWindow window)
    {
        try
        {
            if (isMinimal)
            {
                var panel = _floatingPanel;
                if (panel is not null && panel.IsVisible)
                {
                    _floatingPanelHiddenByMinimalMode = true;
                    panel.Hide();
                }

                window.Hide();

                if (_trayIcon is not null)
                {
                    _trayIcon.ToolTipText = "MuAuto · 最小进程模式（定时任务与热键工作中，双击此处恢复）";
                }
            }
            else
            {
                if (_floatingPanelHiddenByMinimalMode)
                {
                    _floatingPanelHiddenByMinimalMode = false;

                    var panel = _floatingPanel;
                    if (panel is not null && _viewModel?.ShowFloatingPanel == true)
                    {
                        panel.Show();
                    }
                }

                if (_trayIcon is not null)
                {
                    _trayIcon.ToolTipText = "MuAuto - 鼠标录制与自动回放";
                }
            }
        }
        catch
        {
            // 窗口操作失败不应影响 VM 状态，更不能把程序带崩
        }
    }

    /// <summary>从托盘 / 二次启动 / 任何"把用户叫回来"的入口进来，先把最小模式解开。</summary>
    private static void RestoreFromMinimalMode()
    {
        if (Current is App app)
        {
            app._viewModel?.ExitMinimalMode();
        }
    }

    private void SetupSystemTray(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainViewModel vm,
        MainWindow window)
    {
        try
        {
            var trayIcon = new TrayIcon
            {
                Icon = window.Icon,
                ToolTipText = "MuAuto - 鼠标录制与自动回放",
                IsVisible = true
            };

            _trayIcon = trayIcon;

            trayIcon.Clicked += (s, e) => ShowMainWindow(desktop);

            var menu = new NativeMenu();

            var showItem = new NativeMenuItem("显示 MuAuto");
            showItem.Click += (s, e) => ShowMainWindow(desktop);
            menu.Add(showItem);

            var floatingItem = new NativeMenuItem("显示 / 隐藏悬浮面板");
            floatingItem.Click += (s, e) =>
            {
                if (_viewModel != null)
                {
                    _viewModel.ShowFloatingPanel = !_viewModel.ShowFloatingPanel;
                }
            };
            menu.Add(floatingItem);

            var minimalItem = new NativeMenuItem("🪶 最小进程模式 (进入 / 退出)");
            minimalItem.Click += (s, e) => _viewModel?.ToggleMinimalModeCommand.Execute(null);
            menu.Add(minimalItem);

            menu.Add(new NativeMenuItemSeparator());

            var recordItem = new NativeMenuItem("开始 / 停止录制 (F6)");
            recordItem.Click += (s, e) => vm.ToggleRecordCommand.Execute(null);
            menu.Add(recordItem);

            var playItem = new NativeMenuItem("开始 / 停止循环 (F7)");
            playItem.Click += (s, e) => vm.TogglePlayCommand.Execute(null);
            menu.Add(playItem);

            var pauseItem = new NativeMenuItem("回放 暂停 / 继续 (F11)");
            pauseItem.Click += (s, e) => vm.TogglePausePlaybackCommand.Execute(null);
            menu.Add(pauseItem);

            var clickItem = new NativeMenuItem("开始 / 停止连击 (F9)");
            clickItem.Click += (s, e) => vm.ToggleAutoClickerCommand.Execute(null);
            menu.Add(clickItem);

            var stopItem = new NativeMenuItem("紧急停止 (F8)");
            stopItem.Click += (s, e) => vm.EmergencyStopCommand.Execute(null);
            menu.Add(stopItem);

            menu.Add(new NativeMenuItemSeparator());

            var exitItem = new NativeMenuItem("退出 MuAuto");
            exitItem.Click += async (s, e) =>
            {
                window.IsExplicitExit = true;
                vm.EmergencyStop();
                SaveFloatingPanelPosition();
                await vm.SaveConfigAsync();
                vm.Dispose();

                // 面板的 OnClosing 会拦下普通关闭，退出前必须放行
                if (_floatingPanel != null)
                {
                    _floatingPanel.AllowClose = true;
                }

                desktop.Shutdown();
            };
            menu.Add(exitItem);

            trayIcon.Menu = menu;

            var trayIcons = new TrayIcons { trayIcon };
            TrayIcon.SetIcons(this, trayIcons);
        }
        catch
        {
            // If tray icon is not supported on platform, silently continue
        }
    }

    public static void ShowMainWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // 先把最小进程模式解开：界面定时器恢复了，窗口显示出来才是"活的"
        RestoreFromMinimalMode();

        if (desktop.MainWindow is Window window)
        {
            if (!window.IsVisible)
            {
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }
            window.Activate();

            var handle = window.TryGetPlatformHandle()?.Handle;
            if (handle != null && handle.Value != IntPtr.Zero)
            {
                Windows.NativeMethods.ShowWindow(handle.Value, Windows.NativeMethods.SW_RESTORE);
                Windows.NativeMethods.SetForegroundWindow(handle.Value);
            }
        }
    }

    public static void WakeupExistingInstance()
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            ShowMainWindow(desktop);
        }
    }
}