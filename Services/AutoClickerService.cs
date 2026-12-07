using System;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;
using MuAuto.Mouse;
using MuAuto.Windows;

namespace MuAuto.Services;

public class AutoClickerService : IAutoClickerService
{
    private readonly Win32SendInput _sendInput = new();
    private readonly ILoggerService? _logger;
    private readonly Random _random = new();

    public event Action<int, int, int>? ProgressChanged;
    public event Action<bool>? StateChanged;

    public bool IsClicking { get; private set; }

    public AutoClickerService(ILoggerService? logger = null)
    {
        _logger = logger;
    }

    public async Task StartAsync(AutoClickerConfig config, CancellationToken token)
    {
        if (IsClicking) return;

        IsClicking = true;
        StateChanged?.Invoke(true);
        _logger?.Info($"启动鼠标连点器: 目标={(config.UseFixedPoint ? $"({config.TargetX}, {config.TargetY})" : "跟随光标")}, 按键={config.Button}, 双击={config.IsDoubleClick}, 循环间隔={config.CycleIntervalMs}ms, 落点噪音={(config.RandomJitter ? $"±{config.JitterRadius}px" : "关闭")}");

        int currentCycle = 0;
        int totalClicks = 0;
        int totalCycles = config.TotalCycles;

        try
        {
            NativeMethods.timeBeginPeriod(1);

            while (!token.IsCancellationRequested)
            {
                currentCycle++;

                // 确定本轮点击次数
                int clicksInThisCycle = config.RandomClicksPerCycle
                    ? _random.Next(
                        Math.Min(config.MinClicksPerCycle, config.MaxClicksPerCycle),
                        Math.Max(config.MinClicksPerCycle, config.MaxClicksPerCycle) + 1)
                    : Math.Max(1, config.ClicksPerCycle);

                for (int i = 0; i < clicksInThisCycle; i++)
                {
                    if (token.IsCancellationRequested) break;

                    // 若使用固定坐标，将光标定位到指定位置
                    if (config.UseFixedPoint)
                    {
                        int targetX = config.TargetX;
                        int targetY = config.TargetY;

                        // 落点随机噪音：与宏回放共用同一份 Jitter 实现，每次点击独立漂移
                        if (config.RandomJitter)
                        {
                            var jittered = Jitter.Apply(new Point2D(targetX, targetY), config.JitterRadius, _random);
                            targetX = jittered.X;
                            targetY = jittered.Y;
                        }

                        _sendInput.MoveTo(targetX, targetY);
                    }

                    // 执行点击 (Down -> 微延迟 -> Up)
                    const int downHoldMs = 12;
                    _sendInput.ButtonDown(config.Button);
                    await Task.Delay(downHoldMs, token);
                    _sendInput.ButtonUp(config.Button);

                    // 双击模式：补第二次点击
                    if (config.IsDoubleClick)
                    {
                        await Task.Delay(25, token);
                        _sendInput.ButtonDown(config.Button);
                        await Task.Delay(downHoldMs, token);
                        _sendInput.ButtonUp(config.Button);
                    }

                    totalClicks++;
                    ProgressChanged?.Invoke(currentCycle, totalCycles, totalClicks);

                    // 每次点击之间的间隔 (非本轮最后一次点击才需延时)
                    if (i < clicksInThisCycle - 1)
                    {
                        int clickDelay = config.RandomClickInterval
                            ? _random.Next(
                                Math.Min(config.ClickIntervalMinMs, config.ClickIntervalMaxMs),
                                Math.Max(config.ClickIntervalMinMs, config.ClickIntervalMaxMs) + 1)
                            : config.ClickIntervalMs;

                        int remainingDelay = Math.Max(1, clickDelay - downHoldMs);
                        await Task.Delay(remainingDelay, token);
                    }
                }

                // 判断是否达到指定的总循环轮数
                if (totalCycles > 0 && currentCycle >= totalCycles)
                {
                    _logger?.Info($"连点器完成所有预设循环: 共 {currentCycle} 轮，累计点击 {totalClicks} 次");
                    break;
                }

                // 循环间隔延时 (若为0则无缝立即进入下一轮)
                int cycleDelay = config.CycleIntervalMs;
                if (config.RandomCycleInterval)
                {
                    cycleDelay = _random.Next(
                        Math.Min(config.CycleIntervalMinMs, config.CycleIntervalMaxMs),
                        Math.Max(config.CycleIntervalMinMs, config.CycleIntervalMaxMs) + 1);
                }

                if (cycleDelay > 0)
                {
                    await Task.Delay(cycleDelay, token);
                }
                else
                {
                    // 循环间隔为0时，出让UI/线程片刻防止极高频CPU打满
                    await Task.Yield();
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger?.Info("鼠标连点器已停止或已中断");
        }
        catch (Exception ex)
        {
            _logger?.Error("鼠标连点器执行异常", ex);
        }
        finally
        {
            NativeMethods.timeEndPeriod(1);
            _sendInput.ReleaseAllPressedButtons();
            IsClicking = false;
            StateChanged?.Invoke(false);
        }
    }

    public void EmergencyStop()
    {
        _sendInput.ReleaseAllPressedButtons();
        IsClicking = false;
        StateChanged?.Invoke(false);
    }

    public void Dispose()
    {
        EmergencyStop();
        GC.SuppressFinalize(this);
    }
}
