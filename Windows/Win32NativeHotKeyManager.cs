using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MuAuto.Windows;

public class Win32NativeHotKeyManager : IDisposable
{
    private const int WM_USER_ACTION = 0x0400 + 201;

    private readonly ConcurrentDictionary<int, HotkeyEntry> _entriesById = new();
    private readonly ConcurrentDictionary<string, int> _idByKeyName = new();
    private readonly ConcurrentDictionary<string, bool> _statusByKeyName = new();
    private readonly ConcurrentQueue<Action> _pendingThreadActions = new();

    private Thread? _thread;
    private uint _threadId;
    private readonly ManualResetEvent _startedEvent = new(false);
    private int _idSequence = 1000;
    private bool _isDisposed;

    public bool IsRunning => _thread != null;

    private sealed class HotkeyEntry(int id, string keyName, uint modifiers, uint vk, Action callback)
    {
        public int Id { get; } = id;
        public string KeyName { get; } = keyName;
        public uint Modifiers { get; } = modifiers;
        public uint Vk { get; } = vk;
        public Action Callback { get; } = callback;
    }

    public void Start()
    {
        if (IsRunning) return;

        _startedEvent.Reset();
        _thread = new Thread(ThreadProc)
        {
            IsBackground = true,
            Name = "MuAutoNativeHotKeyLoopThread"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        _startedEvent.WaitOne(3000);
    }

    public void Stop()
    {
        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(1000);
            _thread = null;
            _threadId = 0;
        }
    }

    public bool Register(string keyName, Action callback)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        Start();

        if (!ParseHotkey(keyName, out uint modifiers, out uint vk))
        {
            _statusByKeyName[keyName] = false;
            return false;
        }

        // 先注销同名已有热键
        Unregister(keyName);

        int id = Interlocked.Increment(ref _idSequence);
        var entry = new HotkeyEntry(id, keyName, modifiers, vk, callback);

        var tcs = new TaskCompletionSource<bool>();
        _pendingThreadActions.Enqueue(() =>
        {
            bool success = NativeMethods.RegisterHotKey(IntPtr.Zero, id, modifiers, vk);
            if (success)
            {
                _entriesById[id] = entry;
                _idByKeyName[keyName] = id;
                _statusByKeyName[keyName] = true;
            }
            else
            {
                _statusByKeyName[keyName] = false;
            }
            tcs.TrySetResult(success);
        });

        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, WM_USER_ACTION, IntPtr.Zero, IntPtr.Zero);
        }

        bool ok = tcs.Task.Wait(1500) && tcs.Task.Result;
        return ok;
    }

    public void Unregister(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return;

        if (_idByKeyName.TryRemove(keyName, out int id) && _entriesById.TryRemove(id, out _))
        {
            _statusByKeyName.TryRemove(keyName, out _);

            _pendingThreadActions.Enqueue(() =>
            {
                NativeMethods.UnregisterHotKey(IntPtr.Zero, id);
            });

            if (_threadId != 0)
            {
                NativeMethods.PostThreadMessage(_threadId, WM_USER_ACTION, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }

    public void UnregisterAll()
    {
        var keys = _idByKeyName.Keys;
        foreach (var key in keys)
        {
            Unregister(key);
        }
    }

    public bool GetRegistrationStatus(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        return _statusByKeyName.TryGetValue(keyName, out bool ok) && ok;
    }

    private void ThreadProc()
    {
        _threadId = NativeMethods.GetCurrentThreadId();
        // 强制建立 Win32 线程消息队列
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);
        _startedEvent.Set();

        while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == NativeMethods.WM_HOTKEY)
            {
                int id = (int)msg.wParam;
                if (_entriesById.TryGetValue(id, out var entry))
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            entry.Callback();
                        }
                        catch
                        {
                        }
                    });
                }
            }
            else if (msg.message == WM_USER_ACTION)
            {
                while (_pendingThreadActions.TryDequeue(out var action))
                {
                    try
                    {
                        action();
                    }
                    catch
                    {
                    }
                }
            }

            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessage(ref msg);
        }

        // 线程退出前注销所有热键
        foreach (var id in _entriesById.Keys)
        {
            NativeMethods.UnregisterHotKey(IntPtr.Zero, id);
        }
        _entriesById.Clear();
        _idByKeyName.Clear();
        _statusByKeyName.Clear();
    }

    public static bool ParseHotkey(string hotkeyText, out uint modifiers, out uint vk)
    {
        modifiers = NativeMethods.MOD_NOREPEAT;
        vk = 0;

        if (string.IsNullOrWhiteSpace(hotkeyText)) return false;

        string[] parts = hotkeyText.Split(['+', '-', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        string keyPart = parts[^1];

        for (int i = 0; i < parts.Length - 1; i++)
        {
            string mod = parts[i].ToUpperInvariant();
            if (mod is "CTRL" or "CONTROL") modifiers |= NativeMethods.MOD_CONTROL;
            else if (mod is "ALT") modifiers |= NativeMethods.MOD_ALT;
            else if (mod is "SHIFT") modifiers |= NativeMethods.MOD_SHIFT;
            else if (mod is "WIN" or "WINDOWS") modifiers |= NativeMethods.MOD_WIN;
        }

        vk = Win32KeyboardHook.ParseKeyToVkCode(keyPart);
        return vk != 0;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        UnregisterAll();
        Stop();
        _startedEvent.Dispose();
        GC.SuppressFinalize(this);
    }
}
