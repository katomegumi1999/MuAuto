namespace MuAuto.Mouse;

public class MouseTrajectoryOptions
{
    public double Randomness { get; set; } = 0.25;
    public double ControlPointOffset { get; set; } = 80;
    public double SpeedRandomness { get; set; } = 0.15;
    public bool EndpointJitter { get; set; } = true;
    public int EndpointJitterRadius { get; set; } = 3;
}
