using Orbit.Core.Awake;
using static Orbit.Windows.Platform.NativeMethods;

namespace Orbit.Windows.Platform;

/// <summary>
/// Keeps the PC (and optionally the display) awake with a named power request.
/// Windows releases the request automatically if Orbit exits or crashes.
/// </summary>
public sealed class AwakeService : IDisposable
{
    private IntPtr _request = IntPtr.Zero;
    private bool _display;

    public AwakeSession? Session { get; private set; }
    public string? Error { get; private set; }
    public event Action? Changed;

    public bool Start(DurationChoice choice, bool keepDisplayOn)
    {
        Stop(notify: false);
        var session = AwakeSession.Start(choice, keepDisplayOn, DateTimeOffset.Now);
        if (session is null) { Error = "Choose a duration between 1 minute and 99 hours."; Changed?.Invoke(); return false; }
        return Hold(session);
    }

    /// <summary>Restores a timed session saved before a restart, if it hasn't ended.</summary>
    public bool Resume(DateTimeOffset until, bool keepDisplayOn)
    {
        var now = DateTimeOffset.Now;
        if (until <= now) return false;
        return Hold(new AwakeSession(now, until, keepDisplayOn));
    }

    private bool Hold(AwakeSession session)
    {
        var context = new ReasonContext
        {
            Version = POWER_REQUEST_CONTEXT_VERSION,
            Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
            SimpleReasonString = "Orbit Awake is keeping this PC awake",
        };
        var handle = PowerCreateRequest(ref context);
        if (handle == IntPtr.Zero || handle == InvalidHandle)
        {
            Error = "Windows didn’t accept the request to stay awake.";
            Changed?.Invoke();
            return false;
        }
        if (!PowerSetRequest(handle, PowerRequestType.SystemRequired) ||
            (session.KeepDisplayOn && !PowerSetRequest(handle, PowerRequestType.DisplayRequired)))
        {
            PowerClearRequest(handle, PowerRequestType.SystemRequired);
            CloseHandle(handle);
            Error = "Windows didn’t accept the request to stay awake.";
            Changed?.Invoke();
            return false;
        }
        _request = handle;
        _display = session.KeepDisplayOn;
        Session = session;
        Error = null;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Turns the display request on or off without restarting the session.</summary>
    public void SetKeepDisplayOn(bool on)
    {
        if (Session is null || _request == IntPtr.Zero || on == _display) return;
        var ok = on ? PowerSetRequest(_request, PowerRequestType.DisplayRequired)
                    : PowerClearRequest(_request, PowerRequestType.DisplayRequired);
        if (!ok) return;
        _display = on;
        Session = Session with { KeepDisplayOn = on };
        Changed?.Invoke();
    }

    /// <summary>Ends a timed session once its time is up. Call once a second.</summary>
    public void Tick()
    {
        if (Session?.Expired(DateTimeOffset.Now) == true) Stop();
    }

    public void Stop() => Stop(notify: true);

    private void Stop(bool notify)
    {
        if (_request != IntPtr.Zero)
        {
            PowerClearRequest(_request, PowerRequestType.SystemRequired);
            if (_display) PowerClearRequest(_request, PowerRequestType.DisplayRequired);
            CloseHandle(_request);
            _request = IntPtr.Zero;
        }
        _display = false;
        var wasActive = Session is not null;
        Session = null;
        if (notify && wasActive) Changed?.Invoke();
    }

    public void Dispose() => Stop(notify: false);
}
