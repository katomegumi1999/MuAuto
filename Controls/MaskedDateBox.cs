using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MuAuto.Services;

namespace MuAuto.Controls;

/// <summary>
/// 固定格式的日期 / 时间输入框。
///
/// <para>
/// <c>Shape="Date"</c> → 只能输 <c>yyyy-MM-dd</c>；<c>Shape="Time"</c> → 只能输 <c>HH:mm:ss</c>。
/// 只吃数字（全角也认），自动补零、自动跳过 <c>-</c> / <c>:</c>，敲 5 会变成 05；
/// 粘贴进来的自由文本也会被压成掩码。用户敲不出非法格式，也就没有"格式错误提示"这回事。
/// </para>
///
/// <para>
/// 所有编辑规则都在 <see cref="MaskedEdit"/> 里（纯函数、可单测），这里只负责把按键
/// 翻译成编辑动作，再把结果写回 <see cref="TextBox.Text"/> 与 <see cref="TextBox.CaretIndex"/>。
/// 样式复用 <see cref="TextBox"/>，所以描红之类的 <c>Classes.invalid</c> 照样生效。
/// </para>
/// </summary>
public sealed class MaskedDateBox : TextBox
{
    public static readonly StyledProperty<MaskedShape> ShapeProperty =
        AvaloniaProperty.Register<MaskedDateBox, MaskedShape>(nameof(Shape));

    /// <summary>掩码形状：日期还是时间。</summary>
    public MaskedShape Shape
    {
        get => GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    /// <summary>样式键指回 TextBox，白拿 TextBox 的全部模板与伪类（focus / pointerover / invalid）。</summary>
    protected override Type StyleKeyOverride => typeof(TextBox);

    private bool _applying;

    /// <summary>还等着第二位数字的分段（-1 = 没有）。失焦时要把它补成 0d。</summary>
    private int _pendingSegment = -1;

    public MaskedDateBox()
    {
        // 失焦：先把"只敲了一位"的分段补成 0d（敲 5 → 05），再整体压一次掩码。
        // 输入法直接上屏、拖放文本这类绕过 OnTextInput 的写入也在这里被纠回来。
        LostFocus += (_, _) =>
        {
            string padded = MaskedEdit.PadPending(Text, _pendingSegment, Shape);
            _pendingSegment = -1;
            Apply(padded, CaretIndex);
        };
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
        {
            base.OnTextInput(e);
            return;
        }

        // 自己接管：不让 TextBox 把原文插进来
        e.Handled = true;

        string text = Text ?? "";
        int caret = CaretIndex;
        int pending = _pendingSegment;

        foreach (char raw in e.Text)
        {
            if (!MaskedEdit.TryToDigit(raw, out char digit)) continue;

            (text, caret, pending) = MaskedEdit.TypeDigit(text, caret, digit, Shape);
        }

        _pendingSegment = pending;
        Apply(text, caret);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back:
            {
                e.Handled = true;
                _pendingSegment = -1;
                (string text, int caret) = MaskedEdit.Backspace(Text, CaretIndex, Shape);
                Apply(text, caret);
                return;
            }

            case Key.Delete:
            {
                e.Handled = true;
                _pendingSegment = -1;
                (string text, int caret) = MaskedEdit.ClearDigit(Text, CaretIndex, Shape);
                Apply(text, caret);
                return;
            }
        }

        base.OnKeyDown(e);
    }

    /// <summary>
    /// TextBox 没有可重写的 OnTextChanged，只能盯 <see cref="TextBox.TextProperty"/>。
    /// 外部写入（粘贴 / 绑定回填 / 老配置里的 "16:05"）在这里被压成掩码。
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != TextProperty || _applying) return;

        // 外部写入（绑定换任务 / 粘贴）之后，"等第二位"的状态就不成立了
        _pendingSegment = -1;

        string normalized = MaskedEdit.Normalize(Text, Shape);

        if (!string.Equals(normalized, Text, StringComparison.Ordinal))
        {
            Apply(normalized, normalized.Length);
        }
    }

    private void Apply(string text, int caret)
    {
        _applying = true;

        try
        {
            if (!string.Equals(Text, text, StringComparison.Ordinal))
            {
                Text = text;
            }

            CaretIndex = Math.Clamp(caret, 0, (Text ?? string.Empty).Length);
        }
        finally
        {
            _applying = false;
        }
    }
}
