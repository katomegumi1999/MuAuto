using System.Text.Json.Serialization;

namespace MuAuto.Models;

[JsonConverter(typeof(JsonStringEnumConverter<MouseActionType>))]
public enum MouseActionType
{
    MouseMove,
    MouseButtonDown,
    MouseButtonUp,
    MouseWheel,
    KeyDown,
    KeyUp
}
