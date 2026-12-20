using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Orbit.Core.Motion;

namespace Orbit.Windows;

/// <summary>
/// Small feedback such as hover fills and switches. Templates set these from a trigger.
/// Nothing is left running afterwards, and changes are immediate when Windows' "Animation effects" setting is off.
/// </summary>
internal static class Motion
{
    private const double SwitchTravel = 16;

    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>Fades in an element that rests at no opacity.</summary>
    public static readonly DependencyProperty ShownProperty = Fade("Shown", opacity: 1, rest: 0);
    public static bool GetShown(DependencyObject target) => (bool)target.GetValue(ShownProperty);
    public static void SetShown(DependencyObject target, bool value) => target.SetValue(ShownProperty, value);

    /// <summary>Fades out an element that rests at full opacity.</summary>
    public static readonly DependencyProperty HiddenProperty = Fade("Hidden", opacity: 0, rest: 1);
    public static bool GetHidden(DependencyObject target) => (bool)target.GetValue(HiddenProperty);
    public static void SetHidden(DependencyObject target, bool value) => target.SetValue(HiddenProperty, value);

    // Two properties that are both false at rest, because WPF reports no change when a trigger's first value is the default.
    private static DependencyProperty Fade(string name, double opacity, double rest) =>
        DependencyProperty.RegisterAttached(name, typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
            Run((UIElement)d, (UIElement)d, UIElement.OpacityProperty, (bool)e.NewValue ? opacity : rest, GetTime(d))));

    /// <summary>Slides a switch's knob to its "on" side.</summary>
    public static readonly DependencyProperty MovedProperty = DependencyProperty.RegisterAttached("Moved", typeof(bool), typeof(Motion),
        new PropertyMetadata(false, (d, e) =>
        {
            var element = (UIElement)d;
            // A transform declared in a template can be shared and frozen.
            if (element.RenderTransform is not TranslateTransform { IsFrozen: false } slide) element.RenderTransform = slide = new TranslateTransform();
            Run(element, slide, TranslateTransform.XProperty, (bool)e.NewValue ? SwitchTravel : 0, GetTime(d));
        }));
    public static bool GetMoved(DependencyObject target) => (bool)target.GetValue(MovedProperty);
    public static void SetMoved(DependencyObject target, bool value) => target.SetValue(MovedProperty, value);

    /// <summary>Milliseconds.</summary>
    public static readonly DependencyProperty TimeProperty = DependencyProperty.RegisterAttached("Time", typeof(double), typeof(Motion),
        new PropertyMetadata(IslandMotion.ShortTime.TotalMilliseconds));
    public static double GetTime(DependencyObject target) => (double)target.GetValue(TimeProperty);
    public static void SetTime(DependencyObject target, double value) => target.SetValue(TimeProperty, value);

    /// <param name="seen">The element on screen. While it's hidden there is nothing to animate.</param>
    public static void Run<T>(UIElement seen, T target, DependencyProperty property, double to, double milliseconds)
        where T : DependencyObject, IAnimatable
    {
        if (!Enabled || !seen.IsVisible)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = Ease };
        target.BeginAnimation(property, animation);
    }

    private static readonly IEasingFunction Ease = new CurveEase(MotionCurve.EaseOut);

    private sealed class CurveEase(MotionCurve curve) : IEasingFunction
    {
        public double Ease(double time) => curve.At(time);
    }
}
