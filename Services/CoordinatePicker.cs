using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MuAuto.Windows;

namespace MuAuto.Services;

public class CoordinatePicker : IDisposable
{
    private const int VK_ESCAPE = 0x1B;

    private IntPtr _hookId = IntPtr.Zero;
    private IntPtr _keyboardHookId = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc;
    private NativeMethods.HookProc? _keyboardHookProc;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEvent _startedEvent = new(false);

    public event Action<int, int>? CoordinatePicked;
    public event Action? PickCancelled;
    public bool IsPicking => _hookId != IntPtr.Zero;

    public void StartPicking()
    {
        if (IsPicking || _hookThread != null)
        {
            return;
        }

        _startedEvent.Reset();
        _hookThread = new Thread(HookThreadProc)
        {
            IsBackground = true,
            Name = "MuAutoCoordinatePickerThread"
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();

        // 等钩子真正就位再返回：这样调用方可以安全地在返回后立刻隐藏窗口，
        // 不会漏掉隐藏瞬间的那次点击。
        _startedEvent.WaitOne(2000);
    }

    public void CancelPicking()
    {
        Stop();
        PickCancelled?.Invoke();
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
        _keyboardHookId = IntPtr.Zero;
    }

    private void HookThreadProc()
    {
        _hookThreadId = NativeMethods.GetCurrentThreadId();
        _hookProc = HookCallback;
        _keyboardHookProc = KeyboardHookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookProc, hMod, 0);
        _keyboardHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
        _startedEvent.Set();

        if (_hookId != IntPtr.Zero || _keyboardHookId != IntPtr.Zero)
        {
            while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessage(ref msg);
            }

            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
            }
            if (_keyboardHookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHookId);
            }
            _hookId = IntPtr.Zero;
            _keyboardHookId = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = (int)wParam;
            if (message == NativeMethods.WM_LBUTTONDOWN || message == NativeMethods.WM_RBUTTONDOWN)
            {
                var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

                // 忽略本程序自己注入的点击（连点器 / 宏回放），避免把自动点击当成用户拾取
                if (hookStruct.dwExtraInfo == NativeMethods.MUAUTO_EXTRA_INFO)
                {
                    return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                }

                int x = hookStruct.pt.x;
                int y = hookStruct.pt.y;

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Stop();
                    CoordinatePicked?.Invoke(x, y);
                });

                // 吞掉拾取时的鼠标点击，避免误触点击目标窗口
                return (IntPtr)1;
            }
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = (int)wParam;
            if (message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN)
            {
                var kbStruct = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                if (kbStruct.vkCode == VK_ESCAPE)
                {
                    // 同样走线程池：Stop() 会给钩子线程投递 WM_QUIT 并 Join，
                    // 在当前（钩子线程）里直接调用会自锁。
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        Stop();
                        PickCancelled?.Invoke();
                    });

                    // 吞掉 ESC，避免取消动作传递到目标窗口
                    return (IntPtr)1;
                }
            }
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }
}
