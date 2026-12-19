using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>Shared layout for tools that turn text in one box into text in another.</summary>
internal abstract class TextTool : IslandView
{
    protected static TextBox Editor(string name, bool readOnly = false)
    {
        var box = new TextBox { Style = Ui.Style("Editor"), IsReadOnly = readOnly, ToolTip = name };
        AutomationProperties.SetName(box, name);
        return box;
    }

    protected static Grid SideBySide(FrameworkElement left, FrameworkElement right, double leftShare = 1)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftShare, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    protected static DockPanel Page(UIElement fill, UIElement? top = null, UIElement? bottom = null)
    {
        var page = new DockPanel();
        if (top is not null) { DockPanel.SetDock(top, Dock.Top); page.Children.Add(top); }
        if (bottom is not null) { DockPanel.SetDock(bottom, Dock.Bottom); page.Children.Add(bottom); }
        page.Children.Add(fill);
        return page;
    }

    /// <summary>Shows the result, or the reason there isn't one.</summary>
    protected static void Try(TextBox output, TextBlock error, Func<string> work)
    {
        try { output.Text = work(); error.Text = ""; }
        catch (TransformException e) { output.Text = ""; error.Text = e.Message; }
    }

    protected static DockPanel Footer(TextBlock message, params Button[] buttons)
    {
        var row = Ui.Row(message, buttons);
        row.Margin = new Thickness(0, 6, 0, 0);
        return row;
    }
}

internal sealed class MathTool : TextTool
{
    private const string Example = "rent = 620\npower = 85\nrent + power\nans + 10%\n5 km in mi";
    private readonly TextBox _input = Editor("Sums, one per line");
    private readonly TextBox _answers = Editor("Answers", readOnly: true);

    public MathTool()
    {
        _input.Text = Example;
        _input.TextChanged += (_, _) => Solve();
        // Keep each answer level with its line.
        _input.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => _answers.ScrollToVerticalOffset(e.VerticalOffset)));
        Content = Page(SideBySide(_input, _answers, 1.6), bottom: Footer(
            Ui.Text("Name values with =, reuse ans or line1, and convert units with in or to.", "Caption", 11),
            Ui.Button("Copy answers", () => Host.ClipboardWatcher.Copy(_answers.Text), "Link")));
        Solve();
    }

    private void Solve()
    {
        var lines = new string[_input.Text.Split('\n').Length];
        foreach (var answer in MathPad.Evaluate(_input.Text))
            if (answer.Line <= lines.Length) lines[answer.Line - 1] = answer.Text;
        _answers.Text = string.Join(Environment.NewLine, lines);
    }
}

internal sealed class CleanupTool : TextTool
{
    private readonly TextBox _input = Editor("Text to clean up"), _output = Editor("Result", readOnly: true);
    private readonly TextBlock _message = Ui.Text("", "Caption", 11);
    private readonly List<TextStep> _steps = [TextStep.Trim, TextStep.DropBlank];
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 2) };

    public CleanupTool()
    {
        _input.TextChanged += (_, _) => Run();
        foreach (var step in Enum.GetValues<TextStep>())
        {
            var chip = Ui.Button(step.Label(), () =>
            {
                if (!_steps.Remove(step)) _steps.Add(step);
                Run();
            });
            chip.DataContext = step;
            chip.MinHeight = 24;
            chip.Padding = new Thickness(8, 0, 8, 0);
            chip.FontSize = 11.5;
            chip.Margin = new Thickness(0, 0, 5, 5);
            _chips.Children.Add(chip);
        }
        Content = Page(SideBySide(_input, _output), _chips,
            Footer(_message, Ui.Button("Copy result", () => Host.ClipboardWatcher.Copy(_output.Text), "Link")));
        Run();
    }

    private void Run()
    {
        foreach (Button chip in _chips.Children) Ui.Select(chip, _steps.Contains((TextStep)chip.DataContext));
        Try(_output, _message, () => TextCleanup.Apply(_steps, _input.Text));
        if (_message.Text.Length == 0)
            _message.Text = _steps.Count == 0 ? "Choose one or more steps." : "Runs in order: " + string.Join(" → ", _steps.Select(s => s.Label()));
        _message.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.TextWrapping = TextWrapping.NoWrap;
    }
}

internal sealed class DevTool : TextTool
{
    private readonly TextBox _input = Editor("Input"), _output = Editor("Result", readOnly: true);
    private readonly TextBlock _message = Ui.Text("", "Caption", 11);
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 2) };
    private DevAction _action = DevAction.Detect;

    public DevTool()
    {
        _input.TextChanged += (_, _) => Run();
        foreach (var action in Enum.GetValues<DevAction>())
        {
            var chip = Ui.Button(action.Label(), () => { _action = action; Run(); });
            chip.DataContext = action;
            chip.MinHeight = 24;
            chip.Padding = new Thickness(8, 0, 8, 0);
            chip.FontSize = 11.5;
            chip.Margin = new Thickness(0, 0, 5, 5);
            _chips.Children.Add(chip);
        }
        Content = Page(SideBySide(_input, _output), _chips,
            Footer(_message, Ui.Button("Copy result", () => Host.ClipboardWatcher.Copy(_output.Text), "Link")));
        Run();
    }

    private void Run()
    {
        foreach (Button chip in _chips.Children) Ui.Select(chip, (DevAction)chip.DataContext == _action);
        if (_action == DevAction.Uuid) { _output.Text = DevTools.Uuids(5); _message.Text = "Select Generate UUIDs again for five more."; return; }
        if (_input.Text.Length == 0)
        {
            _output.Text = "";
            _message.Text = "Paste JSON, a timestamp, Base64 or an encoded URL.";
            return;
        }
        Try(_output, _message, () => DevTools.Run(_action, _input.Text));
        if (_message.Text.Length == 0 && _action == DevAction.Detect && DevTools.Guess(_input.Text.Trim()) is { } guess) _message.Text = guess.Label();
    }
}

internal sealed class CompareTool : TextTool
{
    private readonly TextBox _before = Editor("Original"), _after = Editor("Revised");
    private readonly RichTextBox _result = new()
    {
        IsReadOnly = true, Background = null, BorderThickness = new Thickness(0), Foreground = Ui.Brush("Ink"),
        FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock _message = Ui.Text("", "Caption", 11);
    private string _unified = "";

    public CompareTool()
    {
        _before.TextChanged += (_, _) => Compare();
        _after.TextChanged += (_, _) => Compare();
        AutomationProperties.SetName(_result, "Differences");
        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition());
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        rows.RowDefinitions.Add(new RowDefinition());
        rows.Children.Add(SideBySide(_before, _after));
        var card = Ui.Card(_result, new Thickness(8, 6, 8, 6));
        card.Margin = new Thickness(0);
        Grid.SetRow(card, 2);
        rows.Children.Add(card);
        Content = Page(rows, bottom: Footer(_message, Ui.Button("Copy changes", () => Host.ClipboardWatcher.Copy(_unified), "Link")));
        Compare();
    }

    private void Compare()
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        _unified = "";
        if (_before.Text.Length == 0 && _after.Text.Length == 0) _message.Text = "Paste the original on the left and the revision on the right.";
        else
        {
            try
            {
                var result = LineDiff.Compare(_before.Text, _after.Text);
                _unified = result.Unified;
                foreach (var row in result.Rows)
                {
                    var run = new Run($"{row.Marker} {row.Text}\n");
                    if (row.Kind == DiffKind.Added) run.Foreground = Ui.Brush("Mint");
                    else if (row.Kind == DiffKind.Removed) run.Foreground = Ui.Brush("Danger");
                    paragraph.Inlines.Add(run);
                }
                _message.Text = result.Added + result.Removed == 0 ? "No differences." : $"{result.Added} added, {result.Removed} removed";
            }
            catch (TransformException e) { _message.Text = e.Message; }
        }
        _result.Document = new FlowDocument(paragraph) { PagePadding = new Thickness(0) };
    }
}
