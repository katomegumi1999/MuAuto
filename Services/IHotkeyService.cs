using System;

namespace MuAuto.Services;

public interface IHotkeyService : IDisposable
{
    event Action<uint, bool>? KeyChanged;
    void Start();
    void Stop();
    bool Register(string keyName, Action callback);
    void Unregister(string keyName);
    void UnregisterAll();
    bool IsRegistered(string keyName);
}
