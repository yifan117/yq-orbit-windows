namespace Orbit.Core.Motion;

/// <summary>The island's outline inside its window.</summary>
public readonly record struct IslandShape(double Left, double Top, double Width, double Height, double TopRadius, double BottomRadius)
{
    public const double PillHeight = 32;

    /// <summary>Square against the top edge when docked (1), rounded all the way round when floating (0).</summary>
    public static IslandShape Pill(double left, double top, double width, double height, double dock) =>
        new(left, top, width, height, Mix(PillHeight / 2, 0, dock), Mix(PillHeight / 2, 14, dock));

    public static IslandShape Panel(double width, double height, double dock) => new(0, 0, width, height, Mix(24, 0, dock), 24);

    public static IslandShape Between(IslandShape pill, IslandShape panel, double open) => new(
        Mix(pill.Left, panel.Left, open), Mix(pill.Top, panel.Top, open),
        Mix(pill.Width, panel.Width, open), Mix(pill.Height, panel.Height, open),
        Mix(pill.TopRadius, panel.TopRadius, open), Mix(pill.BottomRadius, panel.BottomRadius, open));

    public static double Mix(double from, double to, double amount) => from + (to - from) * amount;
}
