using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Models;
using MuAuto.Services;
using MuAuto.Windows;

namespace MuAuto.ViewModels;

/// <summary>
/// 最小进程模式：主窗口退到后台并空闲一段时间后，把只服务界面的东西全部停掉，
/// 只留下"自动化能力"——即定时任务调度器与全局热键。
///
/// 停掉的（纯 UI 开销）：
///   · _cursorTimer  100ms 实时坐标刷新
///   · _aboutTimer   2s 内存读数刷新
///   · _logFlushTimer 120ms 日志批量上屏
///   · 空闲巡检定时器本身
///   · 主窗口与悬浮面板（由 App 负责隐藏）
///
/// 保留的（自动化能力）：
///   · _taskTimer    1s 定时任务调度 —— 缩下去之后任务照样按点跑
///   · 全局热键（F6~F11）—— 缩下去之后照样能录制/回放/急停
///   · 托盘图标与菜单
///
/// 进入之前还会做一次 GC + EmptyWorkingSet，把工作集物理页还给系统。
/// </summary>
public partial class MainViewModel
{
    /// <summary>空闲巡检间隔。5 秒一次，比 100ms 的坐标刷新便宜 50 倍，几乎测不出开销。</summary>
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(5);

    public const int MinMinimalIdleSeconds = 30;

    public const int MaxMinimalIdleSeconds = 86400; // 24 小时

    public const int DefaultMinimalIdleSeconds = 180;

    private DispatcherTimer? _minimalModeTimer;

    /// <summary>最后一次"用户还在"的时刻，Stopwatch 时基（Environment.TickCount64）。</summary>
    private long _lastActivityTicks;

    /// <summary>是否停在后台（主窗口不可见 / 最小化 / 没激活）。由窗口与 App 维护。</summary>
    private bool _isWindowBackground = true;

    /// <summary>
    /// 进入（true）/ 退出（false）最小进程模式的通知。
    /// App 据此隐藏或恢复主窗口与悬浮面板 —— 窗口实例在 App 手上，VM 不碰。
    /// </summary>
    public event Action<bool>? MinimalModeChanged;

    // ================= 可绑定状态 =================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimalModeStatusText))]
    [NotifyPropertyChangedFor(nameof(MinimalModeButtonText))]
    private bool _isMinimalMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimalModeIdleSummary))]
    private bool _minimalModeEnabled = true;

    /// <summary>
    /// 空闲多少秒后自动进入。类型必须是 decimal?（NumericUpDown.Value 的原生类型），
    /// 清空输入框时它写 null，绑到 int 上会抛转换异常 —— 延时的两个框已经踩过这个坑。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimalModeIdleSecondsValue))]
    [NotifyPropertyChangedFor(nameof(MinimalModeIdleSummary))]
    private decimal? _minimalModeIdleSeconds = DefaultMinimalIdleSeconds;

    /// <summary>业务逻辑用的整秒值：null / 越界都夹回安全区间。</summary>
    public int MinimalModeIdleSecondsValue => ClampMinimalIdleSeconds((int)(MinimalModeIdleSeconds ?? DefaultMinimalIdleSeconds));

    /// <summary>改了阈值就重新开始数，免得改小之后立刻就被收走。</summary>
    partial void OnMinimalModeIdleSecondsChanged(decimal? value)
        => _lastActivityTicks = Environment.TickCount64;

    public string MinimalModeStatusText => IsMinimalMode
        ? "🪶 已进入最小进程模式：界面已收起，定时任务与热键仍在工作"
        : "🖥 完整模式：界面常驻，实时坐标与内存读数每秒刷新";

    public string MinimalModeButtonText => IsMinimalMode ? "↩ 恢复完整模式" : "🪶 立即进入最小进程模式";

    public string MinimalModeIdleSummary => MinimalModeEnabled
        ? $"后台空闲 {FormatDuration(MinimalModeIdleSecondsValue)}后自动进入"
        : "自动进入已关闭（仍可从托盘或下面的按钮手动进入）";

    public string MinimalModeHintText =>
        "计时从「主窗口最小化 / 被隐藏 / 失去焦点」开始，窗口在前台时不计时——正看着界面时不会被收走。"
        + "录制、回放、连点、拾取坐标进行中也不会进入，跑完重新计时。"
        + "缩下去后主窗口会收进托盘（任务栏不留按钮），点托盘图标或启动一次 MuAuto 即可恢复。"
        + "留下的能力：定时任务照常按点执行、F6~F11 热键照常响应、托盘菜单可用；"
        + "停掉的：100ms 实时坐标刷新、2 秒一次的内存读数、日志批量上屏，以及主窗口和悬浮面板。"
        + "进入时会做一次 GC 并调用 EmptyWorkingSet 把工作集物理页还给系统，所以读数会明显下降；"
        + "重新打开界面时会有一部分页面回到工作集，读数回升属于正常现象。";

    /// <summary>纯函数：夹取空闲秒数。抽出来是为了自检能直接测。</summary>
    internal static int ClampMinimalIdleSeconds(int seconds)
    {
        if (seconds < MinMinimalIdleSeconds) return MinMinimalIdleSeconds;
        return seconds > MaxMinimalIdleSeconds ? MaxMinimalIdleSeconds : seconds;
    }

    // ================= 生命周期 =================

    /// <summary>构造函数尾部调用：起空闲巡检定时器。</summary>
    private void InitializeMinimalMode()
    {
        _lastActivityTicks = Environment.TickCount64;
        StartIdleWatch();
    }

    private void StartIdleWatch()
    {
        if (_minimalModeTimer is not null) return;

        _minimalModeTimer = new DispatcherTimer { Interval = IdleCheckInterval };
        _minimalModeTimer.Tick += (_, _) => CheckIdleForMinimalMode();
        _minimalModeTimer.Start();
    }

    private void StopIdleWatch()
    {
        _minimalModeTimer?.Stop();
        _minimalModeTimer = null;
    }

    // ================= 窗口状态回调（由视图/App 维护） =================

    /// <summary>
    /// 主窗口是否处于"后台"（隐藏 / 最小化 / 失去激活）。
    /// 只有后台空闲才算数 —— 用户正盯着窗口看的时候把它收走是很糟糕的体验。
    /// </summary>
    public bool IsWindowBackground
    {
        get => _isWindowBackground;
        set
        {
            if (_isWindowBackground == value) return;
            _isWindowBackground = value;

            // 一回到前台就重新开始计时，别让"刚切回来还没来得及动鼠标"就又被收走
            _lastActivityTicks = Environment.TickCount64;
        }
    }

    /// <summary>用户在主窗口上有任何操作（鼠标移动/点击/滚轮/按键）。</summary>
    public void NotifyUserActivity()
    {
        _lastActivityTicks = Environment.TickCount64;

        // 人回来了，界面得恢复刷新；但不主动弹窗口 —— 可能只是热键触发了录制
        if (IsMinimalMode)
        {
            ExitMinimalMode();
        }
    }

    // ================= 进入 / 退出 =================

    /// <summary>
    /// 巡检：后台空闲够久就缩下去。
    /// 自动化运行期间（录制/回放/连点/拾取/倒计时）不进入 —— 那时面板是用户的控制器，
    /// 收走等于把方向盘拔了；同时把计时基准往前推，等它跑完再重新数。
    /// </summary>
    internal void CheckIdleForMinimalMode()
    {
        if (IsMinimalMode) return;

        if (IsAutomationBusy)
        {
            _lastActivityTicks = Environment.TickCount64;
            return;
        }

        // 窗口在前台 = 用户在用，不进
        if (!IsWindowBackground)
        {
            _lastActivityTicks = Environment.TickCount64;
            return;
        }

        if (!MinimalModeEnabled) return;

        long idleMs = Environment.TickCount64 - _lastActivityTicks;
        if (idleMs < MinimalModeIdleSecondsValue * 1000L) return;

        EnterMinimalMode();
    }

    /// <summary>录制 / 回放 / 连点 / 拾取 / 延时倒计时 —— 这些时候界面不能被收走。</summary>
    private bool IsAutomationBusy =>
        State is AppState.Recording or AppState.Playing or AppState.Clicking
              or AppState.PickingCoordinate or AppState.Stopping or AppState.EmergencyStopping
        || IsCountingDown;

    /// <summary>手动入口（设置页按钮 / 托盘菜单）。</summary>
    [RelayCommand]
    private void EnterMinimalModeNow()
    {
        if (IsAutomationBusy)
        {
            AppendLog(RuntimeLog, LogLevel.Warn, "正在录制/回放/连点，不能进入最小进程模式");
            return;
        }

        EnterMinimalMode();
    }

    [RelayCommand]
    private void ExitMinimalModeNow() => ExitMinimalMode();

    [RelayCommand]
    private void ToggleMinimalMode()
    {
        if (IsMinimalMode) ExitMinimalMode();
        else EnterMinimalModeNow();
    }

    /// <summary>缩下去：停界面定时器、停巡检、交还工作集，然后通知 App 隐藏窗口。</summary>
    public void EnterMinimalMode()
    {
        if (IsMinimalMode) return;

        IsMinimalMode = true;

        // 只停服务界面的定时器。_taskTimer 一动不动 —— 那是"最小进程模式"必须保住的能力。
        _cursorTimer?.Stop();
        _aboutTimer?.Stop();

        // 日志定时器停之前先把队列里剩下的刷一次，否则进最小模式前一瞬的日志就永远丢在队列里
        FlushLogs();
        _logFlushTimer?.Stop();

        // 必须置空：StartLogFlushTimer 是靠 "== null 才新建" 判断的，
        // 只 Stop 不置空的话退出时重启不了（自检第 36 项抓到的就是这个）
        _logFlushTimer = null;

        // 自己也不用再巡检了，等退出时重启
        StopIdleWatch();

        AppendLog(RuntimeLog, LogLevel.Info,
            "进入最小进程模式：界面定时器已暂停，定时任务调度与全局热键继续工作");
        FlushLogs(); // 刚写的那条得手动刷，日志定时器已经停了

        _logger.Info($"进入最小进程模式（空闲 {MinimalModeIdleSecondsValue} 秒触发）");

        MinimalModeChanged?.Invoke(true);

        // 放到后台线程并且等窗口真的收起来再裁内存，否则界面的收尾分配会把刚压下去的工作集又顶回来
        _ = TrimMemoryAsync();
    }

    /// <summary>恢复：把界面定时器全部接回来。窗口显不显示由调用方决定。</summary>
    public void ExitMinimalMode()
    {
        _lastActivityTicks = Environment.TickCount64;

        if (!IsMinimalMode)
        {
            return;
        }

        IsMinimalMode = false;

        _cursorTimer?.Start();
        _aboutTimer?.Start();
        StartLogFlushTimer();

        AppendLog(RuntimeLog, LogLevel.Info, "已退出最小进程模式，界面刷新恢复");
        FlushLogs();

        StartIdleWatch();

        MinimalModeChanged?.Invoke(false);
    }

    // ================= 内存收尾 =================

    /// <summary>
    /// 压工作集。分两步：先让 GC 把死对象真正回收，再让系统把剩下的物理页换出。
    /// 顺序不能反 —— 先 EmptyWorkingSet 再 GC 的话，GC 碰过的页会立刻又被拉回来。
    /// </summary>
    private static async Task TrimMemoryAsync()
    {
        try
        {
            // 给窗口隐藏与消息队列一个喘息的窗口，别和 UI 线程抢
            await Task.Delay(700).ConfigureAwait(false);

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            NativeMethods.EmptyWorkingSet(NativeMethods.GetCurrentProcess());
        }
        catch
        {
            // 裁内存失败不影响任何功能，静默即可
        }
    }

    // ================= 自检探针 =================

    /// <summary>各定时器是否在跑。自检靠它们判断"该停的停了、该留的留着"。</summary>
    internal bool IsCursorTimerRunning => _cursorTimer?.IsEnabled == true;

    internal bool IsAboutTimerRunning => _aboutTimer?.IsEnabled == true;

    internal bool IsLogFlushTimerRunning => _logFlushTimer?.IsEnabled == true;

    internal bool IsTaskSchedulerRunning => _taskTimer?.IsEnabled == true;

    internal bool IsIdleWatchRunning => _minimalModeTimer?.IsEnabled == true;

    /// <summary>把空闲计时基准往后拨 N 毫秒，自检用来免等待地制造"已空闲很久"。</summary>
    internal void FakeIdleFor(long milliseconds)
        => _lastActivityTicks = Environment.TickCount64 - milliseconds;
}
