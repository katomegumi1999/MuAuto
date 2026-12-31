using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MuAuto.Models;

public class AppConfig
{
    [JsonPropertyName("hotkeys")]
    public HotkeyConfig Hotkeys { get; set; } = new();

    [JsonPropertyName("loop")]
    public LoopConfig Loop { get; set; } = new();

    [JsonPropertyName("humanMouse")]
    public HumanMouseConfig HumanMouse { get; set; } = new();

    [JsonPropertyName("randomDelay")]
    public RandomDelayConfig RandomDelay { get; set; } = new();

    [JsonPropertyName("ui")]
    public UiConfig Ui { get; set; } = new();

    [JsonPropertyName("autoClicker")]
    public AutoClickerConfig AutoClicker { get; set; } = new();

    /// <summary>定时任务列表（定时执行 ps / vbs 脚本）。</summary>
    [JsonPropertyName("scheduledTasks")]
    public List<ScheduledTask> ScheduledTasks { get; set; } = [];
}

public class HotkeyConfig
{
    [JsonPropertyName("record")]
    public string Record { get; set; } = "F6";

    [JsonPropertyName("play")]
    public string Play { get; set; } = "F7";

    [JsonPropertyName("emergencyStop")]
    public string EmergencyStop { get; set; } = "F8";

    [JsonPropertyName("autoClicker")]
    public string AutoClicker { get; set; } = "F9";

    [JsonPropertyName("pickCoordinate")]
    public string PickCoordinate { get; set; } = "F10";

    [JsonPropertyName("pause")]
    public string Pause { get; set; } = "F11";
}

public class LoopConfig
{
    [JsonPropertyName("count")]
    public int Count { get; set; } = 10;

    [JsonPropertyName("intervalMs")]
    public int IntervalMs { get; set; } = 1000;

    [JsonPropertyName("speedRate")]
    public double SpeedRate { get; set; } = 1.0;

    [JsonPropertyName("randomInterval")]
    public bool RandomInterval { get; set; } = false;

    [JsonPropertyName("randomIntervalMinMs")]
    public int RandomIntervalMinMs { get; set; } = 800;

    [JsonPropertyName("randomIntervalMaxMs")]
    public int RandomIntervalMaxMs { get; set; } = 1500;
}

public class HumanMouseConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("showOverlay")]
    public bool ShowOverlay { get; set; } = true;

    [JsonPropertyName("trajectory")]
    public string Trajectory { get; set; } = "Human";

    [JsonPropertyName("randomness")]
    public double Randomness { get; set; } = 0.35;

    [JsonPropertyName("controlPointOffset")]
    public double ControlPointOffset { get; set; } = 120;

    [JsonPropertyName("speedRandomness")]
    public double SpeedRandomness { get; set; } = 0.20;

    [JsonPropertyName("endpointJitter")]
    public bool EndpointJitter { get; set; } = true;

    [JsonPropertyName("endpointJitterRadius")]
    public int EndpointJitterRadius { get; set; } = 3;
}

public class RandomDelayConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = false;

    [JsonPropertyName("minMs")]
    public int MinMs { get; set; } = 50;

    [JsonPropertyName("maxMs")]
    public int MaxMs { get; set; } = 150;
}

public class UiConfig
{
    [JsonPropertyName("hideWindowWhenRecording")]
    public bool HideWindowWhenRecording { get; set; } = true;

    [JsonPropertyName("hideWindowWhenPlaying")]
    public bool HideWindowWhenPlaying { get; set; } = true;

    [JsonPropertyName("showWindowWhenFinished")]
    public bool ShowWindowWhenFinished { get; set; } = true;

    [JsonPropertyName("autoSaveRecordings")]
    public bool AutoSaveRecordings { get; set; } = true;

    // ===== 录制文件自动清理 =====
    /// <summary>是否自动清理过期的录制文件（只针对 recordings/ 下的 record_*.json）。</summary>
    [JsonPropertyName("autoCleanRecordings")]
    public bool AutoCleanRecordings { get; set; } = false;

    /// <summary>保留最近多少天的录制文件，超期的在启动时与每次录制后被删除。</summary>
    [JsonPropertyName("recordingRetentionDays")]
    public int RecordingRetentionDays { get; set; } = 7;

    // ===== 延时启动 =====
    /// <summary>
    /// 延时录制：点击/热键触发后等多少秒才真正开始录制。0 = 立即开始。
    /// 用途：留出时间把鼠标移到起始位置、切换窗口。
    /// </summary>
    [JsonPropertyName("recordDelaySeconds")]
    public int RecordDelaySeconds { get; set; } = 0;

    /// <summary>延时回放：触发后等多少秒才开始回放。0 = 立即开始。</summary>
    [JsonPropertyName("playDelaySeconds")]
    public int PlayDelaySeconds { get; set; } = 0;

    // ===== 悬浮面板 =====
    [JsonPropertyName("showFloatingPanel")]
    public bool ShowFloatingPanel { get; set; } = true;

    /// <summary>悬浮面板上次的位置（屏幕坐标）。null 表示从未拖动过，由 App 放到默认角落。</summary>
    [JsonPropertyName("floatingPanelLeft")]
    public double? FloatingPanelLeft { get; set; }

    [JsonPropertyName("floatingPanelTop")]
    public double? FloatingPanelTop { get; set; }

    // ===== 开机自启 =====
    /// <summary>
    /// 是否开机自启（写入当前用户注册表 HKCU\...\Run 项）。
    /// 仅作配置镜像，启动时以注册表实际状态为准（见 AutoStartService / MainViewModel.InitializeAutoStart）。
    /// </summary>
    [JsonPropertyName("autoStart")]
    public bool AutoStart { get; set; } = false;

    // ===== 最小进程模式 =====
    /// <summary>
    /// 是否允许在后台空闲一段时间后自动进入最小进程模式。
    /// 关掉之后仍然可以手动从托盘/设置页进入，"自动"这一路就停了。
    /// </summary>
    [JsonPropertyName("minimalModeEnabled")]
    public bool MinimalModeEnabled { get; set; } = true;

    /// <summary>
    /// 后台空闲多少秒后自动进入最小进程模式。默认 180 秒（3 分钟）。
    /// 读取时会夹到 [30, 86400]，避免配置被手改成 0 导致刚缩下去又弹出来。
    /// </summary>
    [JsonPropertyName("minimalModeIdleSeconds")]
    public int MinimalModeIdleSeconds { get; set; } = 180;
}
