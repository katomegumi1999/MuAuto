using System;
using System.Globalization;
using System.Text;

namespace MuAuto.Services;

/// <summary>
/// 日期文本的解析与格式化。
///
/// 为什么自己写而不用 Avalonia 的 <c>CalendarDatePicker</c>：它的显示格式跟随当前区域设置，
/// 而本项目开了 <c>InvariantGlobalization</c>，短日期会变成美式 <c>03/05/2027</c> —— 对中文用户
/// 是 "3 月 5 日" 还是 "5 月 3 日" 完全看不出，纯属添乱。
/// 这里固定用 <c>yyyy-MM-dd</c>，解析也只认无歧义的写法。
/// </summary>
public static class ScheduledDateText
{
    /// <summary>界面上的标准写法，也是回填到输入框的格式。</summary>
    public const string Format = "yyyy-MM-dd";

    /// <summary>输入框里的提示。</summary>
    public const string Hint = "yyyy-MM-dd";

    /// <summary>允许的年份范围：太小基本是误输入，太大没有实际意义。</summary>
    public const int MinYear = 1900;
    public const int MaxYear = 2200;

    /// <summary>
    /// 可接受的写法。全部是"年在前"的顺序，不存在日月歧义。
    /// 中文写法（2026年11月10日）单独列一条，方便从别处复制过来。
    /// </summary>
    private static readonly string[] AcceptedFormats =
    [
        "yyyy-M-d",
        "yyyy/M/d",
        "yyyy.M.d",
        "yyyyMMdd",
        "yyyy年M月d日",
    ];

    public static string FormatDate(DateTime date)
        => date.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>
    /// 时刻的标准写法，固定 <c>HH:mm:ss</c>。
    /// 老配置里存的是 <c>HH:mm</c>（没有秒），所以解析要宽松、显示要统一到秒。
    /// </summary>
    public const string TimeFormat = "HH:mm:ss";

    /// <summary>可接受的时间写法。秒可省，也允许用 "-" 或 "." 当分隔符（从别处复制过来的写法）。</summary>
    private static readonly string[] AcceptedTimeFormats =
    [
        "H:m:s",
        "H:m",
        "H-m-s",
        "H-m",
        "H.m.s",
        "H.m",
    ];

    /// <summary>把任意写法的时刻规范成 <c>HH:mm:ss</c>。解析不了就退回 <see cref="ScheduledTaskSchedule.ParseTimeOfDay"/> 的默认值。</summary>
    public static string FormatTime(string? raw)
        => TryParseTime(raw, out string normalized)
            ? normalized
            : ScheduledTaskSchedule.ParseTimeOfDay(null).ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>解析时刻文本，成功时输出规范写法 <c>HH:mm:ss</c>。</summary>
    public static bool TryParseTime(string? raw, out string normalized)
    {
        normalized = "";

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string text = NormalizeFullWidth(raw.Trim());

        foreach (string format in AcceptedTimeFormats)
        {
            if (TimeOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly value))
            {
                normalized = value.ToString(TimeFormat, CultureInfo.InvariantCulture);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 解析用户手输的日期。失败时 <paramref name="value"/> 为 <c>default</c>，调用方应保持原值不动。
    /// </summary>
    public static bool TryParse(string? raw, out DateTime value)
    {
        value = default;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string text = NormalizeFullWidth(raw.Trim());

        foreach (string format in AcceptedFormats)
        {
            if (DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out value)
                && IsInRange(value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInRange(DateTime value)
        => value.Year >= MinYear && value.Year <= MaxYear;

    /// <summary>
    /// 全角转半角：中文输入法下很容易打出 "２０２６－１１－１０" 或全角斜杠，
    /// 直接判非法会让用户莫名其妙（看着一模一样却通不过）。
    /// </summary>
    private static string NormalizeFullWidth(string text)
    {
        StringBuilder? builder = null;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char mapped = c switch
            {
                >= '０' and <= '９' => (char)('0' + (c - '０')),
                '－' or '—' or '–' => '-',
                '／' => '/',
                '．' => '.',
                '　' => ' ',
                _ => c,
            };

            if (mapped != c && builder is null)
            {
                builder = new StringBuilder(text.Length);
                builder.Append(text, 0, i);
            }

            builder?.Append(mapped);
        }

        return builder?.ToString() ?? text;
    }
}
