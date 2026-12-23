using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Orbit.Core.Tools;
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
    /// <summary>The order of the tab bar and of My tools. Null until the user edits them, so defaults can still improve.</summary>
    public List<string>? Tabs { get; set; }
    public List<string>? FavouriteTools { get; set; }
    public List<string> LauncherApps { get; set; } = [];
    public List<Snippet> Snippets { get; set; } = [];
    /// <summary>Where Capture saves. Null means Pictures.</summary>
    public string? CaptureFolder { get; set; }
    public double PrompterSpeed { get; set; } = PrompterScroll.DefaultSpeed;
    /// <summary>Null when the stopwatch is at zero.</summary>
    public LapTimerState? Stopwatch { get; set; }

    /// <summary>The first-run guide hasn't been finished or skipped. Settings saved by an earlier version leave this off.</summary>
    public bool ShowGuide { get; set; }

    [JsonIgnore] public string? Path { get; private set; }

    /// <summary>Set when part of the file couldn't be used, so the first save keeps a copy of it.</summary>
    private bool _damaged;

    /// <summary>The file was there but couldn't be opened, so these are defaults and are never saved over it.</summary>
    [JsonIgnore] public bool Unread { get; private set; }

    /// <summary>Above the largest file Orbit writes, which is about 5 MB with every snippet full of emoji.</summary>
    private const long MaxBytes = 8 * 1024 * 1024;
    private const int MaxDamagedCopies = 5;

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

    /// <param name="wait">Waits this many milliseconds between attempts. Tests replace it.</param>
    public static OrbitSettings Load(string? path = null, Action<int>? wait = null)
    {
        path ??= DefaultPath;
        OrbitSettings? settings = null;
        var (damaged, unread) = (false, false);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    settings = new() { ShowGuide = true }; // Only someone new has no file at all.
                    break;
                }
                if (file.Length > MaxBytes) damaged = true;
                else settings = Parse(File.ReadAllText(path), out damaged);
                break;
            }
            catch (Exception e) when (IsBadJson(e) || e is ArgumentException)
            {
                damaged = true;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Backup, sync and antivirus programs can hold the file for a moment.
                if (attempt < 9) { (wait ?? Thread.Sleep)(25 * attempt); continue; }
                unread = true;
                break;
            }
        }
        settings ??= new();
        settings._damaged = damaged;
        settings.Unread = unread;
        settings.Path = path;
        settings.Normalise();
        return settings;
    }

    /// <summary>System.Text.Json reports half of a character pair, such as "\uD800", as an invalid operation.</summary>
    private static bool IsBadJson(Exception e) => e is JsonException or InvalidOperationException;

    /// <summary>One bad value shouldn't cost the user everything else, so this keeps each setting that still reads.</summary>
    private static OrbitSettings? Parse(string json, out bool damaged)
    {
        damaged = false;
        try { return JsonSerializer.Deserialize<OrbitSettings>(json, Options); }
        catch (Exception e) when (IsBadJson(e)) { damaged = true; }
        if (JsonNode.Parse(json) is not JsonObject all) return null;
        foreach (var (name, value) in all.ToList())
        {
            if (Reads(name, value)) continue;
            all.Remove(name);
            if (value is not JsonArray list) continue;
            // A list keeps the entries that still read. No list that Orbit saves has more than 1,000.
            var kept = list.Take(1000).Where(entry => Reads(name, new JsonArray(entry?.DeepClone()))).Select(entry => entry?.DeepClone());
            all[name] = new JsonArray([.. kept]);
        }
        return all.Deserialize<OrbitSettings>(Options);

        static bool Reads(string name, JsonNode? value)
        {
            try { new JsonObject { [name] = value?.DeepClone() }.Deserialize<OrbitSettings>(Options); return true; }
            catch (Exception e) when (IsBadJson(e)) { return false; }
        }
    }

    public void Normalise()
    {
        // A hand-edited file can hold null where a value belongs.
        Highlight ??= "Peach";
        WorldZones ??= "";
        FocusHistory ??= [];
        Shelf = (Shelf ?? []).Where(p => p is not null).ToList();
        var (apps, snippets) = (LauncherApps ?? [], Snippets ?? []);
        LauncherApps = [.. new LauncherList(apps).Items];
        Snippets = [.. new SnippetList(snippets).Items];
        _damaged |= LauncherApps.Count < apps.Count || Snippets.Count < snippets.Count;
        PrompterSpeed = new PrompterScroll(PrompterSpeed).Speed;
        FocusMinutes = Math.Clamp(FocusMinutes, 1, Timers.IntervalTimer.MaxFocusMinutes);
        BreakMinutes = Math.Clamp(BreakMinutes, 1, Timers.IntervalTimer.MaxBreakMinutes);
        if (FocusHistory.Count > 1000) FocusHistory = FocusHistory.TakeLast(1000).ToList();
        if (Shelf.Count > Orbit.Core.Shelf.ShelfList.MaxItems) Shelf = Shelf.Take(Orbit.Core.Shelf.ShelfList.MaxItems).ToList();
    }

    /// <summary>Writes atomically so a crash mid-save never leaves a truncated file.</summary>
    /// <param name="wait">Waits this many milliseconds between attempts. Tests replace it.</param>
    public void Save(Action<int>? wait = null)
    {
        if (Unread) return;
        var path = Path ?? DefaultPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        if (_damaged && File.Exists(path)) KeepDamaged(path);
        _damaged = false;
        for (var attempt = 1; ; attempt++)
        {
            // Backup, sync and antivirus programs can hold the file for a moment.
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception e) when (attempt < 5 && e is IOException or UnauthorizedAccessException) { (wait ?? Thread.Sleep)(20 * attempt); }
        }
    }

    /// <summary>Moves the damaged file aside. Earlier ones stay, since the first is the likeliest to hold everything.</summary>
    private static void KeepDamaged(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(path)!;
        var copies = Enumerable.Range(1, MaxDamagedCopies)
            .Select(n => System.IO.Path.Combine(folder, n == 1 ? "settings.damaged.json" : $"settings.damaged-{n}.json")).ToList();
        var copy = copies.Find(c => !System.IO.Path.Exists(c)) ?? copies[^1];
        if (File.Exists(copy)) File.SetAttributes(copy, FileAttributes.Normal);
        File.Move(path, copy, overwrite: true);
    }
}
