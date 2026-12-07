using System.Text.Json.Serialization;

namespace MuAuto.Models;

public class AutoClickerConfig
{
    [JsonPropertyName("useFixedPoint")]
    public bool UseFixedPoint { get; set; } = true;

    [JsonPropertyName("targetX")]
    public int TargetX { get; set; } = 500;

    [JsonPropertyName("targetY")]
    public int TargetY { get; set; } = 500;

    // 点击落点随机噪音（每次点击落点轻微漂移，防固定像素检测）
    [JsonPropertyName("randomJitter")]
    public bool RandomJitter { get; set; } = false;

    [JsonPropertyName("jitterRadius")]
    public int JitterRadius { get; set; } = 3;

    [JsonPropertyName("button")]
    public MouseButton Button { get; set; } = MouseButton.Left;

    [JsonPropertyName("isDoubleClick")]
    public bool IsDoubleClick { get; set; } = false;

    // 单次循环点击次数
    [JsonPropertyName("clicksPerCycle")]
    public int ClicksPerCycle { get; set; } = 1;

    [JsonPropertyName("randomClicksPerCycle")]
    public bool RandomClicksPerCycle { get; set; } = false;

    [JsonPropertyName("minClicksPerCycle")]
    public int MinClicksPerCycle { get; set; } = 1;

    [JsonPropertyName("maxClicksPerCycle")]
    public int MaxClicksPerCycle { get; set; } = 5;

    // 每次点击的间隔 (ms)
    [JsonPropertyName("clickIntervalMs")]
    public int ClickIntervalMs { get; set; } = 50;

    [JsonPropertyName("randomClickInterval")]
    public bool RandomClickInterval { get; set; } = false;

    [JsonPropertyName("clickIntervalMinMs")]
    public int ClickIntervalMinMs { get; set; } = 30;

    [JsonPropertyName("clickIntervalMaxMs")]
    public int ClickIntervalMaxMs { get; set; } = 70;

    // 循环间隔 (ms，0为一直连击)
    [JsonPropertyName("cycleIntervalMs")]
    public int CycleIntervalMs { get; set; } = 0;

    [JsonPropertyName("randomCycleInterval")]
    public bool RandomCycleInterval { get; set; } = false;

    [JsonPropertyName("cycleIntervalMinMs")]
    public int CycleIntervalMinMs { get; set; } = 0;

    [JsonPropertyName("cycleIntervalMaxMs")]
    public int CycleIntervalMaxMs { get; set; } = 500;

    // 循环总轮数 (0为无限)
    [JsonPropertyName("totalCycles")]
    public int TotalCycles { get; set; } = 0;

    // 快捷键
    [JsonPropertyName("hotkeyToggle")]
    public string HotkeyToggle { get; set; } = "F9";

    [JsonPropertyName("hotkeyPick")]
    public string HotkeyPick { get; set; } = "F10";
}
