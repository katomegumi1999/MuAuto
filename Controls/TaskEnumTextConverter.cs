using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MuAuto.Models;

namespace MuAuto.Controls;

/// <summary>
/// 把定时任务的枚举值翻成中文，给 ComboBox 的 ItemTemplate 用
/// （直接 ToString 会显示 "Daily" / "Vbs"，对中文界面不友好）。
/// </summary>
public sealed class TaskEnumTextConverter : IValueConverter
{
    public static readonly TaskEnumTextConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        TaskScriptType scriptType => TaskScriptTypeNames.Full(scriptType),

        TaskRepeatMode.Once => "一次性",
        TaskRepeatMode.Daily => "每天",
        TaskRepeatMode.Weekly => "每周",
        TaskRepeatMode.Interval => "按间隔",

        DayOfWeek day => "周" + ScheduledTask.WeekDayText(day),

        _ => value?.ToString() ?? string.Empty,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
