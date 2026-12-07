using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MuAuto.Models;
using MuAuto.Mouse;

namespace MuAuto.Windows;

public class Win32SendInput
{
    private readonly HashSet<MouseButton> _pressedButtons = [];
    private readonly object _lock = new();

    public Point2D GetCurrentPosition()
    {
        if (NativeMethods.GetCursorPos(out var pt))
        {
            return new Point2D(pt.x, pt.y);
        }
        return new Point2D(0, 0);
    }

    public void MoveTo(int x, int y)
    {
        NativeMethods.SetCursorPos(x, y);

        // Send a 0-offset relative move with MUAUTO_EXTRA_INFO so hooks know it's injected
        // without causing normalization/rounding drift or remote desktop virtual display errors
        SendMouseEvent(NativeMethods.MOUSEEVENTF_MOVE, 0, 0, 0);
    }

    public void ButtonDown(MouseButton button)
    {
        lock (_lock)
        {
            _pressedButtons.Add(button);
        }

        uint flag = button switch
        {
            MouseButton.Left => NativeMethods.MOUSEEVENTF_LEFTDOWN,
            MouseButton.Right => NativeMethods.MOUSEEVENTF_RIGHTDOWN,
            MouseButton.Middle => NativeMethods.MOUSEEVENTF_MIDDLEDOWN,
            MouseButton.XButton1 => NativeMethods.MOUSEEVENTF_XDOWN,
            MouseButton.XButton2 => NativeMethods.MOUSEEVENTF_XDOWN,
            _ => 0
        };

        uint data = button switch
        {
            MouseButton.XButton1 => 0x0001,
            MouseButton.XButton2 => 0x0002,
            _ => 0
        };

        if (flag != 0)
        {
            SendMouseEvent(flag, 0, 0, data);
        }
    }

    public void ButtonUp(MouseButton button)
    {
        lock (_lock)
        {
            _pressedButtons.Remove(button);
        }

        uint flag = button switch
        {
            MouseButton.Left => NativeMethods.MOUSEEVENTF_LEFTUP,
            MouseButton.Right => NativeMethods.MOUSEEVENTF_RIGHTUP,
            MouseButton.Middle => NativeMethods.MOUSEEVENTF_MIDDLEUP,
            MouseButton.XButton1 => NativeMethods.MOUSEEVENTF_XUP,
            MouseButton.XButton2 => NativeMethods.MOUSEEVENTF_XUP,
            _ => 0
        };

        uint data = button switch
        {
            MouseButton.XButton1 => 0x0001,
            MouseButton.XButton2 => 0x0002,
            _ => 0
        };

        if (flag != 0)
        {
            SendMouseEvent(flag, 0, 0, data);
        }
    }

    public void Wheel(int delta)
    {
        SendMouseEvent(NativeMethods.MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)delta));
    }

    public void ReleaseAllPressedButtons()
    {
        List<MouseButton> buttonsToRelease;
        lock (_lock)
        {
            buttonsToRelease = [.. _pressedButtons];
            _pressedButtons.Clear();
        }

        foreach (var button in buttonsToRelease)
        {
            uint flag = button switch
            {
                MouseButton.Left => NativeMethods.MOUSEEVENTF_LEFTUP,
                MouseButton.Right => NativeMethods.MOUSEEVENTF_RIGHTUP,
                MouseButton.Middle => NativeMethods.MOUSEEVENTF_MIDDLEUP,
                MouseButton.XButton1 => NativeMethods.MOUSEEVENTF_XUP,
                MouseButton.XButton2 => NativeMethods.MOUSEEVENTF_XUP,
                _ => 0
            };

            uint data = button switch
            {
                MouseButton.XButton1 => 0x0001,
                MouseButton.XButton2 => 0x0002,
                _ => 0
            };

            if (flag != 0)
            {
                SendMouseEvent(flag, 0, 0, data);
            }
        }
    }

    private static void SendMouseEvent(uint flags, int dx, int dy, uint mouseData)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            mi = new NativeMethods.MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                mouseData = mouseData,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = NativeMethods.MUAUTO_EXTRA_INFO
            }
        };

        NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private readonly HashSet<uint> _pressedKeys = [];

    public void KeyDown(uint vkCode)
    {
        lock (_lock)
        {
            _pressedKeys.Add(vkCode);
        }

        SendKeyboardEvent(vkCode, 0);
    }

    public void KeyUp(uint vkCode)
    {
        lock (_lock)
        {
            _pressedKeys.Remove(vkCode);
        }

        SendKeyboardEvent(vkCode, NativeMethods.KEYEVENTF_KEYUP);
    }

    public void ReleaseAllPressedKeys()
    {
        List<uint> keysToRelease;
        lock (_lock)
        {
            keysToRelease = [.. _pressedKeys];
            _pressedKeys.Clear();
        }

        foreach (var vkCode in keysToRelease)
        {
            SendKeyboardEvent(vkCode, NativeMethods.KEYEVENTF_KEYUP);
        }
    }

    public void ReleaseAll()
    {
        ReleaseAllPressedButtons();
        ReleaseAllPressedKeys();
    }

    private static void SendKeyboardEvent(uint vkCode, uint flags)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = (ushort)vkCode,
                wScan = 0,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = NativeMethods.MUAUTO_EXTRA_INFO
            }
        };

        NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
    }
}
