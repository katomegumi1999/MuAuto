using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MuAuto.Windows;

public class Win32KeyboardHook : IDisposable
{
    private IntPtr _hookId = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEvent _startedEvent = new(false);
    private bool _isDisposed;

    private readonly ConcurrentDictionary<uint, Action> _hotkeyActions = new();

    public bool IsRunning => _hookId != IntPtr.Zero;

    public void Start()
    {
        if (IsRunning || _hookThread != null)
        {
            return;
        }

        _startedEvent.Reset();

        _hookThread = new Thread(HookThreadProc)
        {
            IsBackground = true,
            Name = "MuAutoKeyboardHookThread"
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();

        _startedEvent.WaitOne(2000);
    }

    public void Stop()
    {
        if (_hookThreadId != 0)
        {
            NativeMethods.PostThreadMessage(_hookThreadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _hookThread?.Join(1000);
            _hookThread = null;
            _hookThreadId = 0;
        }
        _hookId = IntPtr.Zero;
    }

    public bool RegisterHotkey(string keyName, Action callback)
    {
        uint vkCode = ParseKeyToVkCode(keyName);
        if (vkCode == 0)
        {
            return false;
        }

        _hotkeyActions[vkCode] = callback;
        return true;
    }

    public void UnregisterHotkey(string keyName)
    {
        uint vkCode = ParseKeyToVkCode(keyName);
        if (vkCode != 0)
        {
            _hotkeyActions.TryRemove(vkCode, out _);
        }
    }

    public void UnregisterAll()
    {
        _hotkeyActions.Clear();
    }

    private void HookThreadProc()
    {
        _hookThreadId = NativeMethods.GetCurrentThreadId();
        _hookProc = HookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _hookProc, hMod, 0);
        _startedEvent.Set();

        if (_hookId != IntPtr.Zero)
        {
            while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessage(ref msg);
            }

            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    public event Action<uint, bool>? KeyChanged;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var hookStruct = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

            // Filter only MuAuto's own simulated playback (identified by MUAUTO_EXTRA_INFO).
            // Do NOT filter LLKHF_INJECTED, as Remote Desktop software (RDP, ToDesk, 向日葵, etc.)
            // injects input through Windows API, which Windows marks with LLKHF_INJECTED.
            bool isSelfInjected = hookStruct.dwExtraInfo == NativeMethods.MUAUTO_EXTRA_INFO;

            if (!isSelfInjected)
            {
                int message = (int)wParam;
                bool isDown = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                bool isUp = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                if (_hotkeyActions.TryGetValue(hookStruct.vkCode, out var action))
                {
                    if (isDown)
                    {
                        // Execute hotkey callback in background
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try
                            {
                                action();
                            }
                            catch
                            {
                                // Ignore
                            }
                        });
                    }
                }
                else if (isDown || isUp)
                {
                    KeyChanged?.Invoke(hookStruct.vkCode, isDown);
                }
            }
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    public static string VkCodeToKeyName(uint vkCode)
    {
        // F1 - F24
        if (vkCode is >= 0x70 and <= 0x87)
        {
            return $"F{vkCode - 0x70 + 1}";
        }

        // A - Z
        if (vkCode is >= 0x41 and <= 0x5A)
        {
            return ((char)vkCode).ToString();
        }

        // 0 - 9
        if (vkCode is >= 0x30 and <= 0x39)
        {
            return ((char)vkCode).ToString();
        }

        return vkCode switch
        {
            0x1B => "ESC",
            0x20 => "SPACE",
            0x09 => "TAB",
            0x0D => "ENTER",
            0x08 => "BACKSPACE",
            0x10 => "SHIFT",
            0x11 => "CONTROL",
            0x12 => "ALT",
            0x13 => "PAUSE",
            0x14 => "CAPSLOCK",
            0x2D => "INSERT",
            0x2E => "DELETE",
            0x24 => "HOME",
            0x23 => "END",
            0x21 => "PAGEUP",
            0x22 => "PAGEDOWN",
            0x25 => "LEFT",
            0x26 => "UP",
            0x27 => "RIGHT",
            0x28 => "DOWN",
            0x5B or 0x5C => "WIN",
            _ => $"VK_{vkCode:X2}"
        };
    }

    public static uint ParseKeyToVkCode(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return 0;
        }

        string upper = keyName.Trim().ToUpperInvariant();

        // F1 - F24
        if (upper.StartsWith('F') && int.TryParse(upper[1..], out int fIndex) && fIndex is >= 1 and <= 24)
        {
            return (uint)(0x70 + (fIndex - 1)); // 0x70 = VK_F1
        }

        return upper switch
        {
            "ESCAPE" or "ESC" => 0x1B,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" or "RETURN" => 0x0D,
            "PAUSE" => 0x13,
            "INSERT" => 0x2D,
            "DELETE" => 0x2E,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            _ => upper.Length == 1 && upper[0] >= 'A' && upper[0] <= 'Z'
                ? (uint)upper[0]
                : upper.Length == 1 && upper[0] >= '0' && upper[0] <= '9'
                    ? (uint)upper[0]
                    : 0
        };
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        Stop();
        _startedEvent.Dispose();
        GC.SuppressFinalize(this);
    }
}
