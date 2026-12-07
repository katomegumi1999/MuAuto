using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MuAuto.Models;

namespace MuAuto.Windows;

public class Win32InputHook : IDisposable
{
    public event Action<int, int>? MouseMoved;
    public event Action<MouseButton>? ButtonDown;
    public event Action<MouseButton>? ButtonUp;
    public event Action<int>? MouseWheeled;

    private IntPtr _hookId = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEvent _startedEvent = new(false);
    private bool _isDisposed;

    // Movement filter thresholds
    private const int MinMoveDistance = 2; // px
    private const long MinMoveIntervalMs = 8; // ms

    private int _lastReportedX = int.MinValue;
    private int _lastReportedY = int.MinValue;
    private long _lastReportedTimeMs;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    public bool IsRunning => _hookId != IntPtr.Zero;

    public void Start()
    {
        if (IsRunning || _hookThread != null)
        {
            return;
        }

        _startedEvent.Reset();
        _lastReportedX = int.MinValue;
        _lastReportedY = int.MinValue;
        _lastReportedTimeMs = 0;

        _hookThread = new Thread(HookThreadProc)
        {
            IsBackground = true,
            Name = "MuAutoMouseHookThread"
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

    private void HookThreadProc()
    {
        _hookThreadId = NativeMethods.GetCurrentThreadId();
        _hookProc = HookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookProc, hMod, 0);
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

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

            // Filter only MuAuto's own simulated playback (identified by MUAUTO_EXTRA_INFO).
            // Do NOT filter LLMHF_INJECTED, as Remote Desktop software (RDP, ToDesk, 向日葵, etc.)
            // injects input through Windows API, which Windows marks with LLMHF_INJECTED.
            bool isSelfInjected = hookStruct.dwExtraInfo == NativeMethods.MUAUTO_EXTRA_INFO;

            if (!isSelfInjected)
            {
                int message = (int)wParam;
                ProcessMouseEvent(message, hookStruct);
            }
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private void ProcessMouseEvent(int message, NativeMethods.MSLLHOOKSTRUCT hookStruct)
    {
        int x = hookStruct.pt.x;
        int y = hookStruct.pt.y;

        switch (message)
        {
            case NativeMethods.WM_MOUSEMOVE:
                HandleMouseMove(x, y);
                break;

            case NativeMethods.WM_LBUTTONDOWN:
                CommitMoveBeforeClick(x, y);
                ButtonDown?.Invoke(MouseButton.Left);
                break;

            case NativeMethods.WM_LBUTTONUP:
                CommitMoveBeforeClick(x, y);
                ButtonUp?.Invoke(MouseButton.Left);
                break;

            case NativeMethods.WM_RBUTTONDOWN:
                CommitMoveBeforeClick(x, y);
                ButtonDown?.Invoke(MouseButton.Right);
                break;

            case NativeMethods.WM_RBUTTONUP:
                CommitMoveBeforeClick(x, y);
                ButtonUp?.Invoke(MouseButton.Right);
                break;

            case NativeMethods.WM_MBUTTONDOWN:
                CommitMoveBeforeClick(x, y);
                ButtonDown?.Invoke(MouseButton.Middle);
                break;

            case NativeMethods.WM_MBUTTONUP:
                CommitMoveBeforeClick(x, y);
                ButtonUp?.Invoke(MouseButton.Middle);
                break;

            case NativeMethods.WM_XBUTTONDOWN:
                CommitMoveBeforeClick(x, y);
                uint xBtnDown = (hookStruct.mouseData >> 16) & 0xFFFF;
                ButtonDown?.Invoke(xBtnDown == 1 ? MouseButton.XButton1 : MouseButton.XButton2);
                break;

            case NativeMethods.WM_XBUTTONUP:
                CommitMoveBeforeClick(x, y);
                uint xBtnUp = (hookStruct.mouseData >> 16) & 0xFFFF;
                ButtonUp?.Invoke(xBtnUp == 1 ? MouseButton.XButton1 : MouseButton.XButton2);
                break;

            case NativeMethods.WM_MOUSEWHEEL:
                CommitMoveBeforeClick(x, y);
                short wheelDelta = unchecked((short)((hookStruct.mouseData >> 16) & 0xFFFF));
                MouseWheeled?.Invoke(wheelDelta);
                break;
        }
    }

    private void HandleMouseMove(int x, int y)
    {
        long now = _stopwatch.ElapsedMilliseconds;

        if (_lastReportedX != int.MinValue)
        {
            int dx = x - _lastReportedX;
            int dy = y - _lastReportedY;
            double distSq = dx * dx + dy * dy;

            // Optimization: if moved less than MinMoveDistance (2px) and interval < MinMoveIntervalMs (8ms), ignore jitter
            if (distSq < MinMoveDistance * MinMoveDistance && (now - _lastReportedTimeMs) < MinMoveIntervalMs)
            {
                return;
            }
        }

        _lastReportedX = x;
        _lastReportedY = y;
        _lastReportedTimeMs = now;
        MouseMoved?.Invoke(x, y);
    }

    private void CommitMoveBeforeClick(int x, int y)
    {
        if (_lastReportedX != x || _lastReportedY != y)
        {
            _lastReportedX = x;
            _lastReportedY = y;
            _lastReportedTimeMs = _stopwatch.ElapsedMilliseconds;
            MouseMoved?.Invoke(x, y);
        }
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
