using System;

namespace MuAuto.Windows;

/// <summary>
/// 判断屏幕坐标是否落在 MuAuto 自己的窗口上。
///
/// 用途：悬浮面板常驻后，用户在录制过程中点它（例如点"停止录制"）会被低级鼠标钩子
/// 原样录进宏里，导致下次回放先去点一下面板。这里用 WindowFromPoint + 进程 ID 判断，
/// 只认自己的窗口 —— 比维护窗口句柄列表稳（窗口移动、多显示器都不用同步）。
///
/// 刻意不用 WS_EX_TRANSPARENT 之类的方式让面板"穿透"，因为面板必须是可点的。
/// </summary>
internal static class SelfWindowGuard
{
    private static readonly uint SelfProcessId = NativeMethods.GetCurrentProcessId();

    // 鼠标移动事件频率可达 500Hz+，每次 WindowFromPoint 都是 user32 调用。
    // 移动判定允许复用 40ms 内的结论（位移 < 4px 时），点按/滚轮走精确判定。
    private const int MoveCacheMaxDistanceSq = 16;
    private const long MoveCacheMaxAgeMs = 40;

    private static int _lastX = int.MinValue;
    private static int _lastY = int.MinValue;
    private static long _lastCheckTick;
    private static bool _lastResult;

    /// <summary>精确判定（每次都真查），用于点按、滚轮这类低频事件。</summary>
    public static bool IsOverSelf(int x, int y)
    {
        try
        {
            var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { x = x, y = y });
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == SelfProcessId;
        }
        catch
        {
            // 查询失败就当作不在自己窗口上，宁可多录一个动作也不要丢用户输入
            return false;
        }
    }

    /// <summary>带短缓存判定，用于高频的鼠标移动事件。</summary>
    public static bool IsOverSelfCached(int x, int y)
    {
        long now = Environment.TickCount64;

        if (_lastX != int.MinValue)
        {
            int dx = x - _lastX;
            int dy = y - _lastY;
            if ((dx * dx + dy * dy) <= MoveCacheMaxDistanceSq && (now - _lastCheckTick) <= MoveCacheMaxAgeMs)
            {
                return _lastResult;
            }
        }

        _lastX = x;
        _lastY = y;
        _lastCheckTick = now;
        _lastResult = IsOverSelf(x, y);
        return _lastResult;
    }

    /// <summary>按当前光标位置判定（供没有坐标参数的事件回调使用）。</summary>
    public static bool IsCursorOverSelf()
    {
        if (!NativeMethods.GetCursorPos(out var pt))
        {
            return false;
        }

        return IsOverSelf(pt.x, pt.y);
    }
}
