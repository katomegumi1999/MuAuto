using System.Text.Json.Serialization;

namespace MuAuto.Models;

[JsonConverter(typeof(JsonStringEnumConverter<MouseButton>))]
public enum MouseButton
{
    Left,
    Right,
    Middle,
    XButton1,
    XButton2
}
