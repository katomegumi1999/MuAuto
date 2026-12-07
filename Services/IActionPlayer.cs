using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;
using MuAuto.Mouse;

namespace MuAuto.Services;

public interface IActionPlayer
{
    event Action<int, int>? LoopProgressChanged;

    /// <summary>
    /// 每轮结束时的真实鼠标落点（轮次, x, y）。开了落点抖动后每一轮的终点都不一样，
    /// 这里给的是那一刻 GetCursorPos 读到的真值，不是动作文件里记录的坐标。
    /// </summary>
    event Action<int, int, int>? LoopCompleted;

    event Action<IReadOnlyList<Point2D>, Point2D, Point2D>? TrajectoryStarted;
    event Action<Point2D>? TrajectoryStepChanged;
    event Action? TrajectoryCompleted;
    event Action<bool>? PauseStateChanged;

    bool IsPlaying { get; }

    bool IsPaused { get; }

    Task PlayAsync(MouseActionFile actionFile, PlaybackOptions options, CancellationToken token);

    /// <summary>
    /// 暂停回放。只在两个动作之间生效：正在执行的那一步（轨迹移动 / 一次点击）会先走完，
    /// 避免把宏切在"按键按下、还没抬起"的中间状态。
    /// </summary>
    void Pause();

    void Resume();

    void EmergencyStop();
}
