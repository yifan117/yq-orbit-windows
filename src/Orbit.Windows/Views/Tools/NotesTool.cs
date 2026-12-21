using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Orbit.Core.Settings;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>The note, shared by Quick notes and Prompter. It's read the first time either opens.</summary>
internal static class SharedNote
{
    /// <summary>The most typing a crash can cost.</summary>
    private static readonly DispatcherTimer Soon = new() { Interval = TimeSpan.FromSeconds(1) };

    static SharedNote()
    {
        Soon.Tick += (_, _) => Save();
        Application.Current.SessionEnding += (_, _) => File.Save(last: true);
        Application.Current.Exit += (_, _) => File.Save(last: true);
        if (File.Unsaved) Soon.Start(); // It found text from a save that didn't finish.
    }

    public static NoteFile File { get; } = new(Path.Combine(Path.GetDirectoryName(OrbitSettings.DefaultPath)!, "note.txt"));

    /// <summary>The last save didn't work. Orbit keeps trying.</summary>
    public static bool Failing { get; private set; }

    public static event Action? Saved;

    /// <summary>Tries again to open a note that couldn't be read.</summary>
    public static void Load()
    {
        File.Load();
        if (File.Unsaved) Soon.Start();
    }

    public static void Set(string text)
    {
        File.Set(text);
        if (File.Unsaved) Soon.Start(); // Does nothing if it's already running, so long bursts of typing are saved too.
    }

    public static void Save()
    {
        Failing = !File.Save();
        if (Failing) Soon.Start(); else Soon.Stop();
        Saved?.Invoke();
    }
}

/// <summary>One plain-text note that saves as you type.</summary>
internal sealed class NotesTool : IslandView
{
    private readonly TextBox _text = new()
    {
        Style = Ui.Style("Editor"), FontFamily = (FontFamily)Application.Current.FindResource("UiFont"), FontSize = 14,
        TextWrapping = TextWrapping.Wrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxLength = NoteFile.MaxLength,
    };
    private readonly TextBlock _count = Ui.Text("", "Caption");
    private readonly TextBlock _status = ToolUi.Status();
    private readonly Button _retry;
    private bool _loading;
    private string? _notice;

    public NotesTool()
    {
        System.Windows.Automation.AutomationProperties.SetName(_text, "Note");
        _text.TextChanged += (_, _) =>
        {
            if (_loading) return;
            _notice = null;
            SharedNote.Set(_text.Text);
            Tell();
        };
        DataObject.AddPastingHandler(_text, OnPaste);
        _retry = Ui.Button("Try again", () =>
        {
            SharedNote.Load();
            Fill();
            if (!SharedNote.File.Unread) _text.Focus();
        }, "Link");

        var about = Ui.Text("Saved on this PC as plain text, not encrypted. Don’t keep passwords here.", "Caption");
        var footer = Ui.Row(about, _count);
        footer.Margin = new Thickness(2, 6, 2, 0);
        _status.TextWrapping = TextWrapping.Wrap; // What to do about a problem comes at the end, so it has to fit.
        _status.TextTrimming = TextTrimming.None;
        var status = Ui.Row(_status, _retry);
        status.Margin = new Thickness(2, 0, 2, 0);
        status.MinHeight = 26;
        var root = new DockPanel();
        foreach (var bottom in new UIElement[] { status, footer })
        {
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
        }
        root.Children.Add(_text);
        Content = root;
        SharedNote.Saved += Tell;
        Fill();
    }

    public override void Hidden()
    {
        if (SharedNote.File.Unsaved) SharedNote.Save();
    }

    private void Fill()
    {
        _loading = true;
        _text.Text = SharedNote.File.Text;
        _text.CaretIndex = _text.Text.Length;
        _text.IsReadOnly = SharedNote.File.Unread;
        _loading = false;
        Tell();
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted) return;
        var room = NoteFile.MaxLength - _text.Text.Length + _text.SelectionLength;
        if (pasted.Length > room) Dispatcher.InvokeAsync(() =>
        {
            _notice = "That was too long, so only the first part was pasted. Undo with Ctrl+Z."; // Stays until the next change.
            Tell();
        });
    }

    private static readonly string KeptFull =
        $"but there are already {NoteFile.MaxKept}. Move or delete a note.kept file beside Orbit’s settings.";

    private void Tell()
    {
        var note = SharedNote.File;
        _retry.Visibility = note.Unread ? Visibility.Visible : Visibility.Collapsed;
        _count.Text = note.Unread ? "" : $"{_text.Text.Length:N0} of {NoteFile.MaxLength:N0} · {(note.Unsaved ? "Saving…" : "Saved")}";
        ToolUi.Say(_status,
            note.Unread && note.NoRoom ? $"Orbit can’t open your note yet. It needs to keep a damaged save, {KeptFull}"
            : note.Unread ? "Orbit couldn’t open your note. It’s safe, but another program may be using it."
            : note.NoRoom ? $"Not saved yet. Orbit needs to keep the other version too, {KeptFull}"
            : SharedNote.Failing ? "Not saved yet. The note may be read-only or in use by another program, or the disk may be full. Orbit keeps trying."
            : _notice is not null ? _notice
            : _text.Text.Length >= NoteFile.MaxLength ? "This note is full."
            : note.Incomplete ? "Part of this note couldn’t be read. If you change it, Orbit keeps the original file too."
            : note.Kept is { } kept ? $"Another version was damaged or changed outside Orbit. It’s kept as {kept} beside Orbit’s settings."
            : "Open Prompter to read this note as a script.");
    }
}
