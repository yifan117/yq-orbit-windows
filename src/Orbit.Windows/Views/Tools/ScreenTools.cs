using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Orbit.Core.Files;
using Orbit.Core.Screen;
using Orbit.Windows.Platform;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Orbit.Windows.Views.Tools;

/// <summary>What Capture, Copy text and Eyedropper share. Each reads the screen only when the user presses its button.</summary>
internal abstract class ScreenTool : IslandView
{
    protected const string AboutCopies = "Windows may keep what you copy in clipboard history, and sync it, if those are on.";

    private readonly Func<IslandWindow?, PickKind, bool, Task<ScreenResult>> _pick;
    protected readonly TextBlock Status = ToolUi.Status();
    private bool _busy;

    /// <param name="pick">Tests replace it, so they never read the screen.</param>
    protected ScreenTool(Func<IslandWindow?, PickKind, bool, Task<ScreenResult>>? pick)
    {
        _pick = pick ?? ScreenPicker.PickAsync;
        Status.TextWrapping = TextWrapping.Wrap;
        Status.TextTrimming = TextTrimming.None;
        Status.MinHeight = 18;
    }

    /// <summary>Lets the user pick, then hands over what they picked. If they cancel, the page stays as it was.</summary>
    protected async void Pick(PickKind kind, bool canSwitch, Func<ScreenResult, Task> use)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var result = await _pick(Window.GetWindow(this) as IslandWindow, kind, canSwitch);
            if (result.Problem.Length > 0) ToolUi.Say(Status, result.Problem);
            else if (result.Picture is not null || kind == PickKind.Colour && result.Colour is not null) await use(result);
        }
        catch (ScreenProblem e) { ToolUi.Say(Status, e.Message); }
        catch (Exception e)
        {
            ErrorLog.Write(e);
            ToolUi.Say(Status, "Something went wrong. Try again.");
        }
        finally { _busy = false; }
    }

    /// <summary>Once the page is laid out. Focusing a control also brings its window forward, so this waits until Orbit has the keyboard.</summary>
    protected void FocusOn(UIElement element) => Dispatcher.InvokeAsync(() =>
    {
        if (Window.GetWindow(this) is { IsActive: true }) element.Focus();
    }, DispatcherPriority.Loaded);

    protected static Button Primary(string label, Action action) => Ui.Button(label, action, "Primary");

    protected static T Dock<T>(DockPanel root, T element, Dock side, double above = 0, double below = 0) where T : FrameworkElement
    {
        element.Margin = new Thickness(0, above, 0, below);
        DockPanel.SetDock(element, side);
        root.Children.Add(element);
        return element;
    }
}

/// <summary>A picture of an area, a window or a display. It stays in memory until the user saves or copies it.</summary>
internal sealed class CaptureTool : ScreenTool
{
    private const string Empty = "Nothing is saved or copied until you choose.";

    private readonly Image _preview = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _hint = Ui.Text("Pick an area, a window or a whole display.", "Caption");
    private readonly TextBlock _where = Ui.Text("", "Caption");
    private readonly Button _area, _copy, _save, _shelve, _discard, _reveal, _choose;
    private BitmapSource? _picture;
    private Task<byte[]>? _png;
    private DateTime _taken;
    private string? _saved;
    private bool _working;

    public CaptureTool(Func<IslandWindow?, PickKind, bool, Task<ScreenResult>>? pick = null) : base(pick)
    {
        AutomationProperties.SetName(_preview, "Captured picture");
        _copy = Primary("Copy", Copy);
        _save = Ui.Button("Save", () => Save(shelve: false));
        _shelve = Ui.Button("Add to Shelf", () => Save(shelve: true));
        _shelve.ToolTip = "Saves it first, because the Shelf holds files";
        _discard = Ui.Button("Discard", Discard, "Link");
        _reveal = Ui.Button("Show in File Explorer", () => { if (_saved is { } path) Shell.Reveal(path); }, "Link");
        _choose = Ui.Button("Choose folder…", ChooseFolder, "Link");
        _where.TextTrimming = TextTrimming.CharacterEllipsis;
        _where.TextWrapping = TextWrapping.NoWrap;
        _hint.HorizontalAlignment = HorizontalAlignment.Center;

        var root = new DockPanel();
        Dock(root, Buttons(
            _area = Ui.Button("Area", () => Pick(PickKind.Area, true, Show)),
            Ui.Button("Window", () => Pick(PickKind.Window, true, Show)),
            Ui.Button("Display", () => Pick(PickKind.Display, false, Show))), System.Windows.Controls.Dock.Top, below: 8);
        Dock(root, Ui.Text(AboutCopies + " Apps can block screenshots, so their windows come out blank.", "Caption", 11), System.Windows.Controls.Dock.Bottom);
        Dock(root, Ui.Row(_where, _choose), System.Windows.Controls.Dock.Bottom);
        Dock(root, Ui.Row(Buttons(_copy, _save, _shelve), _discard), System.Windows.Controls.Dock.Bottom, above: 6);
        Dock(root, Ui.Row(Status, _reveal), System.Windows.Controls.Dock.Bottom, above: 6);
        var stage = new Grid();
        stage.Children.Add(_hint);
        stage.Children.Add(_preview);
        root.Children.Add(new Border { Background = Ui.Brush("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = stage });
        Content = root;
        ToolUi.Say(Status, Empty);
        Label();
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(button);
        }
        return row;
    }

    private static string Folder => Host.Settings.CaptureFolder is { Length: > 0 } chosen ? chosen
        : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public override void Shown()
    {
        base.Shown();
        Label();
    }

    private Task Show(ScreenResult result)
    {
        var picture = result.Picture!;
        (_picture, _saved, _taken) = (picture, null, DateTime.Now);
        _preview.Source = picture;
        _png = Task.Run(() => EncodeAsync(picture));
        ToolUi.Say(Status, $"{picture.PixelWidth} × {picture.PixelHeight}." + (result.Blocked ? " An app here blocks screenshots, so its window is blank or missing." : " Not saved yet."));
        Label();
        FocusOn(_copy);
        return Task.CompletedTask;
    }

    private void Label()
    {
        var ready = _picture is not null && !_working;
        _copy.IsEnabled = _save.IsEnabled = _shelve.IsEnabled = _discard.IsEnabled = ready;
        _save.IsEnabled &= _saved is null;
        _hint.Visibility = _picture is null ? Visibility.Visible : Visibility.Collapsed;
        _reveal.Visibility = _saved is null ? Visibility.Collapsed : Visibility.Visible;
        _choose.IsEnabled = !_working;
        _where.Text = "Saves in " + Folder;
        _where.ToolTip = Folder;
    }

    private async void Copy()
    {
        if (_picture is not { } picture || _png is not { } png) return;
        await Work(async () => Host.ClipboardWatcher.Copy(picture, await png) ? "Copied." : SnippetsTool.CopyFailed, _copy);
    }

    private async void Save(bool shelve)
    {
        if (_png is not { } png) return;
        var (folder, name) = (Folder, CaptureName.For(_taken));
        await Work(async () =>
        {
            if (_saved is null)
            {
                var bytes = await png;
                _saved = await Task.Run(async () => await ImageConverter.Guard.SaveAsync(ImageConverter.Guard.Output(folder), name, ".png",
                    file => file.WriteAsync(bytes).AsTask(), CancellationToken.None));
            }
            var saved = $"Saved {Path.GetFileName(_saved)}";
            if (!shelve) return saved + ".";
            Host.Shelf.Add([_saved]);
            return Host.Shelf.Items.Contains(_saved, StringComparer.OrdinalIgnoreCase) ? saved + " and added it to the Shelf." : saved + ". The Shelf is full.";
        }, shelve ? _shelve : _copy);
    }

    /// <summary>One job at a time, with the keyboard's place kept.</summary>
    private async Task Work(Func<Task<string>> job, Button then)
    {
        var focus = IsKeyboardFocusWithin;
        _working = true;
        Label();
        string message;
        try { message = await job(); }
        catch (FileProblem e) { message = e.Message; }
        catch (Exception e)
        {
            ErrorLog.Write(e);
            message = "Something went wrong. The picture is still here, so try again.";
        }
        _working = false;
        Label();
        if (focus) FocusOn(then);
        ToolUi.Say(Status, message);
    }

    private void Discard()
    {
        (_picture, _png, _saved) = (null, null, null);
        _preview.Source = null;
        ToolUi.Say(Status, Empty);
        Label();
        FocusOn(_area);
    }

    private void ChooseFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose where Orbit saves captures" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        Host.Settings.CaptureFolder = dialog.FolderName;
        Host.Save();
        Label();
    }

    private static async Task<byte[]> EncodeAsync(BitmapSource picture)
    {
        var (width, height) = (picture.PixelWidth, picture.PixelHeight);
        var pixels = new byte[4 * width * height];
        picture.CopyPixels(pixels, 4 * width, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(pixels),
            BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        using var png = new MemoryStream();
        await ImageConverter.EncodeAsync(png, global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, bitmap, CancellationToken.None).ConfigureAwait(false);
        return png.ToArray();
    }
}

/// <summary>Copies the words in part of the screen.</summary>
internal sealed class CopyTextTool : ScreenTool
{
    private readonly Func<OcrEngine?> _engine;
    private readonly TextBox _text = new() { Style = Ui.Style("Editor"), TextWrapping = TextWrapping.Wrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _choose, _copy, _clear, _settings;

    public CopyTextTool(Func<IslandWindow?, PickKind, bool, Task<ScreenResult>>? pick = null, Func<OcrEngine?>? engine = null) : base(pick)
    {
        _engine = engine ?? ScreenText.Engine;
        AutomationProperties.SetName(_text, "Text from the screen");
        _text.TextChanged += (_, _) => Label();
        _choose = Primary("Choose an area", () => Pick(PickKind.Area, false, Read));
        _settings = Ui.Button("Open Windows Settings", () => Shell.Open("ms-settings:regionlanguage"));
        _copy = Ui.Button("Copy again", () => ToolUi.Say(Status, Host.ClipboardWatcher.Copy(_text.Text) ? "Copied." : SnippetsTool.CopyFailed));
        _clear = Ui.Button("Clear", () => { Fill(""); ToolUi.Say(Status, ""); FocusOn(_choose!); }, "Link");
        var main = new StackPanel { Orientation = Orientation.Horizontal };
        main.Children.Add(_choose);
        main.Children.Add(_settings);

        var root = new DockPanel();
        Dock(root, Ui.Row(main, _clear, _copy), System.Windows.Controls.Dock.Top, below: 8);
        Dock(root, Ui.Text("Windows reads the text on this PC and nothing is uploaded. " + AboutCopies, "Caption", 11), System.Windows.Controls.Dock.Bottom, above: 4);
        Dock(root, Status, System.Windows.Controls.Dock.Bottom, above: 6);
        root.Children.Add(_text);
        Content = root;
        Label();
    }

    public override void Shown()
    {
        base.Shown();
        // Checked each time, so adding a language works without restarting Orbit.
        var engine = _engine();
        _choose.Visibility = engine is null ? Visibility.Collapsed : Visibility.Visible;
        _settings.Visibility = engine is null ? Visibility.Visible : Visibility.Collapsed;
        if (engine is null)
            ToolUi.Say(Status, "Windows has no language installed for reading text. In Settings, open a language’s options and add optical character recognition, or add a language that includes it.");
        else if (_text.Text.Length == 0) ToolUi.Say(Status, $"Reads {engine.RecognizerLanguage.DisplayName}. The text is copied as soon as it’s read.");
    }

    private void Label() => _copy.IsEnabled = _clear.IsEnabled = _text.Text.Length > 0;

    private void Fill(string text)
    {
        _text.IsUndoEnabled = false; // Forgets the last text too.
        _text.Text = text;
        _text.IsUndoEnabled = true;
    }

    private async Task Read(ScreenResult result)
    {
        if (_engine() is not { } engine) { Shown(); return; }
        ToolUi.Say(Status, "Reading…");
        var text = await ScreenText.ReadAsync(result.Picture!, engine);
        if (text.Length == 0)
        {
            ToolUi.Say(Status, result.Blocked ? "An app here blocks screenshots, so there was nothing to read." : "No text found. Try a tighter area, or zoom in first.");
            return;
        }
        Fill(text);
        ToolUi.Say(Status, Host.ClipboardWatcher.Copy(text) ? $"Copied {RecognisedText.Count(text)}. Check it, because recognition can make mistakes." : SnippetsTool.CopyFailed);
        FocusOn(_copy);
    }
}

/// <summary>Copies a colour from anywhere on the screen.</summary>
internal sealed class EyedropperTool : ScreenTool
{
    private readonly Border _swatch = new() { Width = 92, Height = 92, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
    private readonly TextBlock _hex = Ui.Text("", "Heading", 26);
    private readonly Button _copy;

    public EyedropperTool(Func<IslandWindow?, PickKind, bool, Task<ScreenResult>>? picker = null) : base(picker)
    {
        _swatch.BorderBrush = Ui.Brush("CardPressed");
        _copy = Ui.Button("Copy again", Copy);
        _copy.IsEnabled = false;
        var pick = Primary("Pick a colour", () => Pick(PickKind.Colour, false, Show));
        pick.HorizontalAlignment = HorizontalAlignment.Left;
        var root = new DockPanel();
        Dock(root, Ui.Row(pick, _copy), System.Windows.Controls.Dock.Top, below: 8);
        Dock(root, Ui.Text(AboutCopies, "Caption", 11), System.Windows.Controls.Dock.Bottom, above: 4);
        Dock(root, Status, System.Windows.Controls.Dock.Bottom, above: 6);
        _hex.Margin = new Thickness(18, 0, 0, 0);
        var result = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        result.Children.Add(_swatch);
        result.Children.Add(_hex);
        root.Children.Add(result);
        Content = root;
        ToolUi.Say(Status, "Copies the colour as a hex code, such as #FF8229.");
    }

    private Task Show(ScreenResult result)
    {
        if (result.Colour is not { } colour) return Task.CompletedTask;
        _swatch.Background = new SolidColorBrush(Color.FromRgb(colour.R, colour.G, colour.B));
        _swatch.Visibility = Visibility.Visible;
        _hex.Text = colour.Hex;
        _copy.IsEnabled = true;
        Copy();
        FocusOn(_copy);
        return Task.CompletedTask;
    }

    private void Copy() => ToolUi.Say(Status, Host.ClipboardWatcher.Copy(_hex.Text) ? _hex.Text + " copied." : SnippetsTool.CopyFailed);
}
