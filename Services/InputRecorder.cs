using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;
using MuAuto.Windows;

namespace MuAuto.Services;

public class InputRecorder : IInputRecorder
{
    private readonly Win32InputHook _mouseHook = new();
    private readonly IHotkeyService? _hotkeyService;
    private readonly ILoggerService? _logger;
    private readonly List<MouseAction> _actions = [];
    private readonly object _lock = new();
    private readonly Stopwatch _stopwatch = new();

    private bool _isFirstAction = true;
    private bool _isMouseDown;
    private int _currentX = int.MinValue;
    private int _currentY = int.MinValue;
    private int _lastCommittedX = int.MinValue;
    private int _lastCommittedY = int.MinValue;
    private bool _hasPendingMove;
    private bool _isDisposed;

    // 按在 MuAuto 自己窗口上的那一次点击：Down 被丢掉后，配对的 Up 也必须丢掉，
    // 否则会录出一个孤立的"抬起"动作。
    private bool _ignoringOwnClick;

    public event Action<int>? ActionCountChanged;
    public event Action<int, int>? MousePositionChanged;
    public bool IsRecording { get; private set; }

    public int ActionCount
    {
        get
        {
            lock (_lock)
            {
                return _actions.Count;
            }
        }
    }

    public InputRecorder(ILoggerService? logger = null, IHotkeyService? hotkeyService = null)
    {
        _logger = logger;
        _hotkeyService = hotkeyService;

        _mouseHook.MouseMoved += OnMouseMoved;
        _mouseHook.ButtonDown += OnButtonDown;
        _mouseHook.ButtonUp += OnButtonUp;
        _mouseHook.MouseWheeled += OnMouseWheeled;

        if (_hotkeyService != null)
        {
            _hotkeyService.KeyChanged += OnKeyChanged;
        }
    }

    public Task StartAsync(CancellationToken token = default)
    {
        lock (_lock)
        {
            _actions.Clear();
            _isFirstAction = true;
            _isMouseDown = false;
            _hasPendingMove = false;
            _currentX = int.MinValue;
            _currentY = int.MinValue;
            _lastCommittedX = int.MinValue;
            _lastCommittedY = int.MinValue;
            _ignoringOwnClick = false;
            IsRecording = true;
            _stopwatch.Restart();
        }

        _mouseHook.Start();
        ActionCountChanged?.Invoke(0);
        _logger?.Info("开始录制鼠标与键盘动作 (智能落点 + 拖拽保护模式)");
        return Task.CompletedTask;
    }

    public Task<MouseActionFile> StopAsync()
    {
        _mouseHook.Stop();
        _stopwatch.Stop();

        List<MouseAction> actionsCopy;
        lock (_lock)
        {
            // If there is any uncommitted pending move to the final resting point, commit it
            if (_hasPendingMove && _currentX != int.MinValue && (_currentX != _lastCommittedX || _currentY != _lastCommittedY))
            {
                int delay = GetElapsedAndReset();
                _actions.Add(MouseAction.CreateMove(_currentX, _currentY, delay));
                _hasPendingMove = false;
            }

            IsRecording = false;
            actionsCopy = [.. _actions];
        }

        _logger?.Info($"停止录制，共录制 {actionsCopy.Count} 个动作");

        var file = new MouseActionFile
        {
            Name = $"录制_{DateTime.Now:yyyyMMdd_HHmmss}",
            CreatedAt = DateTimeOffset.Now,
            Actions = actionsCopy
        };

        return Task.FromResult(file);
    }

    private void AddAction(MouseAction action)
    {
        int count;
        lock (_lock)
        {
            if (!IsRecording)
            {
                return;
            }
            _actions.Add(action);
            count = _actions.Count;
        }

        ActionCountChanged?.Invoke(count);
    }

    private int GetElapsedAndReset()
    {
        if (_isFirstAction)
        {
            _isFirstAction = false;
            _stopwatch.Restart();
            return 0;
        }

        long elapsed = _stopwatch.ElapsedMilliseconds;
        _stopwatch.Restart();
        return (int)Math.Min(int.MaxValue, elapsed);
    }

    private void CommitPendingMoveIfNeeded()
    {
        if (_hasPendingMove && _currentX != int.MinValue && (_currentX != _lastCommittedX || _currentY != _lastCommittedY))
        {
            int delay = GetElapsedAndReset();
            AddAction(MouseAction.CreateMove(_currentX, _currentY, delay));
            _lastCommittedX = _currentX;
            _lastCommittedY = _currentY;
            _hasPendingMove = false;
        }
    }

    private void OnMouseMoved(int x, int y)
    {
        if (!IsRecording) return;

        // 光标划过 MuAuto 自身窗口（主窗口 / 悬浮面板）时不算用户动作，
        // 否则鼠标只是从面板上移过，就会在宏里留下一个"移动到面板位置"的落点。
        if (SelfWindowGuard.IsOverSelfCached(x, y)) return;

        _currentX = x;
        _currentY = y;
        MousePositionChanged?.Invoke(x, y);

        if (_isMouseDown)
        {
            // DRAGGING: record every intermediate point to preserve the exact drag path
            int delay = GetElapsedAndReset();
            AddAction(MouseAction.CreateMove(x, y, delay));
            _lastCommittedX = x;
            _lastCommittedY = y;
            _hasPendingMove = false;
        }
        else
        {
            // NOT DRAGGING: smart target point mode - do not spam micro-moves, just track target destination
            _hasPendingMove = true;
        }
    }

    private void OnButtonDown(MouseButton button)
    {
        if (!IsRecording) return;

        // 点在 MuAuto 自己的窗口上（典型场景：录制中点悬浮面板的"停止"）不属于用户动作
        if (SelfWindowGuard.IsCursorOverSelf())
        {
            _ignoringOwnClick = true;
            return;
        }

        _ignoringOwnClick = false;
        _isMouseDown = true;
        CommitPendingMoveIfNeeded();

        int delay = GetElapsedAndReset();
        AddAction(MouseAction.CreateButtonDown(button, delay));
    }

    private void OnButtonUp(MouseButton button)
    {
        if (!IsRecording) return;

        if (_ignoringOwnClick)
        {
            _ignoringOwnClick = false;
            return;
        }

        _isMouseDown = false;
        int delay = GetElapsedAndReset();
        AddAction(MouseAction.CreateButtonUp(button, delay));
    }

    private void OnMouseWheeled(int delta)
    {
        if (!IsRecording) return;

        if (SelfWindowGuard.IsCursorOverSelf()) return;

        CommitPendingMoveIfNeeded();

        int delay = GetElapsedAndReset();
        AddAction(MouseAction.CreateWheel(delta, delay));
    }

    private void OnKeyChanged(uint vkCode, bool isDown)
    {
        if (!IsRecording) return;

        CommitPendingMoveIfNeeded();

        string keyName = Win32KeyboardHook.VkCodeToKeyName(vkCode);
        int delay = GetElapsedAndReset();

        if (isDown)
        {
            AddAction(MouseAction.CreateKeyDown(vkCode, keyName, delay));
        }
        else
        {
            AddAction(MouseAction.CreateKeyUp(vkCode, keyName, delay));
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;

        if (_hotkeyService != null)
        {
            _hotkeyService.KeyChanged -= OnKeyChanged;
        }

        _mouseHook.Dispose();
        GC.SuppressFinalize(this);
    }
}
