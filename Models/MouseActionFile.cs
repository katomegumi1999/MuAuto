using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MuAuto.Models;

public class MouseActionFile
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("name")]
    public string Name { get; set; } = "未命名动作";

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    [JsonPropertyName("actions")]
    public List<MouseAction> Actions { get; set; } = [];
}
