using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Models;
using MuAuto.Mouse;
using MuAuto.Services;
using MuAuto.Windows;

namespace MuAuto.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly ILoggerService _logger;
    private readonly IConfigService _configService;
    private readonly IHotkeyService _hotkeyService;
    private readonly IInputRecorder _recorder;
    private readonly IActionPlayer _player;
    private readonly ITrajectoryVisualizer _visualizer;
    private readonly IAutoClickerService _autoClicker;
    private readonly IAutoStartService _autoStartService;
    private readonly CoordinatePicker _coordPicker = new();

    private CancellationTokenSource? _playCts;
    private CancellationTokenSource? _recordCts;
    private CancellationTokenSource? _clickCts;
    private DispatcherTimer? _cursorTimer;
    private AppConfig _config;

    public event Action<bool>? RequestWindowMinimizeChanged;

    /// <summary>
    /// 拾取屏幕坐标期间的窗口隐藏请求：true = 彻底隐藏（不是最小化），false = 恢复显示。
    /// 与最小化分开走，因为拾取时主窗口必须从屏幕上完全消失，否则它会挡住待拾取的目标。
    /// </summary>
    public event Action<bool>? RequestWindowHideChanged;

    /// <summary>
    /// 悬浮面板的显示/隐藏请求。窗口实例由 App 持有（不能随主窗口一起销毁）。
    /// </summary>
    public event Action<bool>? RequestFloatingPanelVisibilityChanged;

    private bool _windowHiddenForPicking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(CanRecord))]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    [NotifyPropertyChangedFor(nameof(CanClick))]
    [NotifyPropertyChangedFor(nameof(IsRecording))]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    [NotifyPropertyChangedFor(nameof(IsClicking))]
    [NotifyPropertyChangedFor(nameof(IsPickingCoordinate))]
    [NotifyPropertyChangedFor(nameof(RecordButtonText))]
    [NotifyPropertyChangedFor(nameof(PlayButtonText))]
    [NotifyPropertyChangedFor(nameof(AutoClickerButtonText))]
    [NotifyPropertyChangedFor(nameof(PickCoordinateButtonText))]
    [NotifyPropertyChangedFor(nameof(PlaybackPauseButtonText))]
    [NotifyPropertyChangedFor(nameof(CanPausePlayback))]
    [NotifyPropertyChangedFor(nameof(ShortStateText))]
    private AppState _state = AppState.Idle;

    /// <summary>
    /// 回放是否处于暂停。刻意不塞进 AppState 枚举：
    /// 暂停时 State 仍是 Playing，这样"停止"、"急停"、CanPlay 等既有判断全部无需改动。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(PlaybackPauseButtonText))]
    [NotifyPropertyChangedFor(nameof(CanPausePlayback))]
    [NotifyPropertyChangedFor(nameof(ShortStateText))]
    private bool _isPlaybackPaused;

    public string RecordButtonText => IsRecording ? $"⏹ 完成录制 ({HotkeyRecord})" : $"🔴 开始录制 ({HotkeyRecord})";
    public string PlayButtonText => IsPlaying ? $"⏹ 停止播放 ({HotkeyPlay})" : $"▶ 开始播放 ({HotkeyPlay})";
    public string AutoClickerButtonText => IsClicking ? $"⏹ 停止连击 ({HotkeyAutoClicker})" : $"▶ 开始连击 ({HotkeyAutoClicker})";
    public string PickCoordinateButtonText => IsPickingCoordinate ? "⏳ 点击屏幕任意处以捕获 (ESC取消)" : "🎯 拾取屏幕坐标";
    public string PlaybackPauseButtonText => IsPlaybackPaused ? "▶ 继续" : "⏸ 暂停";

    /// <summary>悬浮面板用的极简状态词。面板只有 200px 宽，完整 StateText 放不下。</summary>
    public string ShortStateText => State switch
    {
        AppState.Idle => "空闲",
        AppState.Recording => "录制中",
        AppState.Ready => "已就绪",
        AppState.Playing => IsPlaybackPaused ? "已暂停" : "回放中",
        AppState.Clicking => "连点中",
        AppState.PickingCoordinate => "拾取中",
        AppState.Stopping => "停止中",
        AppState.EmergencyStopping => "急停中",
        _ => "—"
    };

    public string StateText => State == AppState.Playing && IsPlaybackPaused
        ? "回放已暂停 (Paused)"
        : State switch
        {
            AppState.Idle => "空闲 (Idle)",
            AppState.Recording => "正在录制鼠标与键盘... (Recording)",
            AppState.Ready => "已就绪 (Ready)",
            AppState.Playing => "正在回放中... (Playing)",
            AppState.Clicking => "正在连击中... (Clicking)",
            AppState.PickingCoordinate => "请在屏幕上点击目标位置 (按ESC取消)...",
            AppState.Stopping => "正在停止... (Stopping)",
            AppState.EmergencyStopping => "紧急停止中... (Emergency Stopping)",
            _ => "未知"
        };

    public bool CanRecord => State is AppState.Idle or AppState.Ready;
    public bool CanPlay => State == AppState.Ready && ActionCount > 0;
    public bool CanClick => State is AppState.Idle or AppState.Ready;
    public bool IsRecording => State == AppState.Recording;
    public bool IsPlaying => State == AppState.Playing;
    public bool IsClicking => State == AppState.Clicking;
    public bool IsPickingCoordinate => State == AppState.PickingCoordinate;

    /// <summary>只有回放进行中才允许暂停；暂停中仍允许再次点击（即继续）。</summary>
    public bool CanPausePlayback => IsPlaying && !IsCountingDown;

    [ObservableProperty]
    private int _actionCount;

    [ObservableProperty]
    private string _actionFileName = "未命名动作";

    [ObservableProperty]
    private string _loopStatusText = "未运行";

    /// <summary>顶栏下面那条消息带的时间戳（LoopStatusText 每次变化时刷新）。</summary>
    [ObservableProperty]
    private string _messageTimeText = "—";

    partial void OnLoopStatusTextChanged(string value)
    {
        MessageTimeText = DateTime.Now.ToString("HH:mm:ss");
    }

    // ================= 运行日志（虚拟队列 + 批量刷新） =================
    /// <summary>界面上最多保留多少条，超出丢最旧的 —— 无限循环回放时不能让集合无限膨胀。</summary>
    private const int MaxLogEntries = 400;

    /// <summary>
    /// 队列里最多积压多少条。超过说明生产速度远超刷出速度，直接丢最旧的，
    /// 否则后台狂刷时内存会被吃穿（每批还会在日志里明说丢了多少条）。
    /// </summary>
    private const int MaxPendingLogEntries = 2000;

    /// <summary>每个刷新周期最多往界面塞多少条，保证单次 tick 的 UI 工作量有界。</summary>
    private const int MaxLogFlushPerTick = 80;

    /// <summary>
    /// 刷新间隔。120ms ≈ 8 次/秒，肉眼仍算实时，但把这段时间内的 N 条日志
    /// 合并成 1 批 UI 通知 —— 这是"日志太快导致卡"的真正解法：
    /// 卡的不是写入，是每条日志都触发一次容器生成 + 布局 + 滚动。
    /// </summary>
    private static readonly TimeSpan LogFlushInterval = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// 循环进度写日志的最小间隔。首轮 / 末轮不受这个限制，必写。
    /// 数值取 300ms（≈3 条/秒）：正常宏回放一轮远大于这个时间，所以是逐轮一行；
    /// 零间隔的无限循环才会被合并，避免把队列打满。
    /// </summary>
    private const int LoopProgressLogMinIntervalMs = 300;

    /// <summary>上一次写「循环进度」日志的时刻，用于节流。只在 UI 线程读写。</summary>
    private DateTime _lastLoopProgressLogUtc = DateTime.MinValue;

    /// <summary>上一次写「连点进度」日志的时刻，用于节流。只在 UI 线程读写。</summary>
    private DateTime _lastClickerProgressLogUtc = DateTime.MinValue;

    /// <summary>
    /// 循环进度该不该写进日志。
    ///
    /// 旧实现只在「第 1 轮 / 最后一轮 / 每 10 轮」写，导致 11 轮的循环从第 1 轮
    /// 到第 11 轮之间一行都不出 —— 看起来像卡死（用户实际就是这么反馈的）。
    /// 现在改成每轮都写，只用一个最小间隔兜住零间隔无限循环。
    /// </summary>
    internal static bool ShouldLogProgress(int current, int total, DateTime lastLogUtc, DateTime nowUtc, int minIntervalMs)
    {
        if (current <= 1) return true;                        // 首轮必写
        if (total > 0 && current >= total) return true;       // 末轮必写
        return (nowUtc - lastLogUtc).TotalMilliseconds >= minIntervalMs;
    }

    /// <summary>
    /// 坐标格式化。多显示器时 X / Y 可能是负数（副屏挂在主屏左边或上方），别把负号吞掉。
    /// </summary>
    internal static string FormatPoint(int x, int y) => $"X: {x}, Y: {y}";

    /// <summary>
    /// 取真实光标位置作为「落点」。
    ///
    /// 不能用动作文件里最后一个动作的坐标：开启落点抖动（EndpointJitter）后，
    /// 引擎会在目标附近做随机偏移，实际落点和文件里记的能差几十像素。
    /// 读真实光标，才是用户真正想知道的那个点。
    /// </summary>
    internal static string CaptureCursorPoint()
        => NativeMethods.GetCursorPos(out var pt) ? FormatPoint(pt.x, pt.y) : "读取失败";

    /// <summary>Tab1「运行日志」：录制 / 回放 / 热键 / 启动自检。</summary>
    public ObservableCollection<RuntimeLogEntry> RuntimeLog { get; } = [];

    /// <summary>Tab2「连点运行日志」：连点器的启动参数、进度里程碑、结束统计。</summary>
    public ObservableCollection<RuntimeLogEntry> AutoClickerLog { get; } = [];

    /// <summary>Tab4「任务运行日志」：定时任务的调度触发、脚本输出、退出码。</summary>
    public ObservableCollection<RuntimeLogEntry> TaskLog { get; } = [];

    // 后台线程只往队列里塞，绝不直接碰 ObservableCollection。
    // 跨线程改 ObservableCollection 会崩，但跨线程 Enqueue 是安全的 —— 这是整个方案成立的前提。
    private readonly ConcurrentQueue<RuntimeLogEntry> _runtimeLogQueue = new();
    private readonly ConcurrentQueue<RuntimeLogEntry> _autoClickerLogQueue = new();
    private readonly ConcurrentQueue<RuntimeLogEntry> _taskLogQueue = new();

    private DispatcherTimer? _logFlushTimer;
    private int _droppedLogCount;

    [ObservableProperty]
    private int _runtimeLogCount;

    [ObservableProperty]
    private int _autoClickerLogCount;

    [ObservableProperty]
    private int _taskLogCount;

    /// <summary>一批日志刷进界面后触发（runtimeChanged, clickerChanged, taskChanged）。视图据此做一次滚动到底。</summary>
    public event Action<bool, bool, bool>? LogFlushed;

    private void StartLogFlushTimer()
    {
        if (_logFlushTimer is not null) return;

        _logFlushTimer = new DispatcherTimer { Interval = LogFlushInterval };
        _logFlushTimer.Tick += (_, _) => FlushLogs();
        _logFlushTimer.Start();
    }

    /// <summary>
    /// 入队即返回，可在任意线程调用。界面上屏由 <see cref="FlushLogs"/> 批量完成。
    /// 参数 target 只用来区分走哪个队列，保持调用点写法不变。
    /// </summary>
    private void AppendLog(ObservableCollection<RuntimeLogEntry> target, LogLevel level, string message)
    {
        ConcurrentQueue<RuntimeLogEntry> queue =
            ReferenceEquals(target, AutoClickerLog) ? _autoClickerLogQueue
            : ReferenceEquals(target, TaskLog) ? _taskLogQueue
            : _runtimeLogQueue;

        queue.Enqueue(new RuntimeLogEntry(DateTime.Now, level, message));

        while (queue.Count > MaxPendingLogEntries && queue.TryDequeue(out _))
        {
            Interlocked.Increment(ref _droppedLogCount);
        }
    }

    private void FlushLogs()
    {
        bool runtimeChanged = DrainQueue(_runtimeLogQueue, RuntimeLog);
        bool clickerChanged = DrainQueue(_autoClickerLogQueue, AutoClickerLog);
        bool taskChanged = DrainQueue(_taskLogQueue, TaskLog);

        int dropped = Interlocked.Exchange(ref _droppedLogCount, 0);
        if (dropped > 0)
        {
            AppendLogDirect(RuntimeLog, LogLevel.Warn, $"日志产生过快，已丢弃最旧的 {dropped} 条（界面最多保留 {MaxLogEntries} 条）");
            runtimeChanged = true;
        }

        if (!runtimeChanged && !clickerChanged && !taskChanged) return;

        RuntimeLogCount = RuntimeLog.Count;
        AutoClickerLogCount = AutoClickerLog.Count;
        TaskLogCount = TaskLog.Count;
        LogFlushed?.Invoke(runtimeChanged, clickerChanged, taskChanged);
    }

    private static bool DrainQueue(ConcurrentQueue<RuntimeLogEntry> queue, ObservableCollection<RuntimeLogEntry> target)
    {
        bool changed = false;
        int taken = 0;

        while (taken < MaxLogFlushPerTick && queue.TryDequeue(out RuntimeLogEntry? entry))
        {
            target.Add(entry!);
            taken++;
            changed = true;
        }

        if (changed)
        {
            TrimToMax(target);
        }

        return changed;
    }

    private static void TrimToMax(ObservableCollection<RuntimeLogEntry> target)
    {
        while (target.Count > MaxLogEntries)
        {
            target.RemoveAt(0);
        }
    }

    /// <summary>直接落到集合：仅限 UI 线程，用于"清空 / 丢弃提示"这类必须立刻可见的行。</summary>
    private static void AppendLogDirect(ObservableCollection<RuntimeLogEntry> target, LogLevel level, string message)
    {
        target.Add(new RuntimeLogEntry(DateTime.Now, level, message));
        TrimToMax(target);
    }

    [RelayCommand]
    private void ClearRuntimeLog()
    {
        RuntimeLog.Clear();
        while (_runtimeLogQueue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _droppedLogCount, 0);

        AppendLogDirect(RuntimeLog, LogLevel.Info, "日志已清空");
        RuntimeLogCount = RuntimeLog.Count;
        LogFlushed?.Invoke(true, false, false);
    }

    [RelayCommand]
    private void ClearAutoClickerLog()
    {
        AutoClickerLog.Clear();
        while (_autoClickerLogQueue.TryDequeue(out _)) { }

        AppendLogDirect(AutoClickerLog, LogLevel.Info, "连点日志已清空");
        AutoClickerLogCount = AutoClickerLog.Count;
        LogFlushed?.Invoke(false, true, false);
    }

    [RelayCommand]
    private void ClearTaskLog()
    {
        TaskLog.Clear();
        while (_taskLogQueue.TryDequeue(out _)) { }

        AppendLogDirect(TaskLog, LogLevel.Info, "任务日志已清空");
        TaskLogCount = TaskLog.Count;
        LogFlushed?.Invoke(false, false, true);
    }

    /// <summary>
    /// 启动时输出一次软件自检 + 系统版本信息（写进 Tab1 的运行日志）。
    /// 纯只读：不注入输入、不改配置、不写任何文件（不再往 recordings/ 丢写入探测文件）。
    /// </summary>
    private void EmitStartupDiagnostics()
    {
        AppendLog(RuntimeLog, LogLevel.Info, "———— MuAuto 启动 ————");

        try
        {
            int recordingCount = EnumerateRecordingFiles().Count;
            IReadOnlyList<StartupDiagnostics.Line> lines = StartupDiagnostics.Collect(
                _registeredHotkeyCount,
                _hotkeyTotalCount,
                recordingCount,
                ConfigFilePath,
                RecordingsDirectoryPath);

            foreach (StartupDiagnostics.Line line in lines)
            {
                AppendLog(RuntimeLog, line.Level, line.Message);
            }

            if (RecordDelaySecondsValue > 0 || PlayDelaySecondsValue > 0)
            {
                AppendLog(RuntimeLog, LogLevel.Info,
                    $"延时启动已开启：录制 {FormatDuration(RecordDelaySecondsValue)} / 回放 {FormatDuration(PlayDelaySecondsValue)}（0 表示立即开始）");
            }
        }
        catch (Exception ex)
        {
            _logger.Error("启动自检输出失败", ex);
            AppendLog(RuntimeLog, LogLevel.Warn, "启动自检未能完成: " + ex.Message);
        }
    }

    // Loop settings
    [ObservableProperty]
    private int _loopCount = 10;

    /// <summary>
    /// 悬浮面板上可以直接输入循环次数，NumericUpDown 在失焦前可能把越界文本原样写进绑定，
    /// 所以在这里兜一次底（负数会被播放引擎当成"无限"，静默行为太危险）。
    /// </summary>
    partial void OnLoopCountChanged(int value)
    {
        if (value < 0)
        {
            LoopCount = 0;
        }
        else if (value > 999999)
        {
            LoopCount = 999999;
        }
    }

    [ObservableProperty]
    private int _loopIntervalMs = 1000;

    [ObservableProperty]
    private bool _randomInterval;

    [ObservableProperty]
    private int _randomIntervalMinMs = 800;

    [ObservableProperty]
    private int _randomIntervalMaxMs = 1500;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedRateText))]
    private double _speedRate = 1.0;

    public string SpeedRateText => SpeedRate switch
    {
        <= 0.95 => $"{SpeedRate:0.0}x (放缓慢速)",
        >= 1.05 => $"{SpeedRate:0.0}x (加速运行)",
        _ => "1.0x (正常原速)"
    };

    [RelayCommand]
    public void SetSpeedRate(string rateStr)
    {
        if (double.TryParse(rateStr, System.Globalization.CultureInfo.InvariantCulture, out double rate))
        {
            SpeedRate = Math.Round(rate, 2);
        }
    }

    // Human mouse settings
    [ObservableProperty]
    private bool _humanMouseEnabled = true;

    [ObservableProperty]
    private bool _showTrajectoryOverlay = true;

    [ObservableProperty]
    private string _currentMousePosText = "X: 0, Y: 0";

    partial void OnShowTrajectoryOverlayChanged(bool value)
    {
        _visualizer.IsEnabled = value;
        if (!value)
        {
            _visualizer.Clear();
        }
    }

    private bool _isLoadingConfig;

    [ObservableProperty]
    private string _trajectoryType = "Human";

    partial void OnTrajectoryTypeChanged(string value)
    {
        if (_isLoadingConfig) return;
        ApplyTrajectoryPreset(value);
    }

    /// <summary>
    /// 切换轨迹算法模式时，自动加载该模式的推荐预设参数。
    /// </summary>
    public void ApplyTrajectoryPreset(string type)
    {
        switch (type)
        {
            case "Linear":
                Randomness = 0.0;
                ControlPointOffset = 10;
                SpeedRandomness = 0.0;
                EndpointJitter = false;
                break;

            case "Bezier":
                Randomness = 0.20;
                ControlPointOffset = 80;
                SpeedRandomness = 0.0;
                EndpointJitter = false;
                break;

            case "Human":
            default:
                Randomness = 0.35;
                ControlPointOffset = 120;
                SpeedRandomness = 0.20;
                EndpointJitter = true;
                EndpointJitterRadius = 3;
                break;
        }
    }

    public IReadOnlyList<string> AvailableTrajectoryTypes { get; } = ["Human", "Bezier", "Linear"];

    [ObservableProperty]
    private double _randomness = 0.35;

    [ObservableProperty]
    private double _controlPointOffset = 120;

    [ObservableProperty]
    private double _speedRandomness = 0.20;

    [ObservableProperty]
    private bool _endpointJitter = true;

    [ObservableProperty]
    private int _endpointJitterRadius = 3;

    // Random delay
    [ObservableProperty]
    private bool _randomDelayEnabled;

    [ObservableProperty]
    private int _randomDelayMinMs = 50;

    [ObservableProperty]
    private int _randomDelayMaxMs = 150;

    // UI
    [ObservableProperty]
    private bool _hideWindowWhenRecording = true;

    [ObservableProperty]
    private bool _hideWindowWhenPlaying = true;

    [ObservableProperty]
    private bool _showWindowWhenFinished = true;

    [ObservableProperty]
    private bool _autoSaveRecordings = true;

    // ================= 录制文件自动清理 =================
    /// <summary>只清理 recordings/ 下的 record_*.json；latest_record.json 与用户手工放进来的文件不动。</summary>
    [ObservableProperty]
    private bool _autoCleanRecordings;

    [ObservableProperty]
    private int _recordingRetentionDays = 7;

    partial void OnRecordingRetentionDaysChanged(int value)
    {
        if (value < 1)
        {
            RecordingRetentionDays = 1;
        }
        else if (value > 3650)
        {
            RecordingRetentionDays = 3650;
        }
    }

    /// <summary>设置页里显示的"共几个文件 / 最早那个是哪天"的统计文案。</summary>
    [ObservableProperty]
    private string _recordingCleanupSummary = "尚未统计";

    // ================= Hotkeys (Windows 内核注册) =================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordButtonText))]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyRecord = "F6";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayButtonText))]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyPlay = "F7";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyEmergency = "F8";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoClickerButtonText))]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyAutoClicker = "F9";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyPickCoordinate = "F10";

    /// <summary>
    /// 回放暂停/继续的全局热键。必须有：回放期间光标被宏接管，
    /// 用户根本没机会把鼠标移到悬浮面板上点按钮。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HotkeysSummaryText))]
    private string _hotkeyPause = "F11";

    [ObservableProperty]
    private string _hotkeyRecordStatus = "未注册";

    [ObservableProperty]
    private string _hotkeyPlayStatus = "未注册";

    [ObservableProperty]
    private string _hotkeyEmergencyStatus = "未注册";

    [ObservableProperty]
    private string _hotkeyAutoClickerStatus = "未注册";

    [ObservableProperty]
    private string _hotkeyPickCoordinateStatus = "未注册";

    [ObservableProperty]
    private string _hotkeyPauseStatus = "未注册";

    public string HotkeysSummaryText =>
        $"全局快捷键 (Windows 内核): {HotkeyRecord} 宏录制  |  {HotkeyPlay} 宏回放  |  {HotkeyPause} 暂停/继续  |  {HotkeyEmergency} 紧急停止  |  {HotkeyAutoClicker} 连击开关  |  {HotkeyPickCoordinate} 坐标捕获";

    /// <summary>改完键位但还没点"保存并应用"时的状态提示。</summary>
    private const string HotkeyDirtyStatus = "⟳ 未应用 (点下方按钮生效)";

    // 键位改成自定义捕获后，改完不会立刻注册（用户可能连改多个），先标脏
    partial void OnHotkeyRecordChanged(string value) => HotkeyRecordStatus = HotkeyDirtyStatus;
    partial void OnHotkeyPlayChanged(string value) => HotkeyPlayStatus = HotkeyDirtyStatus;
    partial void OnHotkeyEmergencyChanged(string value) => HotkeyEmergencyStatus = HotkeyDirtyStatus;
    partial void OnHotkeyAutoClickerChanged(string value) => HotkeyAutoClickerStatus = HotkeyDirtyStatus;
    partial void OnHotkeyPickCoordinateChanged(string value) => HotkeyPickCoordinateStatus = HotkeyDirtyStatus;
    partial void OnHotkeyPauseChanged(string value) => HotkeyPauseStatus = HotkeyDirtyStatus;


    // ================= 历史录制与路径 =================
    public string BaseDirectoryPath => AppContext.BaseDirectory;
    public string ConfigFilePath => _configService.ConfigFilePath;
    public string RecordingsDirectoryPath => Path.Combine(AppContext.BaseDirectory, "recordings");

    // ================= 延时启动（录制 / 回放） =================
    /// <summary>
    /// 延时录制秒数，0 = 立即开始，无上限（int 范围）。
    ///
    /// 类型必须是 decimal? 而不是 int：NumericUpDown.Value 的原生类型就是 decimal?，
    /// 用户把输入框清空时它写入 null，绑到 int 上会抛
    /// "Could not convert '(null)' (null) to System.Int32"。
    /// 空值语义 = 0（下面的回调会把 null 规整回 0，界面上直接显示 0）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordDelaySummary))]
    [NotifyPropertyChangedFor(nameof(RecordDelaySecondsValue))]
    private decimal? _recordDelaySeconds = 0m;

    /// <summary>延时回放秒数，0 = 立即开始。类型说明同 <see cref="RecordDelaySeconds"/>。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayDelaySummary))]
    [NotifyPropertyChangedFor(nameof(PlayDelaySecondsValue))]
    private decimal? _playDelaySeconds = 0m;

    /// <summary>业务逻辑用的整秒值：null / 负数都当 0（夹值已保证范围安全）。</summary>
    public int RecordDelaySecondsValue => (int)(RecordDelaySeconds ?? 0m);

    public int PlayDelaySecondsValue => (int)(PlayDelaySeconds ?? 0m);

    /// <summary>是否正处于倒计时等待中（UI 用来显示提示，暂停按钮据此禁用）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPausePlayback))]
    private bool _isCountingDown;

    /// <summary>倒计时提示文案，例如「⏳ 3 秒后开始录制」。</summary>
    [ObservableProperty]
    private string _countdownText = string.Empty;

    /// <summary>输入框右侧的可读摘要：秒数太长时换成「1 小时 3 分」这种人话。</summary>
    public string RecordDelaySummary =>
        RecordDelaySecondsValue <= 0 ? "立即开始" : $"= {FormatDuration(RecordDelaySecondsValue)}";

    public string PlayDelaySummary =>
        PlayDelaySecondsValue <= 0 ? "立即开始" : $"= {FormatDuration(PlayDelaySecondsValue)}";

    /// <summary>
    /// 延时规整：null / 负数 → 0，超过 int 上限 → int 上限。
    /// 抽成静态方法是为了能在 --verify 里直接测。
    /// </summary>
    internal static decimal ClampDelay(decimal? seconds)
    {
        if (seconds is null || seconds < 0m) return 0m;
        return seconds > int.MaxValue ? int.MaxValue : seconds.Value;
    }

    /// <summary>
    /// 把秒数说成人话：
    /// 45 → "45 秒"；90 → "1 分 30 秒"；3600 → "1 小时"；3700 → "1 小时 1 分"；
    /// 90000 → "1 天 1 小时"。换算到"天"就停，再往上（月、年）精度没意义。
    /// </summary>
    internal static string FormatDuration(int seconds)
    {
        if (seconds <= 0) return "0 秒";
        if (seconds < 60) return $"{seconds} 秒";

        int days = seconds / 86400;
        int hours = seconds % 86400 / 3600;
        int minutes = seconds % 3600 / 60;
        int secs = seconds % 60;

        if (days > 0)
        {
            return hours > 0 ? $"{days} 天 {hours} 小时" : $"{days} 天";
        }

        if (hours > 0)
        {
            return minutes > 0 ? $"{hours} 小时 {minutes} 分" : $"{hours} 小时";
        }

        return secs > 0 ? $"{minutes} 分 {secs} 秒" : $"{minutes} 分";
    }

    /// <summary>
    /// 取消正在进行的延时倒计时。
    ///
    /// 倒计时提示条本身就是这个按钮 —— 延时启动后用户第一眼看到的就是它，
    /// 点它比去找"停止回放/停止录制"更直接。按当前状态决定取消哪一个，
    /// 录制和回放不可能同时处于倒计时。
    /// </summary>
    [RelayCommand]
    private void CancelCountdown()
    {
        if (!IsCountingDown) return;

        if (State == AppState.Recording)
        {
            _recordCts?.Cancel();
        }
        else if (State == AppState.Playing)
        {
            _playCts?.Cancel();
        }
    }

    // 清空输入框（null）或填入负数时立刻规整回 0，界面不会停在空白
    partial void OnRecordDelaySecondsChanged(decimal? value)
    {
        decimal normalized = ClampDelay(value);
        if (normalized != value) RecordDelaySeconds = normalized;
    }

    partial void OnPlayDelaySecondsChanged(decimal? value)
    {
        decimal normalized = ClampDelay(value);
        if (normalized != value) PlayDelaySeconds = normalized;
    }

    // ================= 悬浮面板 =================
    /// <summary>
    /// 悬浮面板是否常驻显示。持久化在 UiConfig 里，重启后保持上次状态。
    /// 面板位置由 App 侧负责读写（它才是窗口的持有者）。
    /// </summary>
    [ObservableProperty]
    private bool _showFloatingPanel = true;

    partial void OnShowFloatingPanelChanged(bool value)
    {
        _config.Ui.ShowFloatingPanel = value;
        RequestFloatingPanelVisibilityChanged?.Invoke(value);
    }

    public ObservableCollection<string> RecentRecordings { get; } = [];

    [ObservableProperty]
    private string? _selectedRecording;

    partial void OnSelectedRecordingChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            _ = LoadSelectedHistoryAsync(value);
        }
    }

    // ================= Auto Clicker Properties =================
    [ObservableProperty]
    private bool _autoClickerUseFixedPoint = true;

    [ObservableProperty]
    private int _autoClickerTargetX = 500;

    [ObservableProperty]
    private int _autoClickerTargetY = 500;

    // 点击落点随机噪音（与宏回放的端点抖动共用同一套算法）
    [ObservableProperty]
    private bool _autoClickerRandomJitter;

    [ObservableProperty]
    private int _autoClickerJitterRadius = 3;

    [ObservableProperty]
    private MouseButton _autoClickerButton = MouseButton.Left;

    public IReadOnlyList<MouseButton> AvailableMouseButtons { get; } = [MouseButton.Left, MouseButton.Right, MouseButton.Middle];

    [ObservableProperty]
    private bool _autoClickerIsDoubleClick;

    // 单次循环点击次数
    [ObservableProperty]
    private int _autoClickerClicksPerCycle = 1;

    [ObservableProperty]
    private bool _autoClickerRandomClicksPerCycle;

    [ObservableProperty]
    private int _autoClickerMinClicksPerCycle = 1;

    [ObservableProperty]
    private int _autoClickerMaxClicksPerCycle = 5;

    // 每次点击间隔 (ms)
    [ObservableProperty]
    private int _autoClickerClickIntervalMs = 50;

    [ObservableProperty]
    private bool _autoClickerRandomClickInterval;

    [ObservableProperty]
    private int _autoClickerClickIntervalMinMs = 30;

    [ObservableProperty]
    private int _autoClickerClickIntervalMaxMs = 70;

    // 循环间隔 (ms，0为一直连击)
    [ObservableProperty]
    private int _autoClickerCycleIntervalMs = 0;

    [ObservableProperty]
    private bool _autoClickerRandomCycleInterval;

    [ObservableProperty]
    private int _autoClickerCycleIntervalMinMs = 0;

    [ObservableProperty]
    private int _autoClickerCycleIntervalMaxMs = 500;

    // 总循环轮数 (0为无限)
    [ObservableProperty]
    private int _autoClickerTotalCycles = 0;

    // 统计数据
    [ObservableProperty]
    private int _autoClickerTotalClicksCount;

    [ObservableProperty]
    private string _autoClickerCycleStatusText = "未运行";

    public MouseActionFile? CurrentActionFile { get; private set; }

    public MainViewModel(
        ILoggerService? logger = null,
        IConfigService? configService = null,
        IHotkeyService? hotkeyService = null,
        IInputRecorder? recorder = null,
        IActionPlayer? player = null,
        ITrajectoryVisualizer? visualizer = null,
        IAutoClickerService? autoClicker = null,
        IAutoStartService? autoStartService = null)
    {
        _logger = logger ?? new LoggerService();
        _configService = configService ?? new ConfigService(_logger);
        _hotkeyService = hotkeyService ?? new HotkeyService(_logger);
        _recorder = recorder ?? new InputRecorder(_logger, _hotkeyService);
        _player = player ?? new ActionPlayer(_logger);
        _visualizer = visualizer ?? new TrajectoryVisualizer();
        _autoClicker = autoClicker ?? new AutoClickerService(_logger);
        _autoStartService = autoStartService ?? new AutoStartService();

        _config = _configService.Load();
        ApplyConfigToViewModel(_config);
        InitializeAutoStart();

        _recorder.ActionCountChanged += OnRecorderActionCountChanged;
        _recorder.MousePositionChanged += OnRecorderMousePositionChanged;
        _player.LoopProgressChanged += OnPlayerLoopProgressChanged;
        _player.LoopCompleted += OnPlayerLoopCompleted;
        _player.PauseStateChanged += OnPlayerPauseStateChanged;

        _autoClicker.ProgressChanged += OnAutoClickerProgressChanged;
        _autoClicker.StateChanged += OnAutoClickerStateChanged;

        _coordPicker.CoordinatePicked += OnCoordinatePicked;
        _coordPicker.PickCancelled += OnPickCancelled;

        _player.TrajectoryStarted += (points, start, target) =>
        {
            if (ShowTrajectoryOverlay)
            {
                _visualizer.ShowTrajectory(points, start, target);
            }
        };

        _player.TrajectoryStepChanged += (current) =>
        {
            if (ShowTrajectoryOverlay)
            {
                _visualizer.UpdatePosition(current);
            }
            Dispatcher.UIThread.Post(() =>
            {
                CurrentMousePosText = $"X: {current.X}, Y: {current.Y}";
            });
        };

        _player.TrajectoryCompleted += () =>
        {
            _visualizer.Clear();
        };

        // 实时物理光标刷新定时器
        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _cursorTimer.Tick += (s, e) =>
        {
            if (NativeMethods.GetCursorPos(out var pt))
            {
                CurrentMousePosText = $"X: {pt.x}, Y: {pt.y}";
            }
        };
        _cursorTimer.Start();

        // 注册 Windows 内核全局热键
        RegisterHotkeys();

        // 加载历史录制文件列表
        RefreshRecentRecordings();

        // 启动时清理一次过期录制（选项关闭时内部直接返回）
        CleanupOldRecordings(manual: false);

        // 日志批量刷新的定时器要先起来，后面的启动自检才有东西把它刷到界面
        StartLogFlushTimer();

        EmitStartupDiagnostics();

        // 定时任务：装载列表 + 启动每秒一次的调度检查（要放在日志定时器之后，它的日志才刷得出来）
        InitializeScheduledTasks(_config);

        // 关于页：版本信息 + 每 2 秒刷新的内存读数
        InitializeAboutPanel();

        // 最小进程模式：起空闲巡检（要放在最后，它依赖上面那些定时器已经就位）
        InitializeMinimalMode();

        _logger.Info("MuAuto 核心 ViewModel 初始化完成 (Windows 内核热键 + 同目录自动持久化)");
    }

    /// <summary>把配置里的键位读成规范写法；空值或无效时退回默认值。</summary>
    private static string LoadHotkey(string? raw, string fallback)
    {
        string normalized = HotkeyFormatter.Normalize(raw);
        return normalized.Length == 0 ? fallback : normalized;
    }

    private void ApplyConfigToViewModel(AppConfig config)
    {
        _isLoadingConfig = true;
        try
        {
            HotkeyRecord = LoadHotkey(config.Hotkeys.Record, "F6");
            HotkeyPlay = LoadHotkey(config.Hotkeys.Play, "F7");
            HotkeyEmergency = LoadHotkey(config.Hotkeys.EmergencyStop, "F8");
            HotkeyAutoClicker = LoadHotkey(config.Hotkeys.AutoClicker, "F9");
            HotkeyPickCoordinate = LoadHotkey(config.Hotkeys.PickCoordinate, "F10");
            HotkeyPause = LoadHotkey(config.Hotkeys.Pause, "F11");

            LoopCount = config.Loop.Count;
            LoopIntervalMs = config.Loop.IntervalMs;
            SpeedRate = config.Loop.SpeedRate <= 0.05 ? 1.0 : Math.Round(config.Loop.SpeedRate, 2);
            RandomInterval = config.Loop.RandomInterval;
            RandomIntervalMinMs = config.Loop.RandomIntervalMinMs;
            RandomIntervalMaxMs = config.Loop.RandomIntervalMaxMs;

            HumanMouseEnabled = config.HumanMouse.Enabled;
            ShowTrajectoryOverlay = config.HumanMouse.ShowOverlay;
            _visualizer.IsEnabled = ShowTrajectoryOverlay;
            TrajectoryType = config.HumanMouse.Trajectory;
            Randomness = config.HumanMouse.Randomness;
            ControlPointOffset = config.HumanMouse.ControlPointOffset;
            SpeedRandomness = config.HumanMouse.SpeedRandomness;
            EndpointJitter = config.HumanMouse.EndpointJitter;
            EndpointJitterRadius = config.HumanMouse.EndpointJitterRadius;

            RandomDelayEnabled = config.RandomDelay.Enabled;
            RandomDelayMinMs = config.RandomDelay.MinMs;
            RandomDelayMaxMs = config.RandomDelay.MaxMs;

        HideWindowWhenRecording = config.Ui.HideWindowWhenRecording;
        HideWindowWhenPlaying = config.Ui.HideWindowWhenPlaying;
        ShowWindowWhenFinished = config.Ui.ShowWindowWhenFinished;
        AutoSaveRecordings = config.Ui.AutoSaveRecordings;
        AutoCleanRecordings = config.Ui.AutoCleanRecordings;
        RecordingRetentionDays = config.Ui.RecordingRetentionDays is >= 1 and <= 3650
            ? config.Ui.RecordingRetentionDays
            : 7;
        RecordDelaySeconds = ClampDelay(config.Ui.RecordDelaySeconds);
        PlayDelaySeconds = ClampDelay(config.Ui.PlayDelaySeconds);
        ShowFloatingPanel = config.Ui.ShowFloatingPanel;

        AutoStartEnabled = config.Ui.AutoStart;

        MinimalModeEnabled = config.Ui.MinimalModeEnabled;
        MinimalModeIdleSeconds = ClampMinimalIdleSeconds(config.Ui.MinimalModeIdleSeconds);

        // AutoClicker Config
        AutoClickerUseFixedPoint = config.AutoClicker.UseFixedPoint;
        AutoClickerTargetX = config.AutoClicker.TargetX;
        AutoClickerTargetY = config.AutoClicker.TargetY;
        AutoClickerRandomJitter = config.AutoClicker.RandomJitter;
        AutoClickerJitterRadius = config.AutoClicker.JitterRadius;
        AutoClickerButton = config.AutoClicker.Button;
        AutoClickerIsDoubleClick = config.AutoClicker.IsDoubleClick;
        AutoClickerClicksPerCycle = config.AutoClicker.ClicksPerCycle;
        AutoClickerRandomClicksPerCycle = config.AutoClicker.RandomClicksPerCycle;
        AutoClickerMinClicksPerCycle = config.AutoClicker.MinClicksPerCycle;
        AutoClickerMaxClicksPerCycle = config.AutoClicker.MaxClicksPerCycle;
        AutoClickerClickIntervalMs = config.AutoClicker.ClickIntervalMs;
        AutoClickerRandomClickInterval = config.AutoClicker.RandomClickInterval;
        AutoClickerClickIntervalMinMs = config.AutoClicker.ClickIntervalMinMs;
        AutoClickerClickIntervalMaxMs = config.AutoClicker.ClickIntervalMaxMs;
        AutoClickerCycleIntervalMs = config.AutoClicker.CycleIntervalMs;
        AutoClickerRandomCycleInterval = config.AutoClicker.RandomCycleInterval;
        AutoClickerCycleIntervalMinMs = config.AutoClicker.CycleIntervalMinMs;
        AutoClickerCycleIntervalMaxMs = config.AutoClicker.CycleIntervalMaxMs;
        AutoClickerTotalCycles = config.AutoClicker.TotalCycles;
        }
        finally
        {
            _isLoadingConfig = false;
        }
    }

    public AutoClickerConfig BuildAutoClickerConfig() => new()
    {
        UseFixedPoint = AutoClickerUseFixedPoint,
        TargetX = AutoClickerTargetX,
        TargetY = AutoClickerTargetY,
        RandomJitter = AutoClickerRandomJitter,
        JitterRadius = AutoClickerJitterRadius,
        Button = AutoClickerButton,
        IsDoubleClick = AutoClickerIsDoubleClick,
        ClicksPerCycle = AutoClickerClicksPerCycle,
        RandomClicksPerCycle = AutoClickerRandomClicksPerCycle,
        MinClicksPerCycle = AutoClickerMinClicksPerCycle,
        MaxClicksPerCycle = AutoClickerMaxClicksPerCycle,
        ClickIntervalMs = AutoClickerClickIntervalMs,
        RandomClickInterval = AutoClickerRandomClickInterval,
        ClickIntervalMinMs = AutoClickerClickIntervalMinMs,
        ClickIntervalMaxMs = AutoClickerClickIntervalMaxMs,
        CycleIntervalMs = AutoClickerCycleIntervalMs,
        RandomCycleInterval = AutoClickerRandomCycleInterval,
        CycleIntervalMinMs = AutoClickerCycleIntervalMinMs,
        CycleIntervalMaxMs = AutoClickerCycleIntervalMaxMs,
        TotalCycles = AutoClickerTotalCycles,
        HotkeyToggle = HotkeyAutoClicker,
        HotkeyPick = HotkeyPickCoordinate
    };

    public void SyncViewModelToConfig()
    {
        _config.Hotkeys.Record = HotkeyRecord;
        _config.Hotkeys.Play = HotkeyPlay;
        _config.Hotkeys.EmergencyStop = HotkeyEmergency;
        _config.Hotkeys.AutoClicker = HotkeyAutoClicker;
        _config.Hotkeys.PickCoordinate = HotkeyPickCoordinate;
        _config.Hotkeys.Pause = HotkeyPause;

        _config.Loop.Count = LoopCount;
        _config.Loop.IntervalMs = LoopIntervalMs;
        _config.Loop.SpeedRate = Math.Round(SpeedRate, 2);
        _config.Loop.RandomInterval = RandomInterval;
        _config.Loop.RandomIntervalMinMs = RandomIntervalMinMs;
        _config.Loop.RandomIntervalMaxMs = RandomIntervalMaxMs;

        _config.HumanMouse.Enabled = HumanMouseEnabled;
        _config.HumanMouse.ShowOverlay = ShowTrajectoryOverlay;
        _config.HumanMouse.Trajectory = TrajectoryType;
        _config.HumanMouse.Randomness = Randomness;
        _config.HumanMouse.ControlPointOffset = ControlPointOffset;
        _config.HumanMouse.SpeedRandomness = SpeedRandomness;
        _config.HumanMouse.EndpointJitter = EndpointJitter;
        _config.HumanMouse.EndpointJitterRadius = EndpointJitterRadius;

        _config.RandomDelay.Enabled = RandomDelayEnabled;
        _config.RandomDelay.MinMs = RandomDelayMinMs;
        _config.RandomDelay.MaxMs = RandomDelayMaxMs;

        _config.Ui.HideWindowWhenRecording = HideWindowWhenRecording;
        _config.Ui.HideWindowWhenPlaying = HideWindowWhenPlaying;
        _config.Ui.ShowWindowWhenFinished = ShowWindowWhenFinished;
        _config.Ui.AutoSaveRecordings = AutoSaveRecordings;
        _config.Ui.AutoCleanRecordings = AutoCleanRecordings;
        _config.Ui.RecordingRetentionDays = RecordingRetentionDays;
        _config.Ui.RecordDelaySeconds = RecordDelaySecondsValue;
        _config.Ui.PlayDelaySeconds = PlayDelaySecondsValue;
        _config.Ui.ShowFloatingPanel = ShowFloatingPanel;

        _config.Ui.AutoStart = AutoStartEnabled;

        _config.Ui.MinimalModeEnabled = MinimalModeEnabled;
        _config.Ui.MinimalModeIdleSeconds = MinimalModeIdleSecondsValue;

        _config.AutoClicker = BuildAutoClickerConfig();

        SyncScheduledTasksToConfig();
    }

    public async Task SaveConfigAsync()
    {
        SyncViewModelToConfig();
        await _configService.SaveAsync(_config);
    }

    // ===== 悬浮面板位置（窗口由 App 持有，这里只做配置读写）=====
    public double? FloatingPanelLeft => _config.Ui.FloatingPanelLeft;

    public double? FloatingPanelTop => _config.Ui.FloatingPanelTop;

    public void SetFloatingPanelPosition(double left, double top)
    {
        _config.Ui.FloatingPanelLeft = left;
        _config.Ui.FloatingPanelTop = top;
    }

    public void RefreshRecentRecordings()
    {
        try
        {
            Directory.CreateDirectory(RecordingsDirectoryPath);
            var files = Directory.GetFiles(RecordingsDirectoryPath, "*.json")
                .Select(Path.GetFileName)
                .Where(f => !string.IsNullOrEmpty(f) && f != "latest_record.json")
                .OrderByDescending(f => f)
                .ToList();

            RecentRecordings.Clear();
            foreach (var f in files)
            {
                RecentRecordings.Add(f!);
            }

            UpdateRecordingCleanupSummary();
        }
        catch (Exception ex)
        {
            _logger.Error("刷新历史录制列表失败", ex);
        }
    }

    /// <summary>
    /// record_yyyyMMdd_HHmmss → 录制时间。解析不到返回 null。
    /// 放开成 public static 是为了让 --verify 直接检，不必真的去建文件。
    /// </summary>
    public static DateTime? TryParseRecordingTimeFromFileName(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        const string prefix = "record_";
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length != prefix.Length + 15)
        {
            return null;
        }

        return DateTime.TryParseExact(name[prefix.Length..], "yyyyMMdd_HHmmss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime stamp)
            ? stamp
            : null;
    }

    /// <summary>
    /// 从 record_yyyyMMdd_HHmmss.json 的文件名里取录制时间（比文件修改时间更可信：
    /// 拷贝/同步/解压都会改 LastWriteTime，但改不了文件名）。解析不到才退回修改时间。
    /// </summary>
    private static DateTime? GetRecordingTime(string path)
    {
        if (TryParseRecordingTimeFromFileName(path) is { } stamped)
        {
            return stamped;
        }

        try
        {
            return File.GetLastWriteTime(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>只统计 record_*.json，且永远不含 latest_record.json。</summary>
    private List<string> EnumerateRecordingFiles()
    {
        try
        {
            if (!Directory.Exists(RecordingsDirectoryPath)) return [];
            return Directory.EnumerateFiles(RecordingsDirectoryPath, "record_*.json").ToList();
        }
        catch (Exception ex)
        {
            _logger.Error("枚举录制文件失败", ex);
            return [];
        }
    }

    public void UpdateRecordingCleanupSummary()
    {
        try
        {
            List<string> files = EnumerateRecordingFiles();
            if (files.Count == 0)
            {
                RecordingCleanupSummary = "暂无历史录制文件";
                return;
            }

            var timed = files
                .Select(p => (Path: p, Time: GetRecordingTime(p)))
                .Where(x => x.Time.HasValue)
                .ToList();

            long bytes = 0;
            foreach (string p in files)
            {
                try { bytes += new FileInfo(p).Length; } catch { /* 单个文件读不到就跳过 */ }
            }

            if (timed.Count == 0)
            {
                RecordingCleanupSummary = $"共 {files.Count} 个录制文件 · {bytes / 1024.0 / 1024.0:F1} MB";
                return;
            }

            DateTime oldest = timed.Min(x => x.Time!.Value);
            DateTime newest = timed.Max(x => x.Time!.Value);
            int oldestAgeDays = Math.Max(0, (int)(DateTime.Now - oldest).TotalDays);

            RecordingCleanupSummary =
                $"共 {files.Count} 个 · {bytes / 1024.0 / 1024.0:F1} MB · 最早 {oldest:yyyy-MM-dd HH:mm}（{oldestAgeDays} 天前） · 最新 {newest:yyyy-MM-dd HH:mm}";
        }
        catch (Exception ex)
        {
            _logger.Error("统计录制文件失败", ex);
            RecordingCleanupSummary = "统计失败";
        }
    }

    /// <summary>
    /// 删除超过保留天数的录制文件。返回删除数量。
    /// 安全边界（刻意写死，不做成参数）：只碰 recordings/ 下匹配 record_*.json 的文件，
    /// latest_record.json 和用户自己放进来的其它 json 一律不动。
    /// </summary>
    public int CleanupOldRecordings(bool manual)
    {
        if (!manual && !AutoCleanRecordings) return 0;

        int days = Math.Max(1, RecordingRetentionDays);
        DateTime cutoff = DateTime.Now.AddDays(-days);
        int deleted = 0;

        foreach (string path in EnumerateRecordingFiles())
        {
            if (GetRecordingTime(path) is not { } recordedAt || recordedAt >= cutoff) continue;

            try
            {
                File.Delete(path);
                deleted++;
                _logger.Info($"已清理过期录制文件: {Path.GetFileName(path)} ({recordedAt:yyyy-MM-dd HH:mm})");
            }
            catch (Exception ex)
            {
                // 单个文件被占用（比如正在别处打开）时不能中断整轮清理
                _logger.Warn($"清理录制文件失败: {Path.GetFileName(path)} - {ex.Message}");
            }
        }

        if (deleted > 0)
        {
            RefreshRecentRecordings();
        }
        else
        {
            UpdateRecordingCleanupSummary();
        }

        return deleted;
    }

    [RelayCommand]
    public void CleanupRecordingsNow()
    {
        int deleted = CleanupOldRecordings(manual: true);
        LoopStatusText = deleted > 0
            ? $"已清理 {deleted} 个超过 {RecordingRetentionDays} 天的录制文件"
            : $"没有超过 {RecordingRetentionDays} 天的录制文件需要清理";
        AppendLog(RuntimeLog, LogLevel.Info, LoopStatusText);
        UpdateRecordingCleanupSummary();
    }

    /// <summary>最近一次注册的结果，启动自检要用。</summary>
    private int _registeredHotkeyCount;
    private int _hotkeyTotalCount;

    public void RegisterHotkeys()
    {
        _hotkeyService.UnregisterAll();
        _hotkeyService.Start();

        // 同一个组合键分配给两个功能时，Windows 侧只有先注册的那个能成功，
        // 但报"被占用"会让人跑去关别的程序 —— 这里先自己查重，给准确原因。
        var assigned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int okCount = 0;
        int boundCount = 0;

        string Apply(string keyName, string label, Action callback)
        {
            string key = HotkeyFormatter.Normalize(keyName);
            if (key.Length == 0) return "— 未绑定";

            if (!Win32NativeHotKeyManager.ParseHotkey(key, out _, out _)) return "❌ 组合无效";

            if (assigned.TryGetValue(key, out string? owner)) return $"❌ 与「{owner}」重复";
            assigned[key] = label;
            boundCount++;

            bool ok = _hotkeyService.Register(key, callback);
            if (ok) okCount++;
            return ok ? "✔ 内核注册成功" : "❌ 冲突 (已被占用)";
        }

        HotkeyRecordStatus = Apply(HotkeyRecord, "宏录制", () => Dispatcher.UIThread.Post(() => ToggleRecordCommand.Execute(null)));
        HotkeyPlayStatus = Apply(HotkeyPlay, "宏回放", () => Dispatcher.UIThread.Post(() => TogglePlayCommand.Execute(null)));
        HotkeyEmergencyStatus = Apply(HotkeyEmergency, "紧急停止", () => Dispatcher.UIThread.Post(() => EmergencyStopCommand.Execute(null)));
        HotkeyAutoClickerStatus = Apply(HotkeyAutoClicker, "连点开关", () => Dispatcher.UIThread.Post(() => ToggleAutoClickerCommand.Execute(null)));
        HotkeyPickCoordinateStatus = Apply(HotkeyPickCoordinate, "坐标捕获", () => Dispatcher.UIThread.Post(() => PickCurrentPositionCommand.Execute(null)));
        HotkeyPauseStatus = Apply(HotkeyPause, "暂停/继续", () => Dispatcher.UIThread.Post(() => TogglePausePlaybackCommand.Execute(null)));

        _registeredHotkeyCount = okCount;
        _hotkeyTotalCount = boundCount;
    }

    /// <summary>热键注册结果的一句话摘要（启动时由自检报告，用户手动应用时单独记一条）。</summary>
    private string HotkeySummaryText => _registeredHotkeyCount == _hotkeyTotalCount
        ? $"全局热键已就绪：{_registeredHotkeyCount} 个全部注册成功"
        : $"全局热键仅 {_registeredHotkeyCount}/{_hotkeyTotalCount} 注册成功，冲突项见设置页";

    [RelayCommand]
    public async Task ApplyHotkeysAsync()
    {
        RegisterHotkeys();

        AppendLog(RuntimeLog,
            _registeredHotkeyCount == _hotkeyTotalCount ? LogLevel.Success : LogLevel.Warn,
            "已应用热键：" + HotkeySummaryText);

        await SaveConfigAsync();
        LoopStatusText = "全局快捷键已在 Windows 内核注册并持久化保存";
    }

    [RelayCommand]
    public async Task ResetHotkeysToDefaultAsync()
    {
        HotkeyRecord = "F6";
        HotkeyPlay = "F7";
        HotkeyEmergency = "F8";
        HotkeyAutoClicker = "F9";
        HotkeyPickCoordinate = "F10";
        HotkeyPause = "F11";
        await ApplyHotkeysAsync();
    }

    [RelayCommand]
    public void OpenExeFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Error("打开 exe 目录失败", ex);
        }
    }

    [RelayCommand]
    public void OpenRecordingsFolder()
    {
        try
        {
            Directory.CreateDirectory(RecordingsDirectoryPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = RecordingsDirectoryPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Error("打开 recordings 目录失败", ex);
        }
    }

    [RelayCommand]
    public async Task LoadSelectedHistoryAsync(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        string path = Path.Combine(RecordingsDirectoryPath, fileName);
        if (File.Exists(path))
        {
            await LoadActionFileAsync(path);
        }
    }

    [RelayCommand]
    public async Task ToggleRecordAsync()
    {
        if (State == AppState.Recording)
        {
            await StopRecordAsync();
        }
        else if (CanRecord)
        {
            await StartRecordAsync();
        }
    }

    /// <summary>
    /// 延时倒计时。返回 true = 时间到、可以开始；false = 被取消（再次触发 / 停止 / 急停）。
    ///
    /// 三个设计要点：
    /// 1. 每 100ms 醒一次检查取消，保证热键 / 急停能在一帧内生效，不会等满一秒；
    /// 2. 消息带与界面提示每秒刷新 —— 这是"还剩几秒"的实时通道；
    /// 3. 日志只在 10 / 5 / 3 / 2 / 1 秒报点。设 3600 秒时逐秒写会产出三千多条，
    ///    把 400 条上限的日志区直接冲干净。
    /// </summary>
    private async Task<bool> RunCountdownAsync(int seconds, string action, CancellationToken token)
    {
        if (seconds <= 0) return !token.IsCancellationRequested;

        IsCountingDown = true;
        AppendLog(RuntimeLog, LogLevel.Info,
            $"{action}将在 {seconds} 秒后开始（倒计时中再次触发或急停可取消）");

        try
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            int lastShown = int.MinValue;

            while (true)
            {
                if (token.IsCancellationRequested) return false;

                int remaining = (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds);
                if (remaining <= 0) break;

                if (remaining != lastShown)
                {
                    lastShown = remaining;

                    // 长延时不用秒数糊一屏（"5400 秒后开始"），统一走 FormatDuration：
                    // 90 秒 → "1 分 30 秒"，5400 秒 → "1 小时 30 分"
                    string human = FormatDuration(remaining);
                    CountdownText = $"⏳ {human}后开始{action} · 点击取消";
                    LoopStatusText = $"{action}倒计时：{human}后开始";

                    if (remaining is 10 or 5 or 3 or 2 or 1)
                    {
                        AppendLog(RuntimeLog, LogLevel.Info, $"{action}倒计时 {remaining} 秒");
                    }
                }

                try
                {
                    await Task.Delay(100, token);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            IsCountingDown = false;
            CountdownText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task StartRecordAsync()
    {
        if (!CanRecord) return;

        State = AppState.Recording;
        _recordCts = new CancellationTokenSource();
        ActionCount = 0;

        // 延时录制：倒计时期间窗口保持可见，用户能看着秒数把鼠标移到起始位置。
        // 真正开始时才按原逻辑最小化，所以最小化动作不会被录进宏里。
        if (RecordDelaySecondsValue > 0)
        {
            if (!await RunCountdownAsync(RecordDelaySecondsValue, "录制", _recordCts.Token))
            {
                // 状态可能已被急停改掉，只有还是 Recording 才需要自己复位
                if (State == AppState.Recording)
                {
                    State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0
                        ? AppState.Ready
                        : AppState.Idle;
                    LoopStatusText = "延时录制已取消";
                }

                AppendLog(RuntimeLog, LogLevel.Warn, "延时录制已取消，未开始录制");
                return;
            }
        }

        LoopStatusText = "正在录制鼠标与键盘动作...";
        AppendLog(RuntimeLog, LogLevel.Info, $"开始录制 —— 再按 {HotkeyRecord} 结束");

        if (HideWindowWhenRecording)
        {
            RequestWindowMinimizeChanged?.Invoke(true);
        }

        try
        {
            await _recorder.StartAsync(_recordCts.Token);
        }
        catch (Exception ex)
        {
            _logger.Error("启动录制失败", ex);
            State = AppState.Idle;
        }
    }

    [RelayCommand]
    public async Task StopRecordAsync()
    {
        if (State != AppState.Recording) return;

        // 倒计时阶段录制器根本没启动，这里只取消倒计时，
        // 状态复位交给 StartRecordAsync 里等待返回的那一支
        if (IsCountingDown)
        {
            _recordCts?.Cancel();
            return;
        }

        _recordCts?.Cancel();
        var file = await _recorder.StopAsync();
        CurrentActionFile = file;
        ActionCount = file.Actions.Count;
        ActionFileName = file.Name;
        State = ActionCount > 0 ? AppState.Ready : AppState.Idle;
        LoopStatusText = $"录制完成，共捕获 {ActionCount} 个动作";

        // 自动保存历史录制到 exe 同目录下的 recordings/
        string? savedName = null;
        if (AutoSaveRecordings && ActionCount > 0 && CurrentActionFile != null)
        {
            try
            {
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string autoName = $"record_{timestamp}";
                CurrentActionFile.Name = autoName;
                ActionFileName = autoName;
                savedName = autoName;

                Directory.CreateDirectory(RecordingsDirectoryPath);
                string filePath = Path.Combine(RecordingsDirectoryPath, $"{autoName}.json");
                string latestPath = Path.Combine(RecordingsDirectoryPath, "latest_record.json");

                string json = JsonSerializer.Serialize(CurrentActionFile, MuAutoJsonContext.Default.MouseActionFile);
                await File.WriteAllTextAsync(filePath, json);
                await File.WriteAllTextAsync(latestPath, json);

                RefreshRecentRecordings();

                // 每录完一份就顺手清一次，避免只在启动时清理、长期不重启就无限堆积
                CleanupOldRecordings(manual: false);

                LoopStatusText = $"录制完成已自动存入 recordings/ ({autoName}.json，共 {ActionCount} 个动作)";
                _logger.Info($"自动保存历史录制文件: {filePath}");
            }
            catch (Exception ex)
            {
                _logger.Error("自动保存录制历史文件失败", ex);
            }
        }

        AppendLog(RuntimeLog,
            ActionCount > 0 ? LogLevel.Success : LogLevel.Warn,
            ActionCount > 0
                ? $"录制结束：{ActionCount} 个动作" + (savedName is null ? string.Empty : $"，已存入 recordings/{savedName}.json")
                : "录制结束，没有捕获到任何动作");

        if (ShowWindowWhenFinished)
        {
            RequestWindowMinimizeChanged?.Invoke(false);
        }
    }

    [RelayCommand]
    public async Task TogglePlayAsync()
    {
        if (State == AppState.Playing)
        {
            await StopPlayAsync();
        }
        else if (CanPlay)
        {
            await StartPlayAsync();
        }
    }

    [RelayCommand]
    public async Task StartPlayAsync()
    {
        if (!CanPlay || CurrentActionFile == null || CurrentActionFile.Actions.Count == 0) return;

        State = AppState.Playing;
        IsPlaybackPaused = false;
        _playCts = new CancellationTokenSource();
        LoopStatusText = "准备开始循环回放...";

        // 清掉上一轮回放的节流时间戳，保证这次的第 1、2 轮都能立刻落进日志
        _lastLoopProgressLogUtc = DateTime.MinValue;

        // 延时回放：留出时间切到目标窗口 / 摆好鼠标
        if (PlayDelaySecondsValue > 0)
        {
            if (!await RunCountdownAsync(PlayDelaySecondsValue, "回放", _playCts.Token))
            {
                if (State == AppState.Playing)
                {
                    State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0
                        ? AppState.Ready
                        : AppState.Idle;
                    LoopStatusText = "延时回放已取消";
                }

                AppendLog(RuntimeLog, LogLevel.Warn, "延时回放已取消，未开始回放");
                return;
            }
        }

        AppendLog(RuntimeLog, LogLevel.Info,
            $"开始回放：{CurrentActionFile.Actions.Count} 个动作 × {(LoopCount > 0 ? LoopCount + " 轮" : "无限循环")}，"
            + $"速度 {SpeedRate:0.0}x，轮间隔 {LoopIntervalMs} ms"
            + (HumanMouseEnabled ? $"，拟人轨迹 {TrajectoryType}" : "，拟人轨迹关闭"));

        if (HideWindowWhenPlaying)
        {
            RequestWindowMinimizeChanged?.Invoke(true);
        }

        var options = new PlaybackOptions
        {
            LoopCount = LoopCount,
            IntervalMs = LoopIntervalMs,
            SpeedRate = SpeedRate,
            RandomInterval = RandomInterval,
            RandomIntervalMinMs = RandomIntervalMinMs,
            RandomIntervalMaxMs = RandomIntervalMaxMs,
            HumanMouseEnabled = HumanMouseEnabled,
            ShowTrajectoryOverlay = ShowTrajectoryOverlay,
            TrajectoryType = TrajectoryType,
            Randomness = Randomness,
            ControlPointOffset = ControlPointOffset,
            SpeedRandomness = SpeedRandomness,
            EndpointJitter = EndpointJitter,
            EndpointJitterRadius = EndpointJitterRadius,
            RandomDelayEnabled = RandomDelayEnabled,
            RandomDelayMinMs = RandomDelayMinMs,
            RandomDelayMaxMs = RandomDelayMaxMs
        };

        _ = Task.Run(async () =>
        {
            try
            {
                await _player.PlayAsync(CurrentActionFile, options, _playCts.Token);
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    // 落点先取：恢复窗口不会移动光标，但语义上"最终落点"就是回放停下的那一刻
                    string landing = CaptureCursorPoint();

                    State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
                    IsPlaybackPaused = false;
                    LoopStatusText = $"回放已结束 · 最终落点 {landing}";
                    AppendLog(RuntimeLog, LogLevel.Success, $"回放已结束，最终落点 {landing}");

                    if (ShowWindowWhenFinished)
                    {
                        RequestWindowMinimizeChanged?.Invoke(false);
                    }
                });
            }
        });
    }

    [RelayCommand]
    public Task StopPlayAsync()
    {
        if (State != AppState.Playing) return Task.CompletedTask;

        // 倒计时阶段回放引擎还没启动，只取消倒计时即可，
        // 不要走下面的 Stopping 流程（否则 StartPlayAsync 的取消分支会看到状态被改掉）
        if (IsCountingDown)
        {
            _playCts?.Cancel();
            return Task.CompletedTask;
        }

        State = AppState.Stopping;
        IsPlaybackPaused = false;
        _playCts?.Cancel();
        AppendLog(RuntimeLog, LogLevel.Warn, "已请求停止回放");
        return Task.CompletedTask;
    }

    /// <summary>
    /// 暂停 / 继续回放。以引擎的真实暂停状态为准做切换，避免 UI 状态与引擎跑偏。
    /// </summary>
    [RelayCommand]
    public void TogglePausePlayback()
    {
        if (!IsPlaying)
        {
            return;
        }

        if (_player.IsPaused)
        {
            _player.Resume();
        }
        else
        {
            _player.Pause();
        }
    }

    // ================= Auto Clicker Commands =================
    [RelayCommand]
    public async Task ToggleAutoClickerAsync()
    {
        if (IsClicking)
        {
            await StopAutoClickerAsync();
        }
        else if (CanClick)
        {
            await StartAutoClickerAsync();
        }
    }

    /// <summary>连点启动时把关键参数写进日志，事后能复盘"到底按什么参数跑的"。</summary>
    private static string DescribeAutoClicker(AutoClickerConfig c)
    {
        string point = c.UseFixedPoint ? $"({c.TargetX}, {c.TargetY})" : "当前光标位置";
        string clicks = c.RandomClicksPerCycle
            ? $"{c.MinClicksPerCycle}~{c.MaxClicksPerCycle}"
            : c.ClicksPerCycle.ToString();
        string clickGap = c.RandomClickInterval
            ? $"{c.ClickIntervalMinMs}~{c.ClickIntervalMaxMs}"
            : c.ClickIntervalMs.ToString();
        string cycleGap = c.RandomCycleInterval
            ? $"{c.CycleIntervalMinMs}~{c.CycleIntervalMaxMs}"
            : c.CycleIntervalMs.ToString();
        string cycles = c.TotalCycles > 0 ? $"{c.TotalCycles} 轮" : "无限";

        return $"目标 {point} · {c.Button}{(c.IsDoubleClick ? " 双击" : string.Empty)} · "
             + $"每轮 {clicks} 次 · 点击间隔 {clickGap} ms · 循环间隔 {cycleGap} ms · 总轮数 {cycles}"
             + (c.RandomJitter ? $" · 落点噪音 ±{c.JitterRadius} px" : string.Empty);
    }

    [RelayCommand]
    public async Task StartAutoClickerAsync()
    {
        if (!CanClick) return;

        State = AppState.Clicking;
        _clickCts = new CancellationTokenSource();
        AutoClickerTotalClicksCount = 0;
        AutoClickerCycleStatusText = "正在连击...";

        // 清掉上一轮的节流时间戳，保证本次连点的前几轮都能落进日志
        _lastClickerProgressLogUtc = DateTime.MinValue;

        var config = BuildAutoClickerConfig();
        AppendLog(AutoClickerLog, LogLevel.Info, "开始连点：" + DescribeAutoClicker(config));

        _ = Task.Run(async () =>
        {
            try
            {
                await _autoClicker.StartAsync(config, _clickCts.Token);
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (State == AppState.Clicking)
                    {
                        State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
                        string landing = CaptureCursorPoint();
                        AutoClickerCycleStatusText = $"已完成 (累计点击 {AutoClickerTotalClicksCount} 次 · 落点 {landing})";
                        AppendLog(AutoClickerLog, LogLevel.Success,
                            $"连点完成，累计点击 {AutoClickerTotalClicksCount} 次，最终落点 {landing}");
                    }
                });
            }
        });
    }

    [RelayCommand]
    public Task StopAutoClickerAsync()
    {
        if (!IsClicking) return Task.CompletedTask;

        _clickCts?.Cancel();
        _autoClicker.EmergencyStop();
        string landing = CaptureCursorPoint();
        State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
        AutoClickerCycleStatusText = $"已停止 (累计点击 {AutoClickerTotalClicksCount} 次 · 落点 {landing})";
        AppendLog(AutoClickerLog, LogLevel.Warn,
            $"连点已停止，累计点击 {AutoClickerTotalClicksCount} 次，最终落点 {landing}");
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void StartPickCoordinate()
    {
        if (IsPickingCoordinate)
        {
            CancelPickCoordinate();
            return;
        }

        State = AppState.PickingCoordinate;

        // 先装钩子再藏窗口：钩子就位之后才消失，隐藏瞬间不会有点击被漏掉
        _coordPicker.StartPicking();

        if (_coordPicker.IsPicking && !_windowHiddenForPicking)
        {
            _windowHiddenForPicking = true;
            RequestWindowHideChanged?.Invoke(true);
        }
    }

    [RelayCommand]
    public void CancelPickCoordinate()
    {
        _coordPicker.CancelPicking();
        RestoreWindowAfterPicking();
        State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
    }

    /// <summary>
    /// 恢复因拾取坐标而隐藏的主窗口。用标志位保证"藏了才恢复"，
    /// 避免用户本来就是把窗口最小化/收起来的，却在取消拾取时被强行弹到前台。
    /// </summary>
    private void RestoreWindowAfterPicking()
    {
        if (!_windowHiddenForPicking)
        {
            return;
        }

        _windowHiddenForPicking = false;
        RequestWindowHideChanged?.Invoke(false);
    }

    [RelayCommand]
    public void PickCurrentPosition()
    {
        if (NativeMethods.GetCursorPos(out var pt))
        {
            AutoClickerTargetX = pt.x;
            AutoClickerTargetY = pt.y;
            _logger.Info($"已设为当前光标坐标: X={pt.x}, Y={pt.y}");
        }
    }

    private void OnCoordinatePicked(int x, int y)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AutoClickerTargetX = x;
            AutoClickerTargetY = y;
            State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
            RestoreWindowAfterPicking();
            _logger.Info($"已成功捕获屏幕坐标: X={x}, Y={y}");
        });
    }

    private void OnPickCancelled()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (State == AppState.PickingCoordinate)
            {
                State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
            }

            // 无条件尝试恢复：紧急停止会先把 State 改掉，不能指望上面的分支兜住
            RestoreWindowAfterPicking();
        });
    }

    private void OnAutoClickerProgressChanged(int currentCycle, int totalCycles, int totalClicks)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AutoClickerTotalClicksCount = totalClicks;
            AutoClickerCycleStatusText = totalCycles > 0
                ? $"第 {currentCycle} / {totalCycles} 轮 (已点击 {totalClicks} 次)"
                : $"第 {currentCycle} 轮 (无限, 已点击 {totalClicks} 次)";

            // 连点轮次可能非常密（间隔 0 时每秒上百轮），同样按最小间隔节流；
            // 首轮 / 末轮必写，中间每 300ms 至少一条，保证看得出在推进。
            DateTime now = DateTime.UtcNow;
            if (!ShouldLogProgress(currentCycle, totalCycles, _lastClickerProgressLogUtc, now, LoopProgressLogMinIntervalMs))
            {
                return;
            }

            _lastClickerProgressLogUtc = now;
            AppendLog(AutoClickerLog, LogLevel.Info,
                totalCycles > 0
                    ? $"连点进度：第 {currentCycle}/{totalCycles} 轮，累计 {totalClicks} 次点击"
                    : $"连点进度：已完成 {currentCycle} 轮，累计 {totalClicks} 次点击");
        });
    }

    private void OnAutoClickerStateChanged(bool isClicking)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!isClicking && State == AppState.Clicking)
            {
                State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
            }
        });
    }

    [RelayCommand]
    public void EmergencyStop()
    {
        _logger.Warn("触发紧急停止 (F8)");
        _recordCts?.Cancel();
        _playCts?.Cancel();
        _clickCts?.Cancel();
        _player.EmergencyStop();
        _autoClicker.EmergencyStop();
        _coordPicker.CancelPicking();
        _visualizer.Clear();

        // 必须在改 State 之前判断：下面会把 State 复位成 Ready/Idle，之后就看不出中断的是连点还是回放了
        bool wasClicking = State == AppState.Clicking;

        // 急停时落点尤其有用：宏跑到一半被打断，用户往往需要知道鼠标卡在什么位置才能继续
        string landing = CaptureCursorPoint();

        State = CurrentActionFile != null && CurrentActionFile.Actions.Count > 0 ? AppState.Ready : AppState.Idle;
        IsPlaybackPaused = false;
        LoopStatusText = $"紧急停止已执行 · 落点 {landing}";
        AutoClickerCycleStatusText = "已紧急停止";

        // 落点只写一条，且写到"被打断的那个"日志区 —— 两个区各写一次会让同一个落点重复出现
        if (wasClicking)
        {
            AppendLog(RuntimeLog, LogLevel.Error, "紧急停止已执行 —— 录制 / 回放 / 连点均已中断，键鼠按下状态已释放");
            AppendLog(AutoClickerLog, LogLevel.Error, $"紧急停止已执行，连点已中断，最终落点 {landing}");
        }
        else
        {
            AppendLog(RuntimeLog, LogLevel.Error, $"紧急停止已执行 —— 录制 / 回放 / 连点均已中断，键鼠按下状态已释放，最终落点 {landing}");
            AppendLog(AutoClickerLog, LogLevel.Error, "紧急停止已执行，连点已中断");
        }

        RequestWindowMinimizeChanged?.Invoke(false);
    }

    public async Task SaveActionFileAsync(string filePath)
    {
        if (CurrentActionFile == null || CurrentActionFile.Actions.Count == 0) return;

        try
        {
            CurrentActionFile.Name = Path.GetFileNameWithoutExtension(filePath);
            ActionFileName = CurrentActionFile.Name;

            string json = JsonSerializer.Serialize(CurrentActionFile, MuAutoJsonContext.Default.MouseActionFile);
            await File.WriteAllTextAsync(filePath, json);
            _logger.Info($"动作文件已保存: {filePath}");
        }
        catch (Exception ex)
        {
            _logger.Error("保存动作文件失败", ex);
        }
    }

    public async Task LoadActionFileAsync(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                string json = await File.ReadAllTextAsync(filePath);
                var file = JsonSerializer.Deserialize(json, MuAutoJsonContext.Default.MouseActionFile);
                if (file != null && file.Actions.Count > 0)
                {
                    CurrentActionFile = file;
                    ActionCount = file.Actions.Count;
                    ActionFileName = file.Name;
                    State = AppState.Ready;
                    LoopStatusText = $"已加载 {ActionCount} 个动作 ({file.Name})";
                    AppendLog(RuntimeLog, LogLevel.Success, $"已加载动作文件：{Path.GetFileName(filePath)}（{ActionCount} 个动作）");
                    _logger.Info($"成功加载动作文件: {filePath}，共 {ActionCount} 个动作");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error("加载动作文件失败", ex);
        }
    }

    private void OnRecorderActionCountChanged(int count)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ActionCount = count;
        });
    }

    private void OnRecorderMousePositionChanged(int x, int y)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CurrentMousePosText = $"X: {x}, Y: {y}";
        });
    }

    private void OnPlayerLoopProgressChanged(int current, int total)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // 消息带每轮都刷新，这是"实时"的主通道（不受下面日志节流影响）
            LoopStatusText = total > 0 ? $"循环: 第 {current} / {total} 轮" : $"循环: 第 {current} 轮 (无限)";

            // 日志：每轮都该留下痕迹，否则用户看到"第 1/11 轮"之后长时间没动静会以为回放卡死。
            // 只有零间隔无限循环会被最小间隔合并掉，避免刷屏。
            DateTime now = DateTime.UtcNow;
            if (!ShouldLogProgress(current, total, _lastLoopProgressLogUtc, now, LoopProgressLogMinIntervalMs))
            {
                return;
            }

            _lastLoopProgressLogUtc = now;
            AppendLog(RuntimeLog, LogLevel.Info,
                total > 0 ? $"循环进度：第 {current}/{total} 轮" : $"循环进度：第 {current} 轮（无限循环）");
        });
    }

    /// <summary>
    /// 每轮结束时输出该轮的真实落点。
    ///
    /// 不做节流：用户明确要"每轮都输出一次"，而且开了落点抖动后每轮终点本来就不一样，
    /// 被节流合并掉就失去意义了。代价是日志量比只有进度时翻倍（每轮 2 条），
    /// 400 条上限会自动裁掉最旧的。
    /// </summary>
    private void OnPlayerLoopCompleted(int loop, int x, int y)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AppendLog(RuntimeLog, LogLevel.Info, $"第 {loop} 轮落点：{FormatPoint(x, y)}");
        });
    }

    private void OnPlayerPauseStateChanged(bool isPaused)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsPlaybackPaused = isPaused;
            AppendLog(RuntimeLog,
                isPaused ? LogLevel.Warn : LogLevel.Info,
                isPaused ? "回放已暂停（键鼠按下状态已强制释放）" : "回放已继续");
        });
    }

    public void Dispose()
    {
        _logFlushTimer?.Stop();
        _logFlushTimer = null;
        _aboutTimer?.Stop();
        _aboutTimer = null;
        StopIdleWatch();
        StopTaskScheduler();
        _cursorTimer?.Stop();
        _coordPicker.Dispose();
        _autoClicker.Dispose();
        _hotkeyService.Dispose();
        _recorder.Dispose();
        _visualizer.Dispose();
        _playCts?.Dispose();
        _recordCts?.Dispose();
        _clickCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
