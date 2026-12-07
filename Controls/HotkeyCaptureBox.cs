using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MuAuto.Windows;

namespace MuAuto.Controls;

/// <summary>
/// 热键捕获框：点一下，直接按下想要的组合键，就把 "Ctrl+Alt+F6" 这种字符串写进 <see cref="Hotkey"/>。
///
/// 几个刻意的取舍：
/// - 继承 TextBox 而不是 Button：TextBox 自带焦点/选中语义，Focusable 和键盘事件都现成；
///   但 IsReadOnly=true，所以用户不能手打文本（避免输入 "ctrl+f6" 这种歧义写法）。
/// - 用 SetCurrentValue 写 Hotkey，不直接给属性赋值 —— 否则会把 XAML 里的绑定顶掉，
///   表现为"录进去一次之后再改就不回写了"。
/// - Esc 取消、Backspace 清空。Delete 不清空，因为 Delete 本身是可以绑的热键。
/// </summary>
public class HotkeyCaptureBox : TextBox
{
    private const string IdleHint = "点击后按下组合键";
    private const string CapturingHint = "按下组合键…";
    private const double HintOpacity = 0.5;

    private bool _capturing;
    private DispatcherTimer? _messageTimer;

    public static readonly StyledProperty<string> HotkeyProperty =
        AvaloniaProperty.Register<HotkeyCaptureBox, string>(
            nameof(Hotkey),
            string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    /// <summary>热键字符串，例如 "F6"、"Ctrl+Alt+F6"；空串表示未绑定。</summary>
    public string Hotkey
    {
        get => GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    public HotkeyCaptureBox()
    {
        IsReadOnly = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        UpdateDisplay();
    }

    /// <summary>
    /// 必须重写：Avalonia 的隐式 ControlTheme 是按**类型精确**查找的。
    /// 不重写的话 HotkeyCaptureBox 找不到任何主题 → 没有 Template → 不生成任何视觉元素
    /// → DesiredSize 变成 0×0，界面上只剩一片空白（连 TextBox 的边框都没有）。
    /// 指回 TextBox 等于告诉 Avalonia："我的皮肤用 TextBox 那一套"。
    /// 注意 Style 选择器（如 FontFamily）对子类是匹配的，所以字体样式看着生效、模板却没有，
    /// 这也是这个 bug 特别容易误判成"样式问题"的原因。
    /// </summary>
    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == HotkeyProperty && !_capturing)
        {
            UpdateDisplay();
        }
    }

    // Avalonia 12 把 OnGotFocus / OnLostFocus 的参数统一成了 FocusChangedEventArgs
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _capturing = true;
        UpdateDisplay();
    }

    /// <summary>
    /// 必须单独处理点击：捕获完成后控件仍然持有焦点，第二次点击不会再触发 GotFocus，
    /// 只靠 OnGotFocus 会导致"录了一次之后再也改不动"。
    /// </summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _capturing = true;
        UpdateDisplay();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _capturing = false;
        UpdateDisplay();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_capturing)
        {
            base.OnKeyDown(e);
            return;
        }

        // 捕获期间吞掉所有按键，避免空格/回车/方向键把焦点或窗口状态改掉
        e.Handled = true;
        StopMessageTimer();

        if (e.Key == Key.Escape)
        {
            // 取消：不改 Hotkey，直接退出捕获态
            _capturing = false;
            UpdateDisplay();
            return;
        }

        if (e.Key == Key.Back)
        {
            SetCurrentValue(HotkeyProperty, string.Empty);
            _capturing = false;
            UpdateDisplay();
            return;
        }

        if (HotkeyFormatter.IsModifierKey(e.Key))
        {
            ShowMessage(HotkeyFormatter.DescribeModifiers(e.KeyModifiers));
            return;
        }

        if (HotkeyFormatter.TryBuild(e.Key, e.KeyModifiers, out string hotkey, out string error))
        {
            SetCurrentValue(HotkeyProperty, hotkey);
            _capturing = false;
            UpdateDisplay();
            return;
        }

        ShowMessage(error);
    }

    private void UpdateDisplay()
    {
        if (_capturing)
        {
            SetDisplay(CapturingHint, isHint: true);
            return;
        }

        string value = Hotkey;
        if (string.IsNullOrWhiteSpace(value))
        {
            SetDisplay(IdleHint, isHint: true);
            return;
        }

        SetDisplay(value, isHint: false);
    }

    private void ShowMessage(string message)
    {
        SetDisplay(message, isHint: false);

        StopMessageTimer();
        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _messageTimer.Tick += (_, _) =>
        {
            StopMessageTimer();
            if (_capturing) UpdateDisplay();
        };
        _messageTimer.Start();
    }

    private void StopMessageTimer()
    {
        if (_messageTimer is null) return;
        _messageTimer.Stop();
        _messageTimer = null;
    }

    private void SetDisplay(string text, bool isHint)
    {
        // 用 SetCurrentValue 而非 Text = ...，防止把外部对 Text 的绑定（如果有）打断
        SetCurrentValue(TextProperty, text);
        Opacity = isHint ? HintOpacity : 1.0;
    }
}
