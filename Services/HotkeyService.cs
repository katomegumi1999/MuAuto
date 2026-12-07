using System;
using MuAuto.Windows;

namespace MuAuto.Services;

public class HotkeyService : IHotkeyService
{
    private readonly Win32NativeHotKeyManager _nativeManager = new();
    private readonly Win32KeyboardHook _keyboardHook = new();
    private readonly ILoggerService? _logger;

    public event Action<uint, bool>? KeyChanged
    {
        add => _keyboardHook.KeyChanged += value;
        remove => _keyboardHook.KeyChanged -= value;
    }

    public HotkeyService(ILoggerService? logger = null)
    {
        _logger = logger;
    }

    public void Start()
    {
        _nativeManager.Start();
        _keyboardHook.Start();
        _logger?.Info("Windows 内核热键管理器与键盘监听已启动");
    }

    public void Stop()
    {
        _nativeManager.Stop();
        _keyboardHook.Stop();
        _logger?.Info("Windows 内核热键管理器与键盘监听已停止");
    }

    public bool Register(string keyName, Action callback)
    {
        bool success = _nativeManager.Register(keyName, callback);
        if (success)
        {
            _logger?.Info($"[Windows 内核注册成功] 热键: {keyName}");
        }
        else
        {
            _logger?.Warn($"[Windows 内核注册失败] 热键: {keyName} (可能被其他程序或系统占用)");
        }
        return success;
    }

    public void Unregister(string keyName)
    {
        _nativeManager.Unregister(keyName);
        _logger?.Info($"已注销内核热键: {keyName}");
    }

    public void UnregisterAll()
    {
        _nativeManager.UnregisterAll();
        _logger?.Info("已注销所有内核热键");
    }

    public bool IsRegistered(string keyName)
    {
        return _nativeManager.GetRegistrationStatus(keyName);
    }

    public void Dispose()
    {
        _nativeManager.Dispose();
        _keyboardHook.Dispose();
        GC.SuppressFinalize(this);
    }
}
