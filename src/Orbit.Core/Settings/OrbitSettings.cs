using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core.Usage;

namespace Orbit.Core.Settings;

/// <summary>User preferences, saved as JSON under %APPDATA%\YQ Software Solutions\Orbit.</summary>
public sealed class OrbitSettings
{
    public int FocusMinutes { get; set; } = 25;
    public int BreakMinutes { get; set; } = 5;
    public bool AutoCycle { get; set; }
    public bool KeepDisplayOn { get; set; }
    public string Highlight { get; set; } = "Peach";
    public bool OpenOnHover { get; set; }
    /// <summary>The see-through look. Orbit still looks solid when Windows or the PC rules it out.</summary>
    public bool LiquidGlass { get; set; }
    /// <summary>False while docked at the top centre as a notch.</summary>
    public bool Floating { get; set; }
    /// <summary>The pill's centre and top edge in physical pixels, which also says which display it's on.</summary>
    public int? PillX { get; set; }
    public int? PillY { get; set; }
    /// <summary>Off until the user asks Orbit to remember copies.</summary>
    public bool ClipboardHistory { get; set; }
    public bool LocalUsageHistory { get; set; }
    /// <summary>The user chose to check this provider, so refresh it when AI usage opens.</summary>
    public bool CheckClaude { get; set; }
    public bool CheckChatGPT { get; set; }
    public TokenRate OpenAIRate { get; set; } = TokenRate.Sol;
    public TokenRate AnthropicRate { get; set; } = TokenRate.Sonnet;
    public string WorldZones { get; set; } = "Europe/London|America/New_York|Asia/Tokyo";
    public bool TwentyFourHour { get; set; }
    /// <summary>Ask GitHub for a newer version once a day. Off until the user asks, like everything else that uses the network.</summary>
    public bool CheckForUpdates { get; set; }
    public bool InstallUpdatesOnQuit { get; set; }
    public List<string> Shelf { get; set; } = [];
    public List<DateTimeOffset> FocusHistory { get; set; } = [];
    /// <summary>A timed Awake session to resume after restart. Indefinite sessions are not resumed.</summary>
    public DateTimeOffset? AwakeUntil { get; set; }

    /// <summary>The first-run guide hasn't been finished or skipped. Settings saved by an earlier version leave this off.</summary>
    public bool ShowGuide { get; set; }

    [JsonIgnore] public string? Path { get; private set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>ORBIT_DATA_DIR keeps development runs away from real preferences.</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("ORBIT_DATA_DIR") is { Length: > 0 } dir && System.IO.Path.IsPathFullyQualified(dir)
            ? dir
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YQ Software Solutions", "Orbit"),
        "settings.json");

    public static OrbitSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        OrbitSettings settings;
        try
        {
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<OrbitSettings>(File.ReadAllText(path), Options) ?? new()
                : new() { ShowGuide = true };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            settings = new();
        }
        settings.Path = path;
        settings.Normalise();
        return settings;
    }

    public void Normalise()
    {
        FocusMinutes = Math.Clamp(FocusMinutes, 1, Timers.IntervalTimer.MaxFocusMinutes);
        BreakMinutes = Math.Clamp(BreakMinutes, 1, Timers.IntervalTimer.MaxBreakMinutes);
        if (FocusHistory.Count > 1000) FocusHistory = FocusHistory.TakeLast(1000).ToList();
        if (Shelf.Count > Orbit.Core.Shelf.ShelfList.MaxItems) Shelf = Shelf.Take(Orbit.Core.Shelf.ShelfList.MaxItems).ToList();
    }

    /// <summary>Writes atomically so a crash mid-save never leaves a truncated file.</summary>
    /// <param name="wait">Waits this many milliseconds between attempts. Tests replace it.</param>
    public void Save(Action<int>? wait = null)
    {
        var path = Path ?? DefaultPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        for (var attempt = 1; ; attempt++)
        {
            // Backup, sync and antivirus programs can hold the file for a moment.
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception e) when (attempt < 5 && e is IOException or UnauthorizedAccessException) { (wait ?? Thread.Sleep)(20 * attempt); }
        }
    }
}
