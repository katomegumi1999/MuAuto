using System;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;

namespace MuAuto.Services;

public interface IAutoClickerService : IDisposable
{
    event Action<int, int, int>? ProgressChanged;
    event Action<bool>? StateChanged;

    bool IsClicking { get; }

    Task StartAsync(AutoClickerConfig config, CancellationToken token);
    void EmergencyStop();
}
