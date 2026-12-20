namespace Orbit.Core.Motion;

/// <summary>
/// One value moving to a target. A new target starts from wherever the value is now, so reversing never jumps.
/// Time starts at the first frame after a change, so slow layout before it doesn't skip the movement.
/// </summary>
public sealed class MotionTrack(double value)
{
    private double _from = value;
    private TimeSpan _duration;
    private MotionCurve _curve;
    private TimeSpan? _start;

    public double Value { get; private set; } = value;
    public double Target { get; private set; } = value;
    public bool Running { get; private set; }

    public void To(double target, TimeSpan duration, MotionCurve curve)
    {
        if (target == Target) return;
        if (duration <= TimeSpan.Zero || Value == target) { Jump(target); return; }
        (_from, Target, _duration, _curve, _start, Running) = (Value, target, duration, curve, null, true);
    }

    public void Jump(double target)
    {
        Value = Target = target;
        Running = false;
    }

    public void Finish() => Jump(Target);

    public void Advance(TimeSpan now)
    {
        if (!Running) return;
        _start ??= now;
        var elapsed = now - _start.Value;
        if (elapsed >= _duration) Finish();
        else Value = _from + (Target - _from) * _curve.At(elapsed / _duration);
    }
}
