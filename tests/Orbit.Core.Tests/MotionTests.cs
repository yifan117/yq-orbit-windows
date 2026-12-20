using Orbit.Core;
using Orbit.Core.Motion;

namespace Orbit.Core.Tests;

public class MotionTests
{
    private static TimeSpan Ms(double value) => TimeSpan.FromMilliseconds(value);

    [Fact]
    public void CurvesStartEndAndNeverGoBackwards()
    {
        foreach (var curve in new[] { MotionCurve.Open, MotionCurve.EaseIn, MotionCurve.EaseOut, MotionCurve.EaseInOut })
        {
            Assert.Equal(0, curve.At(0));
            Assert.Equal(0, curve.At(double.NaN));
            Assert.Equal(1, curve.At(1));
            var last = 0.0;
            for (var t = 0.0; t <= 1; t += 0.01)
            {
                Assert.InRange(curve.At(t), last - 1e-6, 1);
                last = curve.At(t);
            }
        }
        Assert.Equal(0.5, MotionCurve.EaseInOut.At(0.5), 4);
        Assert.True(MotionCurve.Open.At(0.25) > 0.7); // Most of the opening happens at once.
    }

    [Fact]
    public void OpeningTakesTheMacTimeFromTheFirstFrame()
    {
        var motion = new IslandMotion();
        motion.Open();
        Assert.True(motion.Mounted);
        Assert.True(motion.Advance(Ms(5000)));
        Assert.Equal(0, motion.Shape.Value);
        Assert.True(motion.Advance(Ms(5159)));
        Assert.Equal(1, motion.Panel.Value);
        Assert.False(motion.Advance(Ms(5160)));
        Assert.Equal((1, 0), (motion.Shape.Value, motion.Pill.Value));
    }

    [Fact]
    public void ReopeningDuringACloseCarriesOnAndStaysMounted()
    {
        var motion = Opened();
        motion.Close();
        motion.Advance(Ms(1000));
        motion.Advance(Ms(1055));
        var shape = motion.Shape.Value;
        Assert.InRange(shape, 0.1, 0.9);
        motion.Open();
        motion.Advance(Ms(1060));
        Assert.Equal(shape, motion.Shape.Value);
        for (var t = 1060; t <= 1300; t += 5) { motion.Advance(Ms(t)); Assert.True(motion.Mounted); }
        Assert.False(motion.Running);
        Assert.Equal((1, 1), (motion.Shape.Value, motion.Panel.Value));
    }

    [Fact]
    public void ClosingAlwaysEndsUnmounted()
    {
        var motion = Opened();
        motion.Close();
        motion.Advance(Ms(0));
        Assert.True(motion.Mounted);
        motion.Advance(Ms(110));
        Assert.False(motion.Mounted);

        // Opened and closed before a single frame.
        motion.Open();
        motion.Close();
        Assert.False(motion.Mounted);
        Assert.Equal((0, 0, 1), (motion.Shape.Target, motion.Panel.Target, motion.Pill.Target));

        // No frames arrive, such as when the display is off.
        motion = Opened();
        motion.Close();
        motion.Finish();
        Assert.False(motion.Mounted || motion.Running);
    }

    [Fact]
    public void RandomTogglingNeverLeavesAnythingBehind()
    {
        var random = new Random(7);
        var motion = new IslandMotion();
        var now = 0.0;
        for (var i = 0; i < 5000; i++)
        {
            switch (random.Next(5))
            {
                case 0: motion.Open(); break;
                case 1: motion.Close(); break;
                case 2: motion.ChangePage(random.Next(2) == 0); break;
                case 3: motion.SetDocked(random.Next(2) == 0); break;
            }
            motion.Advance(Ms(now += random.Next(40)));
            Assert.True(motion.Mounted || !motion.IsOpen);
            Assert.InRange(motion.Shape.Value, 0, 1);
        }
        motion.Close();
        motion.Advance(Ms(now));
        Assert.False(motion.Advance(Ms(now + 200)));
        Assert.False(motion.Mounted);
        Assert.Equal((0, 0, 1, 1, 0, 1, 1), (motion.Shape.Value, motion.Panel.Value, motion.Pill.Value, motion.Page.Value,
            motion.Leaving.Value, motion.Height.Value, motion.Glide.Value));
    }

    [Fact]
    public void ChangesAreImmediateWithAnimationsOff()
    {
        var motion = new IslandMotion { Animated = false };
        motion.Open();
        motion.ChangePage(true);
        motion.SetDocked(false);
        Assert.False(motion.Running);
        Assert.Equal((1, 1, 1, 0), (motion.Shape.Value, motion.Page.Value, motion.Glide.Value, motion.Dock.Value));
        motion.Close();
        Assert.False(motion.Mounted);
    }

    [Fact]
    public void TurningAnimationsOffPartWayStillFinishes()
    {
        var motion = Opened();
        motion.Close();
        motion.Advance(Ms(0));
        motion.Advance(Ms(50));
        motion.Animated = false;
        motion.Open();
        Assert.False(motion.Running);
        Assert.Equal(1, motion.Shape.Value);
    }

    [Fact]
    public void OutlineStartsAsThePillAndEndsAsThePanel()
    {
        var pill = IslandShape.Pill(370, 448, 190, 32, 0);
        var panel = IslandShape.Panel(560, 480, 0);
        Assert.Equal(pill, IslandShape.Between(pill, panel, 0));
        Assert.Equal(panel, IslandShape.Between(pill, panel, 1));
        Assert.Equal(0, IslandShape.Pill(0, 0, 190, 32, 1).TopRadius);
        Assert.Equal(0, IslandShape.Panel(560, 480, 1).TopRadius);
    }

    private static IslandMotion Opened()
    {
        var motion = new IslandMotion { Animated = false };
        motion.Open();
        motion.Animated = true;
        return motion;
    }
}

public class GlassPolicyTests
{
    private static readonly GlassConditions Good = new(true, false, false, true, false, true);

    [Fact]
    public void GlassNeedsEveryCondition()
    {
        Assert.Equal(GlassBlock.None, GlassPolicy.Check(Good));
        Assert.Equal(GlassBlock.Unsupported, GlassPolicy.Check(Good with { Supported = false, HighContrast = true }));
        Assert.Equal(GlassBlock.HighContrast, GlassPolicy.Check(Good with { HighContrast = true }));
        Assert.Equal(GlassBlock.RemoteSession, GlassPolicy.Check(Good with { RemoteSession = true }));
        Assert.Equal(GlassBlock.SoftwareRendering, GlassPolicy.Check(Good with { HardwareRendering = false }));
        Assert.Equal(GlassBlock.EnergySaver, GlassPolicy.Check(Good with { EnergySaver = true }));
        Assert.Equal(GlassBlock.TransparencyOff, GlassPolicy.Check(Good with { TransparencyEffects = false }));
        Assert.Equal(GlassBlock.Unsupported, GlassPolicy.Check(default));
        foreach (var block in Enum.GetValues<GlassBlock>()) Assert.Equal(block == GlassBlock.None, GlassPolicy.Explain(block).Length == 0);
    }

    /// <summary>Uses the colours in Theme.xaml over the brightest thing that can be behind the glass.</summary>
    [Theory]
    [InlineData("secondary text", 0xB3B3B8, 0xFFFFFF, 0)]
    [InlineData("secondary text on a card", 0xB3B3B8, 0xFFFFFF, 0x17)]
    [InlineData("text on a hovered card", 0xF2F2F4, 0xFFFFFF, 0x2B)]
    [InlineData("accent", 0xFFB57D, 0xFFFFFF, 0)]
    [InlineData("selected chip", 0xFFB57D, 0xFFB57D, 0x2E)]
    [InlineData("selected lilac chip", 0xC9B3FF, 0xC9B3FF, 0x2E)]
    [InlineData("selected mint chip", 0x7AEBC2, 0x7AEBC2, 0x2E)]
    [InlineData("selected blue chip", 0x82C7FF, 0x82C7FF, 0x2E)]
    [InlineData("error", 0xFF8A80, 0xFFFFFF, 0)]
    public void TextIsReadableOverAWhiteWindow(string what, int text, int layer, int layerAlpha)
    {
        var tint = Over(0x060609, GlassPolicy.TintAlpha, [255, 255, 255]);
        var ratio = (Luminance(Channels(text)) + 0.05) / (Luminance(Over(layer, layerAlpha, tint)) + 0.05);
        Assert.True(ratio >= 4.5, $"{what}: {ratio:0.00}");
    }

    private static double[] Channels(int colour) => [colour >> 16 & 255, colour >> 8 & 255, colour & 255];
    private static double[] Over(int colour, int alpha, double[] under) =>
        Channels(colour).Select((c, i) => IslandShape.Mix(under[i], c, alpha / 255.0)).ToArray();
    private static double Luminance(double[] c)
    {
        var l = c.Select(v => v / 255).Select(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * l[0] + 0.7152 * l[1] + 0.0722 * l[2];
    }
}
