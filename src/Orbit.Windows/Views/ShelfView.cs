using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Orbit.Core.Shelf;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views;

/// <summary>Holds files between apps. Drop them in, then drag them out where they're needed.</summary>
public sealed class ShelfView : IslandView
{
    private readonly TextBlock _count = Ui.Text("", "Caption");
    private readonly Button _clear, _add, _convert;
    private readonly StackPanel _items = new();
    private readonly ScrollViewer _scroll;
    private readonly Border _empty;
    private string _shown = "\0";
    private Point? _press;

    public ShelfView()
    {
        _add = Ui.Button("Add files…", AddFiles, "Link");
        _clear = Ui.Button("Clear", () => { Host.Shelf.Clear(); Refresh(); }, "Link");
        _convert = Ui.Button("Convert & zip", Convert, "Link");
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(Ui.Text("File shelf", "Heading", 15));
        _count.Margin = new Thickness(10, 1, 0, 0);
        heading.Children.Add(_count);
        var header = Ui.Row(heading, _convert, _clear, _add);
        header.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(header, Dock.Top);

        var hint = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        hint.Children.Add(Ui.Icon("\uE896", 22, accent: true));
        var text = Ui.Text("Drop files here, then drag them out.", "Caption");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.Margin = new Thickness(0, 8, 0, 0);
        hint.Children.Add(text);
        _empty = new Border { Background = Ui.Brush("Card"), CornerRadius = new CornerRadius(14), Child = hint };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items, Focusable = false };

        var body = new Grid();
        body.Children.Add(_empty);
        body.Children.Add(_scroll);
        var root = new DockPanel { Height = 210 };
        root.Children.Add(header);
        root.Children.Add(body);
        Content = root;
    }

    public override void Shown()
    {
        Host.Shelf.Prune();
        base.Shown();
    }

    public override void Refresh()
    {
        var files = Host.Shelf.Items;
        var key = string.Join('\n', files);
        if (key == _shown) return;
        _shown = key;
        _count.Text = files.Count > 0 ? $"{files.Count}/{ShelfList.MaxItems}" : "";
        _clear.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _convert.Visibility = _clear.Visibility;
        _add.IsEnabled = files.Count < ShelfList.MaxItems;
        _empty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _items.Children.Clear();
        foreach (var path in files) _items.Children.Add(Item(path));
    }

    private Border Item(string path)
    {
        var name = Ui.Text(ShelfList.DisplayName(path));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var label = new DockPanel();
        FrameworkElement icon = Shell.IconFor(path) is { } image
            ? new Image { Source = image, Width = 20, Height = 20 }
            : Ui.Icon(Directory.Exists(path) ? Glyphs.Shelf : Glyphs.File, 17);
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        label.Children.Add(icon);
        label.Children.Add(name);

        var card = Ui.Card(Ui.Row(label,
            Ui.IconButton(Glyphs.Copy, "Copy path", () => Host.ClipboardWatcher.Copy(path)),
            Ui.IconButton(Glyphs.Reveal, "Show in File Explorer", () => Shell.Reveal(path)),
            Ui.IconButton(Glyphs.Close, "Remove from shelf", () => { Host.Shelf.Remove(path); Refresh(); }, 11)));
        card.ToolTip = path;
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonDown += (_, e) =>
        {
            _press = e.GetPosition(this);
            if (e.ClickCount == 2) { _press = null; Shell.Open(path); }
        };
        card.MouseLeftButtonUp += (_, _) => _press = null;
        card.MouseMove += (_, e) =>
        {
            if (_press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _press = null;
            if (Window.GetWindow(this) is not IslandWindow island) return;
            // Copy only: dragging out of the shelf must not remove the original file.
            island.DragOut(card, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link);
        };
        return card;
    }

    private void Convert()
    {
        if (Window.GetWindow(this) is not IslandWindow island) return;
        island.Expand(IslandTab.Tools);
        if (island.Page.Content is ToolsView tools) tools.Open("convert-zip");
    }

    private void AddFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Add files to Orbit’s shelf" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        Host.Shelf.Add(dialog.FileNames);
        Refresh();
    }
}
