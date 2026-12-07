namespace MuAuto.Models;

public class PlaybackOptions
{
    public int LoopCount { get; set; } = 10;
    public int IntervalMs { get; set; } = 1000;
    public double SpeedRate { get; set; } = 1.0;
    public bool RandomInterval { get; set; } = false;
    public int RandomIntervalMinMs { get; set; } = 800;
    public int RandomIntervalMaxMs { get; set; } = 1500;

    public bool HumanMouseEnabled { get; set; } = true;
    public bool ShowTrajectoryOverlay { get; set; } = true;
    public string TrajectoryType { get; set; } = "Bezier";
    public double Randomness { get; set; } = 0.25;
    public double ControlPointOffset { get; set; } = 80;
    public double SpeedRandomness { get; set; } = 0.15;
    public bool EndpointJitter { get; set; } = true;
    public int EndpointJitterRadius { get; set; } = 3;

    public bool RandomDelayEnabled { get; set; } = false;
    public int RandomDelayMinMs { get; set; } = 50;
    public int RandomDelayMaxMs { get; set; } = 150;

    public static PlaybackOptions FromConfig(AppConfig config) => new()
    {
        LoopCount = config.Loop.Count,
        IntervalMs = config.Loop.IntervalMs,
        SpeedRate = config.Loop.SpeedRate <= 0.05 ? 1.0 : config.Loop.SpeedRate,
        RandomInterval = config.Loop.RandomInterval,
        RandomIntervalMinMs = config.Loop.RandomIntervalMinMs,
        RandomIntervalMaxMs = config.Loop.RandomIntervalMaxMs,

        HumanMouseEnabled = config.HumanMouse.Enabled,
        ShowTrajectoryOverlay = config.HumanMouse.ShowOverlay,
        TrajectoryType = config.HumanMouse.Trajectory,
        Randomness = config.HumanMouse.Randomness,
        ControlPointOffset = config.HumanMouse.ControlPointOffset,
        SpeedRandomness = config.HumanMouse.SpeedRandomness,
        EndpointJitter = config.HumanMouse.EndpointJitter,
        EndpointJitterRadius = config.HumanMouse.EndpointJitterRadius,

        RandomDelayEnabled = config.RandomDelay.Enabled,
        RandomDelayMinMs = config.RandomDelay.MinMs,
        RandomDelayMaxMs = config.RandomDelay.MaxMs
    };
}
