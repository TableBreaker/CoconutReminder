namespace CoconutReminder.Controls;

// Measure time between distinct WPF presentations, independent of the physics rate.
public sealed class FramePacer
{
    private TimeSpan? _lastSample;

    public void Reset() => _lastSample = null;

    public bool TryAdvance(TimeSpan renderingTime, out double dtSeconds)
    {
        dtSeconds = 0;
        if (_lastSample is not { } previous || renderingTime < previous)
        {
            _lastSample = renderingTime;
            return false;
        }

        dtSeconds = BubblePhysicsEngine.ClampDeltaTime((renderingTime - previous).TotalSeconds);
        if (dtSeconds == 0) return false;
        _lastSample = renderingTime;
        return true;
    }
}
