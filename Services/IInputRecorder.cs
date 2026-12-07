using System;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;

namespace MuAuto.Services;

public interface IInputRecorder : IDisposable
{
    event Action<int>? ActionCountChanged;
    event Action<int, int>? MousePositionChanged;
    bool IsRecording { get; }
    int ActionCount { get; }

    Task StartAsync(CancellationToken token = default);
    Task<MouseActionFile> StopAsync();
}
