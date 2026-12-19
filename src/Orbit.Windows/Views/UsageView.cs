using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orbit.Core.Usage;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views;

/// <summary>
/// Allowances from the installed Claude Code and Codex, and optional token history from their
/// local logs. Each source is opt-in and only refreshes while this page is open.
/// </summary>
public sealed class UsageView : IslandView
{
    private static readonly TimeSpan LimitsEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan HistoryEvery = TimeSpan.FromSeconds(15);

    private sealed class Account
    {
        public required string Name { get; init; }
        public required Func<bool, CancellationToken, Task<IReadOnlyList<RateWindow>>> Read { get; init; }
        public required Func<UsageIssue, string> Explain { get; init; }
        public required Func<bool> Connected { get; init; }
        public required Action<bool> Connect { get; init; }
        public readonly StackPanel Body = new();
        public IReadOnlyList<RateWindow> Windows = [];
        public DateTimeOffset Checked;
        public DateTimeOffset NextCheck;
        public UsageIssue? Issue;
        public bool Busy;
    }

    private readonly Account[] _accounts;
    private readonly StackPanel _history = new();
    private readonly OrbitSwitch _local;
    private CancellationTokenSource _open = new();
    private TokenHistory? _tokens;
    private DateTimeOffset _nextScan;
    private bool _scanning;
    private UsageProvider _provider = UsageProvider.Combined;
    private bool _visible;

    public UsageView()
    {
        _accounts =
        [
            new Account
            {
                Name = "ChatGPT", Read = ReadChatGPT, Explain = CodexLimits.Friendly,
                Connected = () => Host.Settings.CheckChatGPT, Connect = on => Host.Settings.CheckChatGPT = on,
            },
            new Account
            {
                Name = "Claude", Read = ReadClaude, Explain = issue => new UsageException(issue).Friendly,
                Connected = () => Host.Settings.CheckClaude, Connect = on => Host.Settings.CheckClaude = on,
            },
        ];
        var limits = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 6) };
        foreach (var account in _accounts)
        {
            var card = Ui.Card(account.Body, new Thickness(12, 10, 12, 10));
            card.Margin = new Thickness(4, 0, 4, 0);
            limits.Children.Add(card);
        }
        _local = new OrbitSwitch("Read local Codex and Claude Code history", on =>
        {
            Host.Settings.LocalUsageHistory = on;
            Host.Save();
            _tokens = null;
            _nextScan = default;
            DrawHistory();
            Refresh();
        });
        var page = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        page.Children.Add(limits);
        page.Children.Add(_local);
        page.Children.Add(_history);
        Content = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page, Focusable = false, Margin = new Thickness(0, 0, -10, 0) };
    }

    private static async Task<IReadOnlyList<RateWindow>> ReadClaude(bool signIn, CancellationToken cancel)
    {
        var program = ClaudeLimits.FindExecutable() ?? throw new UsageException(UsageIssue.Missing);
        if (signIn) await ClaudeLimits.LoginAsync(program, cancel);
        return (await ClaudeLimits.ReadAsync(program, cancel)).Windows;
    }

    private static async Task<IReadOnlyList<RateWindow>> ReadChatGPT(bool signIn, CancellationToken cancel)
    {
        var program = CodexLimits.FindExecutable(CodexPackage.Executables()) ?? throw new UsageException(UsageIssue.Missing);
        return (await CodexLimits.ReadAsync(program, signIn ? url => { Shell.Open(url.AbsoluteUri); return true; } : null, cancel)).Windows;
    }

    public override void Shown()
    {
        _visible = true;
        _open = new CancellationTokenSource();
        _local.Show(Host.Settings.LocalUsageHistory);
        foreach (var account in _accounts) Draw(account);
        DrawHistory();
        Refresh();
    }

    public override void Hidden()
    {
        _visible = false;
        _open.Cancel(); // Ends any running command-line check or scan.
    }

    public override void Refresh()
    {
        if (!_visible) return;
        var now = DateTimeOffset.Now;
        foreach (var account in _accounts)
            if (account.Connected() && !account.Busy && now >= account.NextCheck) _ = Check(account, signIn: false);
        if (Host.Settings.LocalUsageHistory && !_scanning && now >= _nextScan) _ = Scan();
    }

    private async Task Check(Account account, bool signIn)
    {
        if (account.Busy) return;
        var cancel = _open.Token;
        account.Busy = true;
        Draw(account);
        try
        {
            account.Windows = await Task.Run(() => account.Read(signIn, cancel), cancel);
            account.Checked = DateTimeOffset.Now;
            account.Issue = null;
            account.NextCheck = account.Checked + LimitsEvery;
        }
        catch (OperationCanceledException) { account.NextCheck = default; }
        catch (Exception e) when (e is UsageException or System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException)
        {
            account.Issue = (e as UsageException)?.Issue ?? UsageIssue.Unavailable;
            // A confirmed sign-out or ineligible plan makes the earlier figures wrong, not just old.
            if (account.Issue is UsageIssue.SignedOut or UsageIssue.PlanRequired or UsageIssue.Unsupported or UsageIssue.Missing) account.Windows = [];
            account.NextCheck = DateTimeOffset.Now + LimitsEvery;
        }
        finally { account.Busy = false; }
        if (_visible) Draw(account);
    }

    private void Draw(Account account)
    {
        var body = account.Body.Children;
        body.Clear();
        var title = Ui.Text(account.Name);
        title.FontWeight = FontWeights.SemiBold;
        if (!account.Connected())
        {
            body.Add(title);
            body.Add(Note($"See what’s left of your {account.Name} allowance."));
            body.Add(Left(Ui.Button($"Check {account.Name}", () =>
            {
                account.Connect(true);
                Host.Save();
                _ = Check(account, signIn: false);
            }, selected: true)));
            return;
        }

        var refresh = Ui.IconButton(Glyphs.Refresh, $"Check {account.Name} again", () => _ = Check(account, signIn: false), 12);
        refresh.IsEnabled = !account.Busy;
        body.Add(Ui.Row(title, refresh, Ui.IconButton(Glyphs.Close, $"Stop checking {account.Name}", () =>
        {
            account.Connect(false);
            account.Windows = [];
            account.Issue = null;
            account.NextCheck = default;
            Host.Save();
            Draw(account);
        }, 10)));

        var now = DateTimeOffset.Now;
        foreach (var window in account.Windows)
        {
            // Once a reset passes, the old percentage no longer applies.
            var stale = window.ResetsAt is { } reset && reset <= now;
            var left = Math.Clamp(100 - window.UsedPercent, 0, 100);
            var name = Ui.Text(window.Name is "Claude" or "Codex" ? window.Title : $"{window.Name} · {window.Title}", size: 12);
            var row = Ui.Row(name, Ui.Text(stale ? "Awaiting update" : $"{left:0}% left", size: 12));
            row.Margin = new Thickness(0, 6, 0, 4);
            body.Add(row);
            var bar = new ProgressBar { Style = Ui.Style("Meter"), Maximum = 100, Value = stale ? 0 : left };
            if (left < 15) bar.Foreground = Ui.Brush("Danger");
            AutomationProperties.SetName(bar, $"{account.Name} {window.Title} allowance left");
            body.Add(bar);
            if (!stale && window.ResetText(now) is { Length: > 0 } text) body.Add(Note(text, 11));
        }
        if (account.Issue is { } issue)
        {
            body.Add(Note(account.Explain(issue)));
            if (account.Windows.Count > 0) body.Add(Note("Last checked " + account.Checked.ToLocalTime().ToString("t", CultureInfo.CurrentCulture), 11));
            if (issue is UsageIssue.SignedOut or UsageIssue.LoginFailed && !account.Busy)
                body.Add(Left(Ui.Button("Sign in", () => _ = Check(account, signIn: true), selected: true)));
        }
        else if (account.Windows.Count == 0 && account.Busy) body.Add(Note("Checking…"));
    }

    private async Task Scan()
    {
        _scanning = true;
        var cancel = _open.Token;
        var first = _tokens is null;
        if (first) DrawHistory();
        try
        {
            _tokens = await Task.Run(() => Host.Usage.Scan(cancel: cancel), cancel);
            _nextScan = DateTimeOffset.Now + HistoryEvery;
        }
        catch (OperationCanceledException) { _nextScan = default; }
        finally { _scanning = false; }
        if (_visible) DrawHistory();
    }

    private void DrawHistory()
    {
        var body = _history.Children;
        body.Clear();
        if (!Host.Settings.LocalUsageHistory)
        {
            body.Add(Note("Counts tokens in the session logs on this PC. Nothing leaves your computer."));
            return;
        }
        if (_tokens is not { } tokens) { body.Add(Note("Reading local history…")); return; }
        if (tokens.IsEmpty) { body.Add(Note("No Codex or Claude Code sessions found on this PC yet.")); return; }

        var filter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
        foreach (var provider in Enum.GetValues<UsageProvider>())
        {
            var chip = Ui.Button(provider.ToString(), () => { _provider = provider; DrawHistory(); }, selected: provider == _provider);
            chip.Margin = new Thickness(0, 0, 6, 0);
            filter.Children.Add(chip);
        }
        body.Add(filter);

        var settings = Host.Settings;
        var today = Host.Usage.DayOf(DateTimeOffset.Now);
        var cards = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 8) };
        foreach (var period in Enum.GetValues<UsagePeriod>())
        {
            var reading = period.Reading(today, tokens, settings.OpenAIRate, settings.AnthropicRate, _provider);
            var card = new StackPanel();
            card.Children.Add(Ui.Text(period.Label(), "Caption"));
            card.Children.Add(Ui.Text(reading is { } r ? UsagePeriods.Tokens(r.Tokens) : "—", "Heading"));
            card.Children.Add(Ui.Text(reading is { } v ? "≈ " + UsagePeriods.Usd(v.Usd) : "No records", "Caption"));
            var border = Ui.Card(card, new Thickness(12, 8, 12, 8));
            border.Margin = new Thickness(4, 0, 4, 0);
            cards.Children.Add(border);
        }
        body.Add(cards);
        body.Add(new UsageChart(UsagePeriods.Daily(tokens, today), _provider) { Height = 92 });

        var rates = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        foreach (var rate in Enum.GetValues<TokenRate>())
        {
            var chip = Ui.Button(rate.Name(), () =>
            {
                if (rate.IsOpenAI()) settings.OpenAIRate = rate; else settings.AnthropicRate = rate;
                Host.Save();
                DrawHistory();
            }, selected: rate == settings.OpenAIRate || rate == settings.AnthropicRate);
            chip.Margin = new Thickness(0, 0, 6, 6);
            rates.Children.Add(chip);
        }
        body.Add(rates);
        body.Add(Note("Estimates compare your tokens at standard API prices checked on 18 December 2026. They aren’t what your plan costs." +
            (tokens.Incomplete ? " Some log entries couldn’t be read, so totals may be low." : ""), 11));
    }

    private static TextBlock Note(string text, double size = 12)
    {
        var note = Ui.Text(text, "Caption", size);
        note.Margin = new Thickness(0, 4, 0, 4);
        return note;
    }

    private static Button Left(Button button)
    {
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 4, 0, 0);
        return button;
    }

    /// <summary>Lets the snapshot tool show figures without running a command-line program.</summary>
    internal void Preview(IReadOnlyList<RateWindow> chatGPT, IReadOnlyList<RateWindow> claude, TokenHistory tokens)
    {
        _accounts[0].Windows = chatGPT;
        _accounts[1].Windows = claude;
        foreach (var account in _accounts)
        {
            account.Connect(true);
            account.Checked = DateTimeOffset.Now;
            account.NextCheck = DateTimeOffset.MaxValue;
        }
        Host.Settings.LocalUsageHistory = true;
        _tokens = tokens;
        _nextScan = DateTimeOffset.MaxValue;
        Shown();
    }
}
