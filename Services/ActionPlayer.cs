using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;
using MuAuto.Mouse;
using MuAuto.Windows;

namespace MuAuto.Services;

public class ActionPlayer : IActionPlayer
{
    private readonly Win32SendInput _sendInput = new();
    private readonly ILoggerService? _logger;
    private readonly Random _random = new();

    private readonly IMouseTrajectoryGenerator _humanGenerator = new HumanMouseTrajectoryGenerator();
    private readonly IMouseTrajectoryGenerator _bezierGenerator = new BezierTrajectoryGenerator();
    private readonly IMouseTrajectoryGenerator _linearGenerator = new LinearTrajectoryGenerator();

    public event Action<int, int>? LoopProgressChanged;
    public event Action<int, int, int>? LoopCompleted;
    public event Action<IReadOnlyList<Point2D>, Point2D, Point2D>? TrajectoryStarted;
    public event Action<Point2D>? TrajectoryStepChanged;
    public event Action? TrajectoryCompleted;
    public event Action<bool>? PauseStateChanged;
    public bool IsPlaying { get; private set; }

    // 暂停闸门：Set = 继续运行，Reset = 挂起等待。
    // 用轮询而不是阻塞 WaitOne，是为了让暂停期间仍能立刻响应取消（紧急停止 / 停止回放）。
    private readonly ManualResetEventSlim _resumeGate = new(true);

    public bool IsPaused => !_resumeGate.IsSet;

    public void Pause()
    {
        if (!IsPlaying || IsPaused)
        {
            return;
        }

        _resumeGate.Reset();

        // 关键：暂停瞬间把按下的键鼠全部释放。
        // 宏里 Down 和 Up 可能隔了好几个动作，挂在中间暂停会把用户的键/键卡在按下状态。
        _sendInput.ReleaseAll();
        _logger?.Info("回放已暂停（已释放所有按下的鼠标按键与键盘按键）");
        PauseStateChanged?.Invoke(true);
    }

    public void Resume()
    {
        if (!IsPaused)
        {
            return;
        }

        _resumeGate.Set();
        _logger?.Info("回放已继续");
        PauseStateChanged?.Invoke(false);
    }

    public ActionPlayer(ILoggerService? logger = null)
    {
        _logger = logger;
    }

    public async Task PlayAsync(MouseActionFile actionFile, PlaybackOptions options, CancellationToken token)
    {
        if (actionFile.Actions.Count == 0)
        {
            _logger?.Warn("动作列表为空，无法播放");
            return;
        }

        IsPlaying = true;
        _resumeGate.Set();
        _logger?.Info($"开始播放动作: {actionFile.Name}，共 {actionFile.Actions.Count} 个动作，循环设置: {(options.LoopCount == 0 ? "无限" : options.LoopCount)} 次");

        int currentLoop = 0;
        int totalLoops = options.LoopCount;

        try
        {
            NativeMethods.timeBeginPeriod(1);

            while (!token.IsCancellationRequested)
            {
                await WaitWhilePausedAsync(token);
                currentLoop++;
                LoopProgressChanged?.Invoke(currentLoop, totalLoops);
                _logger?.Info($"开始第 {currentLoop} 轮循环");

                await ExecuteSingleLoopAsync(actionFile.Actions, options, token);

                // 这一轮跑完后鼠标真正停在哪。
                // 用 GetCursorPos 而不是读最后一个动作的坐标：开了落点抖动（EndpointJitter）后
                // 引擎会在目标附近随机偏移，实际落点和文件里记的能差几十像素。
                if (NativeMethods.GetCursorPos(out NativeMethods.POINT loopEnd))
                {
                    LoopCompleted?.Invoke(currentLoop, loopEnd.x, loopEnd.y);
                }

                // Check termination for finite loop count
                if (totalLoops > 0 && currentLoop >= totalLoops)
                {
                    _logger?.Info($"所有循环完成（共 {currentLoop} 轮）");
                    break;
                }

                // Wait loop interval before next iteration
                int intervalMs = options.IntervalMs;
                if (options.RandomInterval)
                {
                    intervalMs = _random.Next(
                        Math.Min(options.RandomIntervalMinMs, options.RandomIntervalMaxMs),
                        Math.Max(options.RandomIntervalMinMs, options.RandomIntervalMaxMs) + 1);
                }
                intervalMs = ScaleDelay(intervalMs, options.SpeedRate);

                if (intervalMs > 0)
                {
                    await Task.Delay(intervalMs, token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger?.Info("动作播放被用户取消或紧急停止");
        }
        catch (Exception ex)
        {
            _logger?.Error("动作播放出现异常", ex);
        }
        finally
        {
            NativeMethods.timeEndPeriod(1);

            bool wasPaused = IsPaused;
            _resumeGate.Set(); // 复位闸门，否则下一轮播放会一起步就卡在暂停
            IsPlaying = false;
            if (wasPaused)
            {
                PauseStateChanged?.Invoke(false);
            }
            TrajectoryCompleted?.Invoke();
            // Crucial: Release all pressed mouse buttons and keyboard keys
            _sendInput.ReleaseAll();
        }
    }

    /// <summary>
    /// 暂停期间的等待。20ms 轮询即可：既不会烧 CPU，又能让停止/急停在一帧内被感知。
    /// </summary>
    private async Task WaitWhilePausedAsync(CancellationToken token)
    {
        while (!_resumeGate.IsSet)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(20, token);
        }
    }

    public void EmergencyStop()
    {
        _resumeGate.Set();
        TrajectoryCompleted?.Invoke();
        _sendInput.ReleaseAll();
        _logger?.Info("执行紧急停止并释放所有鼠标按键与键盘按键");
    }

    private async Task ExecuteSingleLoopAsync(IReadOnlyList<MouseAction> actions, PlaybackOptions options, CancellationToken token)
    {
        bool isMouseButtonDown = false;

        // Virtual screen bounds for clamping
        int vLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        int vRight = vWidth > 0 ? vLeft + vWidth - 1 : int.MaxValue;
        int vBottom = vHeight > 0 ? vTop + vHeight - 1 : int.MaxValue;

        var trajectoryOptions = new MouseTrajectoryOptions
        {
            Randomness = options.Randomness,
            ControlPointOffset = options.ControlPointOffset,
            SpeedRandomness = options.SpeedRandomness,
            EndpointJitter = options.EndpointJitter,
            EndpointJitterRadius = options.EndpointJitterRadius
        };

        for (int i = 0; i < actions.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            // 暂停检查点：放在每个动作开始之前，保证不会把宏切在动作中间
            await WaitWhilePausedAsync(token);

            var action = actions[i];

            // 1. Calculate action delay
            int delayMs = action.DelayMs;
            if (options.RandomDelayEnabled && delayMs > 0)
            {
                int minDelay = Math.Min(options.RandomDelayMinMs, options.RandomDelayMaxMs);
                int maxDelay = Math.Max(options.RandomDelayMinMs, options.RandomDelayMaxMs);
                int jitter = _random.Next(minDelay, maxDelay + 1);
                delayMs = Math.Max(0, delayMs + (jitter - (minDelay + maxDelay) / 2));
            }
            delayMs = ScaleDelay(delayMs, options.SpeedRate);

            // 2. Process action by type
            switch (action.Type)
            {
                case MouseActionType.MouseMove:
                    // If dragging: replay exact recorded path faithfully
                    if (isMouseButtonDown)
                    {
                        if (delayMs > 0)
                        {
                            await Task.Delay(delayMs, token);
                        }
                        if (action.X.HasValue && action.Y.HasValue)
                        {
                            int targetX = Math.Clamp(action.X.Value, vLeft, vRight);
                            int targetY = Math.Clamp(action.Y.Value, vTop, vBottom);
                            _sendInput.MoveTo(targetX, targetY);
                        }
                    }
                    else
                    {
                        // Batch consecutive recorded moves into a single motion
                        int endIndex = i;
                        int totalDelayMs = delayMs;

                        while (endIndex + 1 < actions.Count && actions[endIndex + 1].Type == MouseActionType.MouseMove)
                        {
                            endIndex++;
                            int nextDelay = actions[endIndex].DelayMs;
                            if (options.RandomDelayEnabled && nextDelay > 0)
                            {
                                int minDelay = Math.Min(options.RandomDelayMinMs, options.RandomDelayMaxMs);
                                int maxDelay = Math.Max(options.RandomDelayMinMs, options.RandomDelayMaxMs);
                                int jitter = _random.Next(minDelay, maxDelay + 1);
                                nextDelay = Math.Max(0, nextDelay + (jitter - (minDelay + maxDelay) / 2));
                            }
                            nextDelay = ScaleDelay(nextDelay, options.SpeedRate);
                            totalDelayMs += nextDelay;
                        }

                        var finalAction = actions[endIndex];
                        if (finalAction.X.HasValue && finalAction.Y.HasValue)
                        {
                            int targetX = Math.Clamp(finalAction.X.Value, vLeft, vRight);
                            int targetY = Math.Clamp(finalAction.Y.Value, vTop, vBottom);

                            if (!options.HumanMouseEnabled)
                            {
                                // Movement Trajectory Disabled (Instant Jump / Direct Snap Mode):
                                // Wait the user's recorded interval, then instantly teleport directly to destination!
                                if (totalDelayMs > 0)
                                {
                                    await Task.Delay(totalDelayMs, token);
                                }
                                _sendInput.MoveTo(targetX, targetY);
                                if (options.ShowTrajectoryOverlay)
                                {
                                    TrajectoryStepChanged?.Invoke(new Point2D(targetX, targetY));
                                }
                            }
                            else
                            {
                                bool followedByClick = (endIndex + 1 < actions.Count) &&
                                                      actions[endIndex + 1].Type == MouseActionType.MouseButtonDown;

                                Point2D currentPos = _sendInput.GetCurrentPosition();
                                Point2D destination = new(targetX, targetY);

                                if (followedByClick && options.EndpointJitter && options.EndpointJitterRadius > 0)
                                {
                                    int r = options.EndpointJitterRadius;
                                    int jx = _random.Next(-r, r + 1);
                                    int jy = _random.Next(-r, r + 1);
                                    destination = new Point2D(
                                        Math.Clamp(targetX + jx, vLeft, vRight),
                                        Math.Clamp(targetY + jy, vTop, vBottom));
                                }

                                IMouseTrajectoryGenerator generator = options.TrajectoryType switch
                                {
                                    "Linear" => _linearGenerator,
                                    "Bezier" => _bezierGenerator,
                                    _ => _humanGenerator
                                };

                                double distance = currentPos.DistanceTo(destination);

                                // Natural human travel time across the screen (Fitts's Law):
                                // Small moves (<100px): ~80-140ms
                                // Medium moves (100-500px): ~140-260ms
                                // Long moves (>500px): ~260-400ms
                                int baseMoveDuration = Math.Clamp((int)(distance * 0.32) + 80, 60, 400);
                                int naturalMoveDuration = Math.Max(15, ScaleDelay(baseMoveDuration, options.SpeedRate));

                                // Crucial: If totalDelayMs is longer than the actual movement time,
                                // the extra time was IDLE WAITING before user moved!
                                // Stay still during the idle pause, then execute the quick natural movement!
                                if (totalDelayMs > naturalMoveDuration)
                                {
                                    int idlePause = totalDelayMs - naturalMoveDuration;
                                    await Task.Delay(idlePause, token);
                                }
                                else if (totalDelayMs > 0)
                                {
                                    naturalMoveDuration = Math.Max(15, totalDelayMs);
                                }

                                var points = generator.Generate(currentPos, destination, trajectoryOptions);

                                // Target ~8ms per step for smooth 120Hz-like motion without CPU waste
                                int targetSteps = Math.Clamp(naturalMoveDuration / 8, 3, 40);
                                if (points.Count > targetSteps)
                                {
                                    var resampled = new List<Point2D>(targetSteps);
                                    for (int s = 0; s < targetSteps; s++)
                                    {
                                        int idx = (int)Math.Round((double)s / (targetSteps - 1) * (points.Count - 1));
                                        resampled.Add(points[idx]);
                                    }
                                    points = resampled;
                                }

                                if (options.ShowTrajectoryOverlay)
                                {
                                    TrajectoryStarted?.Invoke(points, currentPos, destination);
                                }

                                int stepCount = points.Count;
                                int stepDelay = stepCount > 0 ? Math.Max(1, naturalMoveDuration / stepCount) : 0;
                                int remainingDelay = Math.Max(0, naturalMoveDuration - (stepDelay * stepCount));

                                foreach (var pt in points)
                                {
                                    token.ThrowIfCancellationRequested();
                                    _sendInput.MoveTo(pt.X, pt.Y);
                                    if (options.ShowTrajectoryOverlay)
                                    {
                                        TrajectoryStepChanged?.Invoke(pt);
                                    }
                                    if (stepDelay > 0)
                                    {
                                        await Task.Delay(stepDelay, token);
                                    }
                                }

                                if (remainingDelay > 0)
                                {
                                    await Task.Delay(remainingDelay, token);
                                }

                                if (options.ShowTrajectoryOverlay)
                                {
                                    TrajectoryCompleted?.Invoke();
                                }
                            }
                        }

                        // Advance index to end of move segment
                        i = endIndex;
                    }
                    break;

                case MouseActionType.MouseButtonDown:
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token);
                    }
                    if (action.Button.HasValue)
                    {
                        _sendInput.ButtonDown(action.Button.Value);
                        isMouseButtonDown = true;
                    }
                    break;

                case MouseActionType.MouseButtonUp:
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token);
                    }
                    if (action.Button.HasValue)
                    {
                        _sendInput.ButtonUp(action.Button.Value);
                        isMouseButtonDown = false;
                    }
                    break;

                case MouseActionType.MouseWheel:
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token);
                    }
                    if (action.Delta.HasValue)
                    {
                        _sendInput.Wheel(action.Delta.Value);
                    }
                    break;

                case MouseActionType.KeyDown:
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token);
                    }
                    if (action.VkCode.HasValue)
                    {
                        _sendInput.KeyDown(action.VkCode.Value);
                    }
                    break;

                case MouseActionType.KeyUp:
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, token);
                    }
                    if (action.VkCode.HasValue)
                    {
                        _sendInput.KeyUp(action.VkCode.Value);
                    }
                    break;
            }
        }
    }

    private static int ScaleDelay(int delayMs, double speedRate)
    {
        if (delayMs <= 0) return 0;
        if (speedRate <= 0.05) speedRate = 0.05;
        return Math.Max(0, (int)Math.Round(delayMs / speedRate));
    }
}
