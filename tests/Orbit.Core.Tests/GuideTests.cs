using Orbit.Core.Settings;

namespace Orbit.Core.Tests;

public sealed class GuideTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("orbit-guide").FullName;
    private string Saved => Path.Combine(_folder, "settings.json");
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void A_new_user_sees_the_guide_until_it_is_done()
    {
        var settings = OrbitSettings.Load(Saved);
        Assert.True(settings.ShowGuide);
        settings.Save();
        Assert.True(OrbitSettings.Load(Saved).ShowGuide);

        settings.ShowGuide = false;
        settings.Save();
        Assert.False(OrbitSettings.Load(Saved).ShowGuide);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "FocusMinutes": 37, "ClipboardHistory": true }""")]
    [InlineData("null")]
    [InlineData("""{ "FocusMinutes": """)]
    [InlineData("")]
    public void Anyone_with_a_settings_file_does_not(string saved)
    {
        File.WriteAllText(Saved, saved);
        Assert.False(OrbitSettings.Load(Saved).ShowGuide);
    }

    [Fact]
    public void Nor_does_someone_whose_settings_are_locked()
    {
        File.WriteAllText(Saved, "{}");
        using var held = new FileStream(Saved, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.False(OrbitSettings.Load(Saved, _ => { }).ShowGuide);
    }

    [Fact]
    public void A_damaged_file_still_remembers_a_guide_left_partway()
    {
        File.WriteAllText(Saved, """{ "ShowGuide": true, "FocusMinutes": "x" }""");
        Assert.True(OrbitSettings.Load(Saved).ShowGuide);
    }

    [Fact]
    public void Private_features_start_off()
    {
        var settings = OrbitSettings.Load(Saved);
        Assert.False(settings.ClipboardHistory || settings.CheckChatGPT || settings.CheckClaude || settings.LocalUsageHistory);
    }
}
