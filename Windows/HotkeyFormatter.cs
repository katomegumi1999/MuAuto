using System;
using System.Collections.Generic;
using Avalonia.Input;

namespace MuAuto.Windows;

/// <summary>
/// Avalonia 按键事件 → Win32 热键字符串（如 "Ctrl+Alt+F6"）。
///
/// 存在的意义：这里只输出 <see cref="Win32KeyboardHook.ParseKeyToVkCode"/> 认识的名字。
/// 反例是方向键、小键盘、符号键 —— 它们能录进输入框，但 RegisterHotKey 拿不到 VK，
/// 结果是"设置成功但按了没反应"，这种静默失败比直接报错更难查。
/// </summary>
public static class HotkeyFormatter
{
    /// <summary>ParseKeyToVkCode 支持、且允许单独使用（不带修饰键）的导航键。</summary>
    private static readonly HashSet<string> StandaloneNavKeys = new(StringComparer.Ordinal)
    {
        "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "Pause", "Space"
    };

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftShift or Key.RightShift or
        Key.LeftAlt or Key.RightAlt or
        Key.LWin or Key.RWin;

    /// <summary>只按下修饰键时的提示文案。</summary>
    public static string DescribeModifiers(KeyModifiers modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Win");
        return parts.Count == 0 ? "继续按主键…" : string.Join('+', parts) + "+…";
    }

    /// <summary>把 Avalonia 的 Key 映射成 ParseKeyToVkCode 认识的键名，不认识的返回 null。</summary>
    public static string? KeyToName(Key key)
    {
        string name = key.ToString();

        // F1 ~ F24：直接同名（ParseKeyToVkCode 用 "F"+数字 解析）
        if (name.Length >= 2 && name[0] == 'F' && int.TryParse(name[1..], out int f) && f is >= 1 and <= 24)
        {
            return name;
        }

        // 主键盘数字：Avalonia 里是 D0 ~ D9，Win32 侧要 "0" ~ "9"
        if (name.Length == 2 && name[0] == 'D' && name[1] is >= '0' and <= '9')
        {
            return name[1].ToString();
        }

        // 字母
        if (name.Length == 1 && name[0] is >= 'A' and <= 'Z')
        {
            return name;
        }

        // 导航键 / 空格
        if (StandaloneNavKeys.Contains(name))
        {
            return name;
        }

        // 其余（方向键 / 小键盘 / 符号 / F13 以上未注册的等等）一律拒绝
        return null;
    }

    /// <summary>
    /// 组合成热键字符串。失败时 <paramref name="error"/> 给用户看得懂的原因。
    /// </summary>
    public static bool TryBuild(Key key, KeyModifiers modifiers, out string hotkey, out string error)
    {
        hotkey = string.Empty;
        error = string.Empty;

        string? baseName = KeyToName(key);
        if (baseName is null)
        {
            error = $"这个键不支持，请用 F1~F24 / 字母 / 数字 / Insert·Delete·Home·End·PageUp·PageDown";
            return false;
        }

        var parts = new List<string>(4);
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Win");

        bool isFunctionKey = baseName.Length >= 2 && baseName[0] == 'F';
        bool standaloneOk = isFunctionKey || StandaloneNavKeys.Contains(baseName);

        // 裸字母/数字会被全局抢走，正常打字都会触发 —— 必须带修饰键
        if (parts.Count == 0 && !standaloneOk)
        {
            error = "字母/数字键必须配合 Ctrl / Alt / Shift / Win，否则会抢走正常输入";
            return false;
        }

        parts.Add(baseName);
        hotkey = string.Join('+', parts);
        return true;
    }

    /// <summary>
    /// 规范化配置里读出来的历史值（例如旧版本手工写进 config.json 的 "f6"），
    /// 无法识别时返回原值，交给注册环节去报错。
    /// </summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        string trimmed = raw.Trim();
        if (!Win32NativeHotKeyManager.ParseHotkey(trimmed, out _, out _)) return trimmed;

        string[] parts = trimmed.Split(['+', '-', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return trimmed;

        var mods = new List<string>(3);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string mod = parts[i].ToUpperInvariant();
            string canonical = mod switch
            {
                "CTRL" or "CONTROL" => "Ctrl",
                "ALT" => "Alt",
                "SHIFT" => "Shift",
                "WIN" or "WINDOWS" => "Win",
                _ => string.Empty
            };
            if (canonical.Length > 0 && !mods.Contains(canonical)) mods.Add(canonical);
        }

        string key = parts[^1].ToUpperInvariant();
        mods.Add(key);
        return string.Join('+', mods);
    }
}
