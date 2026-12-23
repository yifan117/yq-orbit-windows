using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Orbit.Core.Clipboard;

namespace Orbit.Windows.Platform;

/// <summary>Records text copies into <see cref="ClipboardHistory"/> using the system clipboard listener.</summary>
public sealed class ClipboardWatcher : IDisposable
{
    // Formats that password managers and other apps set to opt out of clipboard history.
    private static readonly string[] Sensitive =
    [
        "ExcludeClipboardContentFromMonitorProcessing",
        "Clipboard Viewer Ignore",
    ];

    /// <summary>Marks Orbit's own copies. It travels with the data, so it holds however many updates Windows sends.</summary>
    private const string OwnCopy = "YQSoftwareSolutions.Orbit.OwnCopy";

    private readonly ClipboardHistory _history;
    private HwndSource? _source;

    public ClipboardWatcher(ClipboardHistory history) => _history = history;

    public bool Enabled { get; private set; }

    public void Attach(HwndSource source)
    {
        _source = source;
        source.AddHook(Hook);
    }

    public void SetEnabled(bool enabled)
    {
        if (_source is null || enabled == Enabled) return;
        Enabled = enabled
            ? NativeMethods.AddClipboardFormatListener(_source.Handle)
            : !NativeMethods.RemoveClipboardFormatListener(_source.Handle) && Enabled;
    }

    /// <summary>Copies text without recording it in Orbit's clipboard history.</summary>
    /// <returns>False when another app kept the clipboard busy.</returns>
    public bool Copy(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        return Copy(data);
    }

    /// <summary>Copies a picture, with a PNG for apps that prefer one.</summary>
    /// <returns>False when another app kept the clipboard busy.</returns>
    public bool Copy(System.Windows.Media.Imaging.BitmapSource picture, byte[] png)
    {
        var data = new DataObject();
        data.SetImage(picture);
        data.SetData("PNG", new System.IO.MemoryStream(png));
        return Copy(data);
    }

    private static bool Copy(DataObject data)
    {
        data.SetData(OwnCopy, new System.IO.MemoryStream([1]));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { Clipboard.SetDataObject(data, copy: true); return true; }
            catch (COMException) { Thread.Sleep(30); }
        }
        return false;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_CLIPBOARDUPDATE || !Enabled) return IntPtr.Zero;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || !data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(OwnCopy)) return IntPtr.Zero;
            var sensitive = Sensitive.Any(data.GetDataPresent) || HistoryDisallowed(data);
            _history.Record(data.GetData(DataFormats.UnicodeText) as string, DateTimeOffset.Now, sensitive);
        }
        catch (COMException) { /* Another app holds the clipboard; skip this copy. */ }
        catch (OutOfMemoryException) { }
        return IntPtr.Zero;
    }

    /// <summary>"CanIncludeInClipboardHistory" set to 0 asks clipboard history to skip the copy.</summary>
    private static bool HistoryDisallowed(IDataObject data)
    {
        const string format = "CanIncludeInClipboardHistory";
        if (!data.GetDataPresent(format)) return false;
        return data.GetData(format) is System.IO.MemoryStream stream && stream.Length >= 4 &&
               BitConverter.ToInt32(stream.ToArray(), 0) == 0;
    }

    public void Dispose()
    {
        SetEnabled(false);
        _source?.RemoveHook(Hook);
    }
}
