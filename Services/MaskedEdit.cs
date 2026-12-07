using System;
using System.Globalization;
using System.Text;

namespace MuAuto.Services;

/// <summary>掩码形状：日期 <c>yyyy-MM-dd</c> / 时间 <c>HH:mm:ss</c>。</summary>
public enum MaskedShape
{
    Date = 0,
    Time = 1,
}

/// <summary>
/// 固定格式输入的纯逻辑（不碰控件，自检里可以直接调）。
///
/// <para>
/// 核心取舍：<b>文本永远是完整的掩码串</b>（<c>2026-11-10</c> / <c>16:05:00</c>），
/// 不存在"输到一半"的中间态，所以也不存在"格式不对"这种状态 —— 用户敲不出自由文本，
/// 也敲不出多余的字符。唯一还可能非法的只剩"日期本身不存在"（2026-02-31），
/// 那交给 <see cref="ScheduledDateText.TryParse"/> 兜底描红。
/// </para>
///
/// <para>
/// 补零规则（用户要的"敲 5 变成 05"）：每个分段 2 位（年份 4 位）。在某段首位敲入一位数字时，
/// 先看它当首位会不会超上限 —— 月份上限 12，敲 5 的话 50 &gt; 12，直接补成 <c>05</c> 并跳到下一段；
/// 敲 1 的话 10 ≤ 12，就留在本段等第二位（好让 10/11/12 能正常输入）。
/// 小时（≤23）、日（≤31）、分秒（≤59）同理。
/// </para>
/// </summary>
public static class MaskedEdit
{
    /// <summary>日期掩码。</summary>
    public const string DateMask = "yyyy-MM-dd";

    /// <summary>时间掩码。</summary>
    public const string TimeMask = "HH:mm:ss";

    private readonly record struct Segment(int Start, int Length, int Max);

    private static readonly Segment[] DateSegments = [new(0, 4, 9999), new(4, 2, 12), new(6, 2, 31)];
    private static readonly Segment[] TimeSegments = [new(0, 2, 23), new(2, 2, 59), new(4, 2, 59)];

    // 掩码文本里"数字字符"所在的下标，其余位置是分隔符
    private static readonly int[] DateDigitPositions = [0, 1, 2, 3, 5, 6, 8, 9];
    private static readonly int[] TimeDigitPositions = [0, 1, 3, 4, 6, 7];

    public static int DigitCount(MaskedShape shape)
        => shape == MaskedShape.Date ? 8 : 6;

    private static Segment[] Segments(MaskedShape shape)
        => shape == MaskedShape.Date ? DateSegments : TimeSegments;

    private static int[] DigitPositions(MaskedShape shape)
        => shape == MaskedShape.Date ? DateDigitPositions : TimeDigitPositions;

    /// <summary>把任意文本里的数字抽出来（全角数字也认）。</summary>
    public static string Digits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var builder = new StringBuilder(text.Length);

        foreach (char c in text)
        {
            if (TryToDigit(c, out char digit))
            {
                builder.Append(digit);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 单个数字段（年月日 / 时分秒各占一个框）的规范化：
    /// 空 → 下限，多于 <paramref name="digits"/> 位截断，超出范围夹到上下限，不足位数左补 0。
    /// </summary>
    public static string NormalizeSegment(string? text, int min, int max, int digits = 2)
    {
        digits = Math.Clamp(digits, 1, 4);
        string format = new('0', digits);

        string raw = Digits(text);

        if (raw.Length == 0) return min.ToString(format, CultureInfo.InvariantCulture);
        if (raw.Length > digits) raw = raw[..digits];

        int value = Math.Clamp(int.Parse(raw, CultureInfo.InvariantCulture), min, max);

        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>全角数字转半角；不是数字返回 false。</summary>
    public static bool TryToDigit(char c, out char digit)
    {
        if (c >= '0' && c <= '9')
        {
            digit = c;
            return true;
        }

        if (c >= '０' && c <= '９')
        {
            digit = (char)('0' + (c - '０'));
            return true;
        }

        digit = '\0';
        return false;
    }

    /// <summary>数字串 → 完整掩码文本（不够补 0，多了截断；分隔符自动补上）。</summary>
    public static string Format(string? digits, MaskedShape shape)
    {
        string raw = Digits(digits);
        int count = DigitCount(shape);

        if (raw.Length > count) raw = raw[..count];
        if (raw.Length < count) raw = raw.PadRight(count, '0');

        return shape == MaskedShape.Date
            ? $"{raw[..4]}-{raw[4..6]}-{raw[6..8]}"
            : $"{raw[..2]}:{raw[2..4]}:{raw[4..6]}";
    }

    /// <summary>
    /// 把外面塞进来的文本压成掩码（粘贴、绑定回写、老配置里的 "16:05" 都走这里）。
    /// 有分隔符就按"年月日 / 时分秒"分段解析（2027/5/6 → 2027-05-06），没有就按位抽数字。
    /// </summary>
    public static string Normalize(string? text, MaskedShape shape)
    {
        if (string.IsNullOrWhiteSpace(text)) return Format("", shape);

        string half = ToHalfWidth(text.Trim());

        string[] parts = half.Split(
            shape == MaskedShape.Date ? DateSeparators : TimeSeparators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length is 2 or 3)
        {
            return NormalizeParts(parts, shape);
        }

        return Format(Digits(half), shape);
    }

    /// <summary>按段解析：年 4 位、其余 2 位，不够的左补 0（5 → 05）。</summary>
    private static string NormalizeParts(string[] parts, MaskedShape shape)
    {
        int[] widths = shape == MaskedShape.Date ? [4, 2, 2] : [2, 2, 2];
        var builder = new StringBuilder(8);

        for (int i = 0; i < widths.Length; i++)
        {
            string digits = Digits(i < parts.Length ? parts[i] : "");

            if (digits.Length > widths[i])
            {
                digits = digits[..widths[i]];
            }

            builder.Append(digits.PadLeft(widths[i], '0'));
        }

        return Format(builder.ToString(), shape);
    }

    private static readonly char[] DateSeparators = ['-', '/', '.', '年', '月', '日', ' ', '\t'];
    private static readonly char[] TimeSeparators = [':', '时', '分', '秒', ' ', '\t'];

    /// <summary>全角数字与全角分隔符转半角：中文输入法下这些都是同一键位，直接判非法太气人。</summary>
    private static string ToHalfWidth(string text)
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
                '：' => ':',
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

    /// <summary>
    /// 在光标处敲入一位数字。返回新文本、新光标位置，以及"哪一段还等着第二位数字"
    /// （-1 = 没有等着的段）。等着的段在离开输入框时要调用 <see cref="PadPending"/> 补零：
    /// 分钟里敲一个 5 停在原地会先显示成 50（因为 50 也是合法分钟），失焦时再翻成 05。
    /// </summary>
    public static (string Text, int Caret, int PendingSegment) TypeDigit(
        string? text, int caret, char digit, MaskedShape shape)
    {
        if (!TryToDigit(digit, out char value))
        {
            return (Normalize(text, shape), caret, -1);
        }

        int[] positions = DigitPositions(shape);
        char[] buffer = ToBuffer(text, shape, positions);

        int digitIndex = DigitIndexAt(positions, caret);
        Segment segment = SegmentOf(shape, digitIndex, out int segmentIndex);
        int posInSeg = digitIndex - segment.Start;
        int nextDigit;
        int pending = -1;

        if (segment.Length == 4)
        {
            // 年份：按位覆盖，不夹取（0000~9999 都是"合法数字"，是否存在由日期解析判）
            buffer[digitIndex] = value;
            nextDigit = Math.Min(digitIndex + 1, segment.Start + segment.Length - 1);
        }
        else if (posInSeg == 0)
        {
            if ((value - '0') * 10 > segment.Max)
            {
                // 5 → 05：这位当首位必然超上限，补零后直接跳到下一段
                buffer[segment.Start] = '0';
                buffer[segment.Start + 1] = value;
                nextDigit = segment.Start + segment.Length;
            }
            else
            {
                // 留在本段等第二位：10/11/12 这种才敲得出来
                buffer[segment.Start] = value;
                buffer[segment.Start + 1] = '0';
                nextDigit = segment.Start + 1;
                pending = segmentIndex;
            }
        }
        else
        {
            int combined = ((buffer[segment.Start] - '0') * 10) + (value - '0');
            if (combined > segment.Max) combined = segment.Max;

            buffer[segment.Start] = (char)('0' + (combined / 10));
            buffer[segment.Start + 1] = (char)('0' + (combined % 10));
            nextDigit = segment.Start + segment.Length;
        }

        string nextText = Format(new string(buffer), shape);
        int nextCaret = nextDigit >= positions.Length ? nextText.Length : positions[nextDigit];

        return (nextText, nextCaret, pending);
    }

    /// <summary>
    /// 把"只敲了一位就离开"的分段补成 0d（5 → 05）。段内第二位还是 0 且首位不是 0 才动 ——
    /// 真敲满两位的（比如 50）保持原样。
    /// </summary>
    public static string PadPending(string? text, int pendingSegment, MaskedShape shape)
    {
        if (pendingSegment < 0) return Normalize(text, shape);

        Segment[] segments = Segments(shape);

        if (pendingSegment >= segments.Length)
        {
            return Normalize(text, shape);
        }

        Segment segment = segments[pendingSegment];

        if (segment.Length != 2)
        {
            return Normalize(text, shape);
        }

        int[] positions = DigitPositions(shape);
        char[] buffer = ToBuffer(text, shape, positions);

        char tens = buffer[segment.Start];
        char ones = buffer[segment.Start + 1];

        if (tens != '0' && ones == '0')
        {
            buffer[segment.Start] = '0';
            buffer[segment.Start + 1] = tens;
        }

        return Format(new string(buffer), shape);
    }

    /// <summary>退格：把光标左边那位数字归零（掩码输入里"删一位"就是清零，不左移）。</summary>
    public static (string Text, int Caret) Backspace(string? text, int caret, MaskedShape shape)
    {
        int[] positions = DigitPositions(shape);
        int digitIndex = -1;

        for (int i = 0; i < positions.Length; i++)
        {
            if (positions[i] < caret) digitIndex = i;
        }

        if (digitIndex < 0) digitIndex = 0;

        return ClearAt(text, shape, digitIndex);
    }

    /// <summary>Delete：把光标所在（或其右边）那位数字归零。</summary>
    public static (string Text, int Caret) ClearDigit(string? text, int caret, MaskedShape shape)
    {
        int[] positions = DigitPositions(shape);
        return ClearAt(text, shape, DigitIndexAt(positions, caret));
    }

    private static (string Text, int Caret) ClearAt(string? text, MaskedShape shape, int digitIndex)
    {
        int[] positions = DigitPositions(shape);
        char[] buffer = ToBuffer(text, shape, positions);

        digitIndex = Math.Clamp(digitIndex, 0, buffer.Length - 1);
        buffer[digitIndex] = '0';

        return (Format(new string(buffer), shape), positions[digitIndex]);
    }

    private static char[] ToBuffer(string? text, MaskedShape shape, int[] positions)
    {
        string masked = Normalize(text, shape);
        char[] buffer = new char[positions.Length];

        for (int i = 0; i < positions.Length; i++)
        {
            buffer[i] = masked[positions[i]];
        }

        return buffer;
    }

    /// <summary>光标 → 数字下标：取"光标处或右边最近"的数字位；过了末尾就取最后一位。</summary>
    private static int DigitIndexAt(int[] positions, int caret)
    {
        for (int i = 0; i < positions.Length; i++)
        {
            if (positions[i] >= caret) return i;
        }

        return positions.Length - 1;
    }

    private static Segment SegmentOf(MaskedShape shape, int digitIndex, out int index)
    {
        Segment[] segments = Segments(shape);

        for (int i = 0; i < segments.Length; i++)
        {
            if (digitIndex >= segments[i].Start && digitIndex < segments[i].Start + segments[i].Length)
            {
                index = i;
                return segments[i];
            }
        }

        index = segments.Length - 1;
        return segments[^1];
    }
}
