namespace Orbit.Core.Motion;

/// <summary>A cubic timing curve from (0,0) to (1,1), given by its two control points.</summary>
public readonly record struct MotionCurve(double X1, double Y1, double X2, double Y2)
{
    public static readonly MotionCurve Open = new(0.18, 0.86, 0.25, 1);
    public static readonly MotionCurve EaseIn = new(0.42, 0, 1, 1);
    public static readonly MotionCurve EaseOut = new(0, 0, 0.58, 1);
    public static readonly MotionCurve EaseInOut = new(0.42, 0, 0.58, 1);

    /// <summary>How far along the movement is after a fraction of its time.</summary>
    public double At(double time)
    {
        if (!(time > 0)) return 0;
        if (time >= 1) return 1;
        // X rises steadily with the parameter, so halving always closes in on it.
        double low = 0, high = 1;
        for (var i = 0; i < 24; i++)
        {
            var middle = (low + high) / 2;
            if (Axis(X1, X2, middle) < time) low = middle; else high = middle;
        }
        return Axis(Y1, Y2, (low + high) / 2);
    }

    private static double Axis(double a, double b, double s)
    {
        var rest = 1 - s;
        return 3 * rest * rest * s * a + 3 * rest * s * s * b + s * s * s;
    }
}
