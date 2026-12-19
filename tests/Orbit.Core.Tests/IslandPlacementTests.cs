using Orbit.Core;

namespace Orbit.Core.Tests;

public class IslandPlacementTests
{
    private static readonly ScreenArea Main = new(0, 0, 1920, 1040);
    private static readonly ScreenArea LeftDisplay = new(-1280, 100, 0, 1084);

    [Theory]
    [InlineData(960, 0, 1, true)]
    [InlineData(1040, 18, 1, true)]
    [InlineData(960, 19, 1, false)]
    [InlineData(1060, 0, 1, false)]
    [InlineData(960, 30, 2, true)]
    public void DocksOnlyNearTheTopCentre(int x, int y, double scale, bool docks) =>
        Assert.Equal(docks, IslandPlacement.Docks(x, y, Main, scale));

    [Fact]
    public void DocksOnTheDisplayItWasDroppedOn()
    {
        Assert.True(IslandPlacement.Docks(-640, 105, LeftDisplay, 1));
        Assert.Equal((-735, 100), IslandPlacement.Docked(190, LeftDisplay));
    }

    [Fact]
    public void OpensUpOnlyWhenThereIsMoreRoomAbove()
    {
        Assert.False(IslandPlacement.OpensUp(300, 32, 480, Main));
        Assert.True(IslandPlacement.OpensUp(900, 32, 480, Main));
        Assert.False(IslandPlacement.OpensUp(100, 32, 480, new ScreenArea(0, 0, 800, 400)));
    }

    [Fact]
    public void PanelStaysOnTheDisplayAndThePillReturnsToItsPlace()
    {
        Assert.Equal((1360, 452), IslandPlacement.Floating(1900, 900, 560, 480, 32, true, Main));
        Assert.Equal((-1280, 100), IslandPlacement.Floating(-1500, -50, 560, 480, 32, false, LeftDisplay));
        Assert.Equal((1005, 900), IslandPlacement.Floating(1100, 900, 190, 32, 32, true, Main));
    }
}
