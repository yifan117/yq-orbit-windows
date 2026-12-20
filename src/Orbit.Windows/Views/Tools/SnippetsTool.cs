using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>Short names for text the user copies often. Orbit only copies them. It never types them or watches the keyboard.</summary>
internal sealed class SnippetsTool : IslandView
{
    internal const string CopyFailed = "Couldn’t copy. Another app is using the clipboard, so try again.";

    private readonly TextBox _shortcut = new() { MaxLength = SnippetList.MaxShortcut };
    private readonly TextBox _text = new()
    {
        MaxLength = SnippetList.MaxText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 74,
        VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly Button _save, _cancel, _undo;
    private readonly StackPanel _items = new();
    private readonly TextBlock _status = ToolUi.Status();
    private string? _editing;
    private Snippet? _removed;

    public SnippetsTool()
    {
        _save = Ui.Button("Add", Save);
        _cancel = Ui.Button("Cancel", () => { Edit(null); _shortcut.Focus(); }, "Link");
        _undo = Ui.Button("Undo", Undo, "Link");
        _shortcut.TextChanged += (_, _) => Label();
        _text.TextChanged += (_, _) => Label();

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        var shortcut = ToolUi.Field(_shortcut, "Shortcut", "Shortcut, e.g. sig");
        shortcut.VerticalAlignment = VerticalAlignment.Top;
        var text = ToolUi.Field(_text, "Text to copy", "Text to copy");
        Grid.SetColumn(text, 2);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        buttons.Children.Add(_save);
        buttons.Children.Add(_cancel);
        foreach (var part in new UIElement[] { shortcut, text, buttons }) form.Children.Add(part); // Also the Tab order.

        var warning = Ui.Text("Snippets are saved as plain text on this PC. Don’t keep passwords here.", "Caption");
        warning.Margin = new Thickness(0, 6, 0, 2);
        var status = Ui.Row(_status, _undo);
        status.MinHeight = 28;
        var root = new DockPanel();
        foreach (var top in new UIElement[] { form, warning, status })
        {
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
        }
        root.Children.Add(ToolUi.Scroll(_items));
        Content = root;
        Host.Snippets.Changed += () => ToolUi.Redraw(_items, Draw);
        Draw();
        Label();
        Tell();
    }

    private void Tell(string? message = null, Snippet? removed = null)
    {
        _removed = removed;
        _undo.Visibility = removed is null ? Visibility.Collapsed : Visibility.Visible;
        ToolUi.Say(_status, message ?? (Host.Snippets.Items.Count == 0
            ? "To use one, press Ctrl+Alt+K, type its shortcut and press Enter."
            : "Click a snippet to copy it, or find it by its shortcut in search."));
    }

    private void Label()
    {
        _save.Content = Host.Snippets.Find(_shortcut.Text) is { } same && same.Shortcut != _editing ? "Replace" : _editing is null ? "Add" : "Save";
        _save.IsEnabled = SnippetList.Check(_shortcut.Text, _text.Text) is null;
        _cancel.Visibility = _editing is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Edit(Snippet? snippet)
    {
        _editing = snippet?.Shortcut;
        _shortcut.Text = snippet?.Shortcut ?? "";
        _text.Text = snippet?.Text ?? "";
        Label();
    }

    private void Save()
    {
        var name = _shortcut.Text.Trim();
        if (Host.Snippets.Set(name, _text.Text, _editing) is { } problem) { Tell(problem); return; }
        Edit(null);
        Tell($"Saved {name}.");
        _shortcut.Focus();
    }

    private void Undo()
    {
        if (_removed is not { } snippet) return;
        // Never write over a new snippet that has taken the name since.
        var problem = Host.Snippets.Find(snippet.Shortcut) is null ? Host.Snippets.Set(snippet.Shortcut, snippet.Text) : "That shortcut is in use again.";
        Tell(problem ?? $"Restored {snippet.Shortcut}.");
    }

    private void Draw()
    {
        _items.Children.Clear();
        foreach (var snippet in Host.Snippets.Items) _items.Children.Add(Row(snippet));
    }

    private Border Row(Snippet snippet)
    {
        var shortcut = Ui.Text(snippet.Shortcut);
        shortcut.FontWeight = FontWeights.SemiBold;
        shortcut.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        shortcut.Margin = new Thickness(0, 0, 10, 0);
        var preview = Ui.Text(snippet.Preview, "Caption");
        preview.TextWrapping = TextWrapping.NoWrap;
        preview.TextTrimming = TextTrimming.CharacterEllipsis;
        var label = new DockPanel();
        label.Children.Add(shortcut);
        label.Children.Add(preview);
        var copy = new Button { Content = label, Style = Ui.Style("Quiet"), ToolTip = "Copy", HorizontalContentAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(copy, $"Copy {snippet.Shortcut}: {snippet.Preview}");
        copy.Click += (_, _) => Tell(Host.ClipboardWatcher.Copy(snippet.Text) ? $"Copied {snippet.Shortcut}. Paste it with Ctrl+V." : CopyFailed);
        return Ui.Card(Ui.Row(copy,
            Ui.IconButton(Glyphs.Edit, "Edit " + snippet.Shortcut, () => { Edit(snippet); _text.Focus(); }, 12),
            Ui.IconButton(Glyphs.Close, "Remove " + snippet.Shortcut, () =>
            {
                if (_editing == snippet.Shortcut) Edit(null);
                Host.Snippets.Remove(snippet.Shortcut);
                Tell($"Removed {snippet.Shortcut}.", snippet);
            }, 10)), new Thickness(2, 3, 6, 3));
    }
}
