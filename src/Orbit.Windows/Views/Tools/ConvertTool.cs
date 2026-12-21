using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Orbit.Core.Files;
using Orbit.Core.Shelf;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>Saves copies of what's on the Shelf: images in another format, or anything as one ZIP. Originals are never changed.</summary>
internal sealed class ConvertTool : IslandView
{
    private static readonly TimeSpan ZipLimit = TimeSpan.FromHours(1);

    private readonly TextBlock _status = ToolUi.Status();
    private readonly TextBlock _about = Ui.Text("", "Caption", 11);
    private readonly TextBlock _where = Ui.Text("", "Caption");
    private readonly Button _go, _cancel, _reveal, _files, _folder, _beside, _elsewhere;
    private readonly Dictionary<Button, SaveFormat?> _formats = [];
    private readonly StackPanel _items = new(), _add = new() { Orientation = Orientation.Horizontal };
    /// <summary>What the user switched off. Everything else on the Shelf is included.</summary>
    private readonly HashSet<string> _left = new(StringComparer.OrdinalIgnoreCase);
    private SaveFormat? _format;
    private string? _output, _saved;
    private string _shown = "\0";
    private CancellationTokenSource? _job;
    private Task _work = Task.CompletedTask;

    public ConvertTool()
    {
        _files = Ui.Button("Add files…", AddFiles, "Link");
        _folder = Ui.Button("Add folder…", AddFolder, "Link");
        _add.Children.Add(_files);
        _add.Children.Add(_folder);
        _reveal = Ui.Button("Show in File Explorer", () => { if (_saved is { } path) Shell.Reveal(path); }, "Link");
        _go = Ui.Button("", Start, "Primary");
        _cancel = Ui.Button("Cancel", Cancel);
        _beside = Ui.Button("Beside the original", () => SaveIn(null), "Link");
        _elsewhere = Ui.Button("Choose folder…", ChooseOutput, "Link");
        _where.TextTrimming = TextTrimming.CharacterEllipsis;
        _where.TextWrapping = TextWrapping.NoWrap;

        var top = Ui.Row(_status, _reveal);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.MaxHeight = 34;
        top.MinHeight = 28;
        top.Margin = new Thickness(0, 0, 0, 4);

        var formats = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, format) in new (string, SaveFormat?)[]
            { ("ZIP", null), ("JPEG", SaveFormat.Jpeg), ("PNG", SaveFormat.Png), ("TIFF", SaveFormat.Tiff), ("HEIC", SaveFormat.Heic), ("PDF", SaveFormat.Pdf) })
        {
            if (format == SaveFormat.Heic && !ImageConverter.CanSaveHeic.Value) continue;
            var chip = Ui.Button(label, () => { _format = format; Label(); });
            AutomationProperties.SetName(chip, "Save as " + label);
            chip.Margin = new Thickness(0, 0, 6, 0);
            _formats[chip] = format;
            formats.Children.Add(chip);
        }
        var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        bottom.Children.Add(Ui.Row(formats, _cancel, _go));
        var place = Ui.Row(_where, _beside, _elsewhere);
        place.Margin = new Thickness(0, 4, 0, 0);
        bottom.Children.Add(place);
        _about.MinHeight = 30;
        bottom.Children.Add(_about);

        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var root = new DockPanel();
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(ToolUi.Scroll(_items));
        Content = root;

        // Quitting stops the job, then gives it a moment to delete the part it had written.
        Application.Current.Exit += (_, _) =>
        {
            _job?.Cancel();
            try { _work.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        };
        Host.Shelf.Changed += Refresh;
        SaveIn(null);
    }

    private static string Summary => Host.Shelf.Items.Count == 0
        ? "Drop files on Orbit or add them here."
        : "Your originals stay as they are.";

    private List<string> Chosen => Host.Shelf.Items.Where(p => !_left.Contains(p)).ToList();

    public override void Shown()
    {
        if (_job is null) Host.Shelf.Prune();
        if (_job is null && _saved is null) ToolUi.Say(_status, Summary);
        base.Shown();
    }

    public override void Refresh()
    {
        var files = Host.Shelf.Items;
        var key = string.Join('\n', files);
        if (key == _shown) return;
        _shown = key;
        _left.IntersectWith(files);
        ToolUi.Redraw(_items, Draw);
        Label();
    }

    private void Draw()
    {
        _items.Children.Clear();
        foreach (var path in Host.Shelf.Items) _items.Children.Add(Row(path));
        _items.Children.Add(_add);
    }

    private Border Row(string path)
    {
        var name = Ui.Text(ShelfList.DisplayName(path));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var icon = Ui.Icon(ImageFiles.LooksLikeImage(path) ? Glyphs.Picture : Directory.Exists(path) ? Glyphs.Shelf : Glyphs.File, 15, accent: true);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var label = new DockPanel();
        label.Children.Add(icon);
        label.Children.Add(name);
        var include = new OrbitSwitch("", on =>
        {
            if (on) _left.Remove(path); else _left.Add(path);
            Label();
        }) { Content = label, IsEnabled = _job is null };
        include.Show(!_left.Contains(path));
        AutomationProperties.SetName(include, "Include " + name.Text);
        var card = Ui.Card(include, new Thickness(10, 2, 10, 2));
        card.ToolTip = path;
        return card;
    }

    /// <summary>Says what the main button will do with the current choices.</summary>
    private void Label()
    {
        var (chosen, busy) = (Chosen, _job is not null);
        var images = chosen.Count(ImageFiles.LooksLikeImage);
        foreach (var (chip, format) in _formats)
        {
            Ui.Select(chip, format == _format);
            AutomationProperties.SetItemStatus(chip, format == _format ? "Selected" : "");
            chip.IsEnabled = !busy;
        }
        _go.Content = _format is null ? "Create ZIP" : images == 1 ? "Convert 1 image" : images == 0 ? "Convert" : $"Convert {images} images";
        _go.IsEnabled = !busy && (_format is null ? chosen.Count : images) > 0;
        _go.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.IsEnabled = _job is { IsCancellationRequested: false };
        _reveal.Visibility = _saved is null || busy ? Visibility.Collapsed : Visibility.Visible;
        _files.IsEnabled = _folder.IsEnabled = !busy && Host.Shelf.Items.Count < ShelfList.MaxItems;
        _beside.IsEnabled = _elsewhere.IsEnabled = !busy;
        _about.Text = _format switch
        {
            null => "Files go in unchanged, so photos keep their camera and location details. Links inside folders are left out.",
            SaveFormat.Jpeg or SaveFormat.Heic or SaveFormat.Pdf =>
                $"Leaves out camera, location and author details. Clear areas turn white. Longest side is {ImageFiles.MaxSide:N0} pixels, first page or frame only.",
            _ => $"Leaves out camera, location and author details. Longest side is {ImageFiles.MaxSide:N0} pixels, first page or frame only.",
        };
    }

    private void SaveIn(string? folder)
    {
        _output = folder;
        _where.Text = folder is null ? "Saves beside the original" : "Saves in " + folder;
        _where.ToolTip = folder;
        _beside.Visibility = folder is null ? Visibility.Collapsed : Visibility.Visible;
        Label();
    }

    private void ChooseOutput()
    {
        var dialog = new OpenFolderDialog { Title = "Choose where Orbit saves copies" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SaveIn(dialog.FolderName);
    }

    private void AddFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Add files to Orbit’s shelf" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Host.Shelf.Add(dialog.FileNames);
    }

    private void AddFolder()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Add folders to Orbit’s shelf" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Host.Shelf.Add(dialog.FolderNames);
    }

    private void Cancel()
    {
        _job?.Cancel();
        ToolUi.Say(_status, "Stopping…");
        Label();
    }

    private async void Start()
    {
        if (_job is not null) return;
        var (chosen, format, output) = (Chosen, _format, _output);
        if (format is not null) chosen.RemoveAll(p => !ImageFiles.LooksLikeImage(p));
        if (chosen.Count == 0) return;
        using var job = _job = new CancellationTokenSource();
        var cancel = job.Token;
        _saved = null;
        Busy();
        if (_cancel.IsVisible) _cancel.Focus();
        ToolUi.Say(_status, format is null ? "Creating the ZIP…" : "Converting…");
        string message;
        try
        {
            message = format is { } to ? await ConvertAsync(chosen, to, output, cancel) : await ZipAsync(chosen, output, cancel);
        }
        catch (OperationCanceledException) { message = "Stopped. Nothing was saved."; }
        catch (FileProblem e) { message = e.Message; }
        catch (Exception e)
        {
            ErrorLog.Write(e);
            message = "Something went wrong, so nothing was saved.";
        }
        // Windows' codecs keep whole pictures in memory until .NET notices they're finished with.
        if (format is not null) _ = Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
        var focus = _cancel.IsKeyboardFocused;
        _job = null;
        Busy();
        if (focus) _go.Focus();
        ToolUi.Say(_status, message);
        _status.ToolTip = message;
    }

    private void Busy()
    {
        ToolUi.Redraw(_items, Draw);
        Label();
    }

    /// <summary>Runs off the UI thread and remembers the task, so quitting can wait for it to tidy up.</summary>
    private Task<T> Work<T>(Func<Task<T>> job)
    {
        var task = Task.Run(job);
        _work = task;
        return task;
    }

    private async Task<string> ZipAsync(List<string> chosen, string? output, CancellationToken cancel)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(ZipLimit);
        var job = _job;
        var last = 0L;
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            // Small files finish faster than anyone can read, and each message costs a redraw.
            if (_job != job || cancel.IsCancellationRequested || Environment.TickCount64 - last < 200) return;
            last = Environment.TickCount64;
            _status.Text = $"Packed {p.Done:N0} of {p.Total:N0} files…";
        });
        ZipResult result;
        try { result = await Work(() => new ZipBuilder(ImageConverter.Guard).CreateAsync(chosen, output, progress, time.Token)); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new FileProblem("That took over an hour, so Orbit stopped. Zip it in smaller groups."); }
        var links = result.LinksSkipped switch { 0 => "", 1 => " Left out 1 link.", var n => $" Left out {n:N0} links." };
        return $"Saved {Path.GetFileName(result.Path)}.{links}{Keep(result.Path)}";
    }

    private async Task<string> ConvertAsync(List<string> chosen, SaveFormat format, string? output, CancellationToken cancel)
    {
        var (saved, shrunk, first) = (new List<string>(), 0, 0);
        var (problems, cut) = (new List<string>(), new List<string>());
        var stopped = false;
        foreach (var path in chosen)
        {
            if (chosen.Count > 1) _status.Text = $"Converting {saved.Count + problems.Count + 1} of {chosen.Count}…";
            try
            {
                var image = await Work(() => ImageConverter.ConvertAsync(path, format, output, cancel));
                saved.Add(image.Path);
                if (image.Shrunk) shrunk++;
                if (image.FirstOnly) first++;
                if (image.Incomplete) cut.Add(Path.GetFileName(path));
            }
            catch (FileProblem e) { problems.Add(e.Message); }
            catch (OperationCanceledException) { stopped = true; break; }
            catch (Exception e)
            {
                // The rest of the batch, and what's already saved, still count.
                ErrorLog.Write(e);
                problems.Add($"Something went wrong with {Path.GetFileName(path)}.");
            }
        }
        if (saved.Count == 0) return stopped ? "Stopped. Nothing was saved." : problems.Count == 1 ? problems[0] : $"None converted. {problems[0]}";
        var message = saved.Count == 1 ? $"Saved {Path.GetFileName(saved[0])}." : $"Saved {saved.Count} images.";
        if (stopped) message = "Stopped. " + message;
        if (cut.Count == 1) message += $" {cut[0]} was cut short, so part of the picture may be missing.";
        else if (cut.Count > 1) message += $" {cut.Count} were cut short and may have parts missing. They’re marked incomplete.";
        if (problems.Count > 0) message += $" {problems.Count} failed. {problems[0]}";
        else if (cut.Count > 0) { }
        else if (first > 0) message += " First page or frame only.";
        else if (shrunk > 0) message += " Made smaller to fit.";
        return message + Keep([.. saved]);
    }

    /// <summary>Puts results on the Shelf, ready to drag out, but leaves them out of the next job.</summary>
    private string Keep(params string[] saved)
    {
        _saved = saved[^1];
        _left.UnionWith(saved);
        Host.Shelf.Add(saved);
        return saved.All(p => Host.Shelf.Items.Contains(p, StringComparer.OrdinalIgnoreCase)) ? "" : " The Shelf is full.";
    }
}
