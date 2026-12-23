namespace Orbit.Core.Devices;

/// <summary>
/// Reads something from Windows again and again while a page is open, away from the page's own thread. Only one read or change
/// runs at a time, so a driver that hangs holds up one background thread and never the page.
/// Everything here is called on the page's thread except <paramref name="read"/> and the changes.
/// </summary>
/// <param name="post">Runs something on the page's thread.</param>
/// <param name="now">Milliseconds that only go up.</param>
/// <param name="run">Runs something in the background.</param>
public sealed class LiveFeed<T>(Func<T> read, TimeSpan interval, Action<Action> post, Func<long>? now = null, Action<Action>? run = null) where T : class
{
    /// <summary>How long to wait before saying Windows is slow, and before giving up on a change that hasn't begun.</summary>
    public const int PatienceMs = 5000;

    private readonly Func<long> _now = now ?? (() => Environment.TickCount64);
    private readonly Action<Action> _run = run ?? (work => Task.Run(work));
    private readonly List<Change> _waiting = [];
    private long? _busySince;
    private long _lastStart;
    private bool _open, _again;

    private sealed record Change(string Key, Action Make, string Failed, long Asked);

    /// <summary>The last good reading. It stays when a later one fails.</summary>
    public T? Latest { get; private set; }

    /// <summary>The last read didn't work.</summary>
    public bool Failed { get; private set; }

    /// <summary>Why the last change didn't happen, or empty.</summary>
    public string Problem { get; private set; } = "";

    public bool Slow => _busySince is { } since && _now() - since >= PatienceMs;

    /// <summary>A newer change is on its way, so <see cref="Latest"/> is already out of date.</summary>
    public bool Changing => _waiting.Count > 0;

    /// <summary>Raised while open, after each read and when <see cref="Slow"/> may have changed.</summary>
    public event Action? Changed;

    public void Start()
    {
        _open = true;
        Problem = "";
        Next(readNow: true);
    }

    /// <summary>Stops reading. A change the user already made still goes through.</summary>
    public void Stop() => _open = _again = false;

    /// <summary>Call about once a second while the page can be seen. Reads when it's time to.</summary>
    public void Tick()
    {
        if (!_open) return;
        if (_busySince is not null) { if (Slow) Changed?.Invoke(); }
        // Ticks don't come at exact times, so one that is a little early counts.
        else if (_now() - _lastStart >= interval.TotalMilliseconds - 200) Next(readNow: true);
    }

    /// <summary>Makes a change, then reads again. A newer change with the same key replaces one still waiting, as when a slider is dragged.</summary>
    /// <param name="failed">What to tell the user if it doesn't work.</param>
    public void Do(string key, Action make, string failed)
    {
        _waiting.RemoveAll(c => c.Key == key);
        _waiting.Add(new Change(key, make, failed, _now()));
        Next(readNow: true);
    }

    private void Next(bool readNow)
    {
        if (_busySince is not null)
        {
            _again |= readNow;
            return;
        }
        var started = _now();
        // Unmuting a microphone long after it was asked for would be a nasty surprise.
        var late = _waiting.RemoveAll(c => started - c.Asked >= PatienceMs) > 0;
        Change[] changes = [.. _waiting];
        _waiting.Clear();
        _again = false;
        var reading = _open && readNow;
        if (!reading && changes.Length == 0) return;
        _busySince = _lastStart = started;
        _run(() =>
        {
            string? problem = null;
            foreach (var change in changes)
            {
                if (!Try(change.Make)) problem = change.Failed;
            }
            T? result = null;
            var worked = !reading || Try(() => result = read());
            post(() => Finish(result, reading, worked, late ? "Windows took too long to answer, so that wasn’t changed." : problem, late || changes.Length > 0));
        });
    }

    /// <summary>Drivers and Windows' own services fail in every way there is. None of them may end Orbit, and their messages can name devices, so they aren't logged.</summary>
    private static bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception) { return false; }
    }

    private void Finish(T? result, bool read, bool worked, string? problem, bool changed)
    {
        _busySince = null;
        if (changed) Problem = problem ?? "";
        if (read)
        {
            Failed = !worked;
            Latest = result ?? Latest;
        }
        if (_waiting.Count > 0 || _again) Next(readNow: true);
        if (_open) Changed?.Invoke();
    }
}
