using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MuAuto.Services;

namespace MuAuto.Controls;

/// <summary>
/// 单个数字段输入框（年、月、日、时、分、秒各用一个）。
///
/// <para>
/// 交互：<b>不做自动全选</b> —— 点进去照常按点击位置摆光标，想整段换值就自己双击 / 拖动 / Ctrl+A 选。
/// 敲数字时，若框已满位又没有选区，就把旧值清掉重输（这样"直接改"不用先手动删）。
/// 离开框（或按回车）时补零并夹到 <c>[Min, Max]</c> —— 敲 <c>5</c> 会变成 <c>05</c>，
/// 分钟框敲 <c>99</c> 会变成 <c>59</c>，年份按 4 位补零。
/// </para>
///
/// <para>
/// 刻意<b>不在输入过程中</b>格式化：否则想输 50 的时候，刚敲下 5 就被改写成 05，第二位没地方放。
/// 所以"补零"只发生在提交时点，这正是用户要的"5 = 05"。
/// </para>
/// </summary>
public sealed class NumberSegmentBox : TextBox
{
    public static readonly StyledProperty<int> MaxProperty =
        AvaloniaProperty.Register<NumberSegmentBox, int>(nameof(Max), 59);

    public static readonly StyledProperty<int> MinProperty =
        AvaloniaProperty.Register<NumberSegmentBox, int>(nameof(Min), 0);

    /// <summary>该段的位数（年 4 位，其余 2 位）。</summary>
    public static readonly StyledProperty<int> DigitsProperty =
        AvaloniaProperty.Register<NumberSegmentBox, int>(nameof(Digits), 2);

    /// <summary>该段允许的最大值：小时 23，分/秒 59，月 12，日 31。</summary>
    public int Max
    {
        get => GetValue(MaxProperty);
        set => SetValue(MaxProperty, value);
    }

    /// <summary>该段允许的最小值；空框提交时回落到它。</summary>
    public int Min
    {
        get => GetValue(MinProperty);
        set => SetValue(MinProperty, value);
    }

    /// <summary>位数，默认 2。</summary>
    public int Digits
    {
        get => GetValue(DigitsProperty);
        set => SetValue(DigitsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    public NumberSegmentBox()
    {
        MaxLength = 2;

        // 这里刻意**不做**任何"聚焦即全选"。
        // 曾经试过 GotFocus → SelectAll()，对鼠标点击根本不起作用（基类 OnPointerPressed
        // 会在之后重新定位光标、清掉选区）；又试过重写 OnPointerPressed 在 base() 之后补
        // SelectAll()，确实能全选，但那是替用户做决定 —— 点进去只想改一位的时候，
        // 一敲整个值都没了。用户明确要求不要这个行为：
        // "点进去全选 不用点击进去就全选"。
        // 想整段换值就自己双击 / 拖动 / Ctrl+A，正常选区的输入路径在 OnTextInput 里支持。

        // 离开时补零 + 夹取范围
        LostFocus += (_, _) => Commit();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // 位数变了（年在 XAML 里是 Digits="4"）就同步 MaxLength
        if (change.Property == DigitsProperty)
        {
            MaxLength = Math.Clamp(Digits, 1, 4);
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
        {
            base.OnTextInput(e);
            return;
        }

        // 自己接管：只放数字，最多 Digits 位
        e.Handled = true;

        int limit = Math.Clamp(Digits, 1, 4);
        string text = Text ?? string.Empty;
        int start = Math.Clamp(SelectionStart, 0, text.Length);
        int end = Math.Clamp(SelectionEnd, start, text.Length);

        int caret = start;

        if (end > start)
        {
            // 有选区：先删掉，新数字顶在选区起点
            text = text.Remove(start, end - start);
        }
        else if (text.Length >= limit)
        {
            // 满位又没有选区 —— 用户就是要改这个值。
            // 不从零开始的话，下面的长度限制会把新输入全部吃掉，
            // 表现就是"框里怎么敲都没反应，必须先手动删干净"。
            text = string.Empty;
            caret = 0;
        }

        foreach (char raw in e.Text)
        {
            if (!MaskedEdit.TryToDigit(raw, out char digit)) continue;
            if (text.Length >= limit) break;

            text = text.Insert(caret, digit.ToString());
            caret++;
        }

        Apply(text, caret);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // 回车＝就地提交；焦点由外面（OnStartDateKeyDown）挪到"保存任务"
            Commit();
        }

        base.OnKeyDown(e);
    }

    private void Commit() => Apply(MaskedEdit.NormalizeSegment(Text, Min, Max, Digits));

    private void Apply(string text, int? caret = null)
    {
        if (!string.Equals(Text, text, StringComparison.Ordinal))
        {
            Text = text;
        }

        int length = Text?.Length ?? 0;
        CaretIndex = Math.Clamp(caret ?? length, 0, length);
    }
}
