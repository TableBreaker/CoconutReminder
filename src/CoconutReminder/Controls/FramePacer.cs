namespace CoconutReminder.Controls;

// RenderingTime follows presentation, not dispatcher arrival jitter. Carry fractional
// frame time forward so that e.g. 144 Hz can average 60 updates without a second timer.
public sealed class FramePacer
{
    private const double TargetPeriod = 1.0 / 60;
    private const double ClockTolerance = 0.001; // WPF timestamps may be rounded to milliseconds.
    private TimeSpan? _lastSample;
    private TimeSpan _lastStep;
    private double _remainder;

    public void Reset() => _lastSample = null;

    public bool TryAdvance(TimeSpan renderingTime, out double dtSeconds)
    {
        dtSeconds = 0;
        if (_lastSample is not { } previous || renderingTime < previous)
        {
            _lastSample = _lastStep = renderingTime;
            _remainder = 0;
            return false;
        }

        double period = (renderingTime - previous).TotalSeconds;
        if (period <= BubblePhysicsEngine.MinStepDtSeconds) return false;
        _lastSample = renderingTime;
        _remainder += period;
        if (_remainder + ClockTolerance < TargetPeriod) return false;

        // On slow displays and after stalls, advance once and discard any backlog.
        _remainder = period > TargetPeriod + ClockTolerance
            ? 0
            : Math.Min(_remainder - TargetPeriod, TargetPeriod);
        dtSeconds = BubblePhysicsEngine.ClampDeltaTime((renderingTime - _lastStep).TotalSeconds);
        _lastStep = renderingTime;
        return true;
    }
}
