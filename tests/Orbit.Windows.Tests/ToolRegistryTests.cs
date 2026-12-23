using Orbit.Core.Tools;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Tests;

public class ToolRegistryTests
{
    [Fact]
    public void EveryDefaultIsATool()
    {
        Assert.All(OrderedIds.DefaultFavourites, id => Assert.Contains(id, ToolRegistry.ToolIds));
        Assert.Contains("notes", OrderedIds.DefaultFavourites);
    }

    [Theory]
    [InlineData("notes", "Quick notes")]
    [InlineData("prompter", "Prompter")]
    [InlineData("stopwatch", "Stopwatch")]
    [InlineData("app-volume", "App volume")]
    [InlineData("audio-mic", "Audio & mic")]
    [InlineData("system-stats", "System stats")]
    [InlineData("devices", "Devices")]
    public void SavedIdsKeepTheirMeaning(string id, string name) => Assert.Equal(name, ToolRegistry.Tool(id).Name);

    [Fact]
    public void UptimeOnlyMovesForward()
    {
        var first = UptimeClock.Now();
        var second = UptimeClock.Now();
        Assert.True(second.Uptime >= first.Uptime);
        Assert.Equal(first.Boot, second.Boot);
        Assert.NotEqual(0, first.Boot);
    }
}
