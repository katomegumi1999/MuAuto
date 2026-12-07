using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MuAuto.Models;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase
)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(MouseActionFile))]
[JsonSerializable(typeof(MouseAction))]
[JsonSerializable(typeof(MouseActionType))]
[JsonSerializable(typeof(MouseButton))]
[JsonSerializable(typeof(HotkeyConfig))]
[JsonSerializable(typeof(LoopConfig))]
[JsonSerializable(typeof(HumanMouseConfig))]
[JsonSerializable(typeof(RandomDelayConfig))]
[JsonSerializable(typeof(UiConfig))]
[JsonSerializable(typeof(AutoClickerConfig))]
[JsonSerializable(typeof(ScheduledTask))]
[JsonSerializable(typeof(List<ScheduledTask>))]
[JsonSerializable(typeof(TaskScriptType))]
[JsonSerializable(typeof(TaskRepeatMode))]
internal partial class MuAutoJsonContext : JsonSerializerContext
{
}
