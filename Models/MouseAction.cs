using System.Text.Json.Serialization;

namespace MuAuto.Models;

public class MouseAction
{
    [JsonPropertyName("type")]
    public MouseActionType Type { get; set; }

    [JsonPropertyName("x")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? X { get; set; }

    [JsonPropertyName("y")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Y { get; set; }

    [JsonPropertyName("button")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MouseButton? Button { get; set; }

    [JsonPropertyName("delta")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Delta { get; set; }

    [JsonPropertyName("key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Key { get; set; }

    [JsonPropertyName("vkCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? VkCode { get; set; }

    [JsonPropertyName("delayMs")]
    public int DelayMs { get; set; }

    public static MouseAction CreateMove(int x, int y, int delayMs) => new()
    {
        Type = MouseActionType.MouseMove,
        X = x,
        Y = y,
        DelayMs = delayMs
    };

    public static MouseAction CreateButtonDown(MouseButton button, int delayMs) => new()
    {
        Type = MouseActionType.MouseButtonDown,
        Button = button,
        DelayMs = delayMs
    };

    public static MouseAction CreateButtonUp(MouseButton button, int delayMs) => new()
    {
        Type = MouseActionType.MouseButtonUp,
        Button = button,
        DelayMs = delayMs
    };

    public static MouseAction CreateWheel(int delta, int delayMs) => new()
    {
        Type = MouseActionType.MouseWheel,
        Delta = delta,
        DelayMs = delayMs
    };

    public static MouseAction CreateKeyDown(uint vkCode, string key, int delayMs) => new()
    {
        Type = MouseActionType.KeyDown,
        VkCode = vkCode,
        Key = key,
        DelayMs = delayMs
    };

    public static MouseAction CreateKeyUp(uint vkCode, string key, int delayMs) => new()
    {
        Type = MouseActionType.KeyUp,
        VkCode = vkCode,
        Key = key,
        DelayMs = delayMs
    };
}
