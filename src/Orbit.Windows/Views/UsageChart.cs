using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Orbit.Core.Usage;

namespace Orbit.Windows.Views;

/// <summary>Daily tokens as stacked bars: ChatGPT (Codex) in mint, Claude Code in lavender.</summary>
internal sealed class UsageChart : FrameworkElement
{
    private const double LabelHeight = 18;
    private readonly List<(DateOnly Day, double Codex, double Claude)> _days;

    public UsageChart(List<(DateOnly Day, double Codex, double Claude)> days, UsageProvider provider)
    {
        _days = days.Select(d => (d.Day,
            provider == UsageProvider.Claude ? 0 : d.Codex,
            provider == UsageProvider.ChatGPT ? 0 : d.Claude)).ToList();
        ToolTip = "";
        MouseMove += OnMove;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_days.Count == 0 || ActualWidth <= 0) return;
        var day = _days[Math.Clamp((int)(e.GetPosition(this).X / (ActualWidth / _days.Count)), 0, _days.Count - 1)];
        ToolTip = $"{day.Day:ddd d MMM}\nChatGPT {UsagePeriods.Tokens(day.Codex)}\nClaude {UsagePeriods.Tokens(day.Claude)}";
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // Receive hover between bars.
        if (_days.Count == 0) return;
        var height = ActualHeight - LabelHeight;
        var slot = ActualWidth / _days.Count;
        var bar = Math.Max(2, slot - 8);
        var max = Math.Max(1, _days.Max(d => d.Codex + d.Claude));
        var face = new Typeface((FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var i = 0; i < _days.Count; i++)
        {
            var (day, codex, claude) = _days[i];
            var x = i * slot + (slot - bar) / 2;
            var bottom = height;
            foreach (var (value, brush) in new[] { (codex, "Mint"), (claude, "Lavender") })
            {
                if (value <= 0) continue;
                var h = Math.Max(2, value / max * (height - 4));
                dc.DrawRoundedRectangle(Ui.Brush(brush), null, new Rect(x, Math.Max(0, bottom - h), bar, h), 2, 2);
                bottom -= h;
            }
            if (bottom == height) dc.DrawRectangle(Ui.Brush("CardHover"), null, new Rect(x, height - 1, bar, 1));
            if ((_days.Count - 1 - i) % 2 != 0) continue;
            var text = new FormattedText(day.Day.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, 10, Ui.Brush("SecondaryInk"), scale);
            dc.DrawText(text, new Point(x + (bar - text.Width) / 2, height + 4));
        }
    }
}
