using System;
using Avalonia.Media;

namespace MuAuto.Models;

public enum LogLevel
{
    Info,
    Success,
    Warn,
    Error
}

/// <summary>
/// 界面日志区的一行。
///
/// 刻意只给"级别徽标"上色，正文用主题默认前景色 —— 硬编码的深色文字在深色主题下会看不见，
/// 而徽标用中间色（灰/绿/橙/红）在浅色和深色背景上都能分辨。
/// </summary>
public sealed class RuntimeLogEntry
{
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#7A7A7A"));
    private static readonly IBrush SuccessBrush = new SolidColorBrush(Color.Parse("#2E9E4F"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#D98A00"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#D93A2B"));

    public RuntimeLogEntry(DateTime time, LogLevel level, string message)
    {
        Time = time;
        Level = level;
        Message = message;
    }

    public DateTime Time { get; }

    public LogLevel Level { get; }

    public string Message { get; }

    public string TimeText => Time.ToString("HH:mm:ss");

    public string LevelBadge => Level switch
    {
        LogLevel.Success => "成功",
        LogLevel.Warn => "警告",
        LogLevel.Error => "错误",
        _ => "信息"
    };

    public IBrush BadgeBrush => Level switch
    {
        LogLevel.Success => SuccessBrush,
        LogLevel.Warn => WarnBrush,
        LogLevel.Error => ErrorBrush,
        _ => InfoBrush
    };
}
