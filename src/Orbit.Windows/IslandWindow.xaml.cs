using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Orbit.Core;
using Orbit.Core.Timers;
using Orbit.Windows.Platform;
using Orbit.Windows.Views;

namespace Orbit.Windows;

/// <summary>
/// The island: a notch at the top centre of a display, or a pill floating anywhere, that opens into a tabbed panel.
/// The window is only ever as large as what it shows, so it never blocks clicks elsewhere.
/// </summary>
public partial class IslandWindow : Window
{
    private static readonly (IslandTab Tab, string Glyph, string Label)[] TabItems =
    [
        (IslandTab.Music, Glyphs.Music, "Music"), (IslandTab.Shelf, Glyphs.Shelf, "Shelf"),
        (IslandTab.Focus, Glyphs.Focus, "Focus"), (IslandTab.Awake, Glyphs.Awake, "Awake"),
        (IslandTab.Usage, Glyphs.Usage, "AI usage"), (IslandTab.Tools, Glyphs.Tools, "Tools"),
        (IslandTab.Settings, Glyphs.Settings, "Settings"),
    ];

    private readonly Dictionary<IslandTab, IslandView> _views = [];
    private readonly Dictionary<IslandTab, RadioButton> _tabButtons = [];
    private readonly DispatcherTimer _hoverOpen = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _hoverClose = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly List<HotKey> _hotKeys = [];
    private IslandTab _tab = IslandTab.Music;
    private bool _openedByHover;
    private bool _dragging;

    public IslandWindow()
    {
        InitializeComponent();
        RestorePosition();
        PillMark.Content = Ui.Mark(18);
        MenuMark.Content = Ui.Mark(17);
        foreach (var (tab, glyph, label) in TabItems)
        {
            // Settings is the gear on the right, as on the Mac.
            var iconOnly = tab == IslandTab.Settings;
            var button = new RadioButton
            {
                Tag = glyph, Content = iconOnly ? null : label, GroupName = "Tabs", Style = Ui.Style("TabButton"),
                ToolTip = iconOnly ? label : null,
            };
            AutomationProperties.SetName(button, label);
            DockPanel.SetDock(button, iconOnly ? Dock.Right : Dock.Left);
            button.Checked += (_, _) => Show(tab);
            _tabButtons[tab] = button;
            Tabs.Children.Add(button);
        }

        _hoverOpen.Tick += (_, _) =>
        {
            _hoverOpen.Stop();
            if (IsExpanded) return;
            Expand(null, activate: false);
            _openedByHover = true;
        };
        _hoverClose.Tick += (_, _) =>
        {
            _hoverClose.Stop();
            if (_openedByHover && !IsMouseOver && !_dragging && !_moving) Collapse();
        };
        MouseEnter += (_, _) => _hoverClose.Stop();
        MouseLeave += (_, _) => { if (_openedByHover) _hoverClose.Start(); };
        PreviewMouseDown += (_, _) => _openedByHover = false; // Using the panel keeps it open.

        DragEnter += OnDrag;
        DragOver += OnDrag;
        DragLeave += (_, _) => DropHint.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
        SizeChanged += (_, _) => Place();
        Loaded += (_, _) =>
        {
            // Windows creates the window at its usual minimum height, taller than the pill. Fit it again.
            SizeToContent = SizeToContent.Manual;
            SizeToContent = SizeToContent.WidthAndHeight;
        };
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        App.Host.Changed += UpdateNow;
        App.Host.Tick += OnTick;
        UpdateNow();
    }

    public bool IsExpanded { get; private set; }

    /// <summary>False when another app already holds one of Orbit's global shortcuts.</summary>
    public bool ShortcutsAvailable => _hotKeys.Count > 0 && _hotKeys.All(k => k.Registered);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        // Keep the island out of Alt+Tab and the taskbar.
        var style = NativeMethods.GetWindowLongPtr(source.Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        style = (style | (long)NativeMethods.WS_EX_TOOLWINDOW) & ~(long)NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(source.Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(style));

        App.Host.ClipboardWatcher.Attach(source);
        App.Host.ClipboardWatcher.SetEnabled(App.Host.Settings.ClipboardHistory);

        const uint modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        var open = new HotKey(source, 1, modifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.O));
        open.Pressed += Toggle;
        var tools = new HotKey(source, 2, modifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.K));
        tools.Pressed += () => Expand(IslandTab.Tools);
        _hotKeys.AddRange([open, tools]);
        Place();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(Place);

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // The work area moves when the taskbar is docked, resized or hidden.
        if (e.Category == UserPreferenceCategory.Desktop) Dispatcher.InvokeAsync(Place);
    }

    public void Toggle()
    {
        if (IsExpanded) Collapse(); else Expand(null);
    }

    public void Expand(IslandTab? tab) => Expand(tab, activate: true);

    private void Expand(IslandTab? tab, bool activate)
    {
        var wasExpanded = IsExpanded;
        IsExpanded = true;
        if (!wasExpanded) ChooseDirection();
        _openedByHover = false;
        Visibility = Visibility.Visible;
        Pill.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        var target = tab ?? _tab;
        if (tab is null && App.Host.Settings.ShowGuide) OpenGuide();
        else if (_tabButtons[target].IsChecked != true) _tabButtons[target].IsChecked = true; // Shows the page.
        else if (!wasExpanded || Page.Content is GuideView) Show(target);
        if (!wasExpanded) Animate();
        if (activate) Activate();
    }

    public void Collapse()
    {
        if (!IsExpanded) return;
        IsExpanded = false;
        _openedByHover = false;
        (Page.Content as IslandView)?.Hidden();
        Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = Visibility.Visible;
        UpdateNow();
    }

    private void Animate()
    {
        if (!SystemParameters.ClientAreaAnimation) return; // Windows' "Animation effects" setting.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(160);
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1, duration) { EasingFunction = ease });
        PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.8, 1, duration) { EasingFunction = ease });
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, duration));
    }

    private void Show(IslandTab tab)
    {
        _tab = tab;
        if (!_views.TryGetValue(tab, out var view))
        {
            view = tab switch
            {
                IslandTab.Music => new MusicView(),
                IslandTab.Shelf => new ShelfView(),
                IslandTab.Focus => new FocusView(),
                IslandTab.Awake => new AwakeView(),
                IslandTab.Usage => new UsageView(),
                IslandTab.Tools => new ToolsView(),
                _ => new SettingsView(this),
            };
            _views[tab] = view;
        }
        if (!ReferenceEquals(Page.Content, view)) (Page.Content as IslandView)?.Hidden();
        Page.Content = view;
        TabStrip.Visibility = Visibility.Visible;
        if (IsExpanded) view.Shown();
    }

    private void OnTick()
    {
        // Step aside for full-screen video, games and presentations.
        if (!IsExpanded && !_moving)
        {
            var wanted = NativeMethods.FullScreenAppRunning() ? Visibility.Hidden : Visibility.Visible;
            if (Visibility != wanted) Visibility = wanted;
        }
        UpdateNow();
    }

    private void UpdateNow()
    {
        var (glyph, text) = Status();
        PillIcon.Text = glyph;
        PillText.Text = text;
        HeaderText.Text = text;
        ShowUpdateDot(App.Host.Updates.HasNews);
        if (IsExpanded) (Page.Content as IslandView)?.Refresh();
    }

    private void ShowUpdateDot(bool show)
    {
        if (show == (PillDot.Visibility == Visibility.Visible)) return;
        PillDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(Pill, show ? "An Orbit update is available" : "");
        var settings = _tabButtons[IslandTab.Settings];
        settings.Content = null;
        if (show)
        {
            var dot = new Ellipse { Width = 6, Height = 6 };
            dot.SetResourceReference(Ellipse.FillProperty, "Accent");
            settings.Content = dot;
        }
        settings.ToolTip = show ? "Settings, update available" : "Settings";
        AutomationProperties.SetHelpText(settings, show ? "An Orbit update is available" : "");
    }

    /// <summary>Opens Settings at the notes for the newer version.</summary>
    public void ReviewUpdate()
    {
        Expand(IslandTab.Settings);
        (Page.Content as SettingsView)?.ShowReview();
    }

    /// <summary>One thing at a time: a timer first, then Awake, then music.</summary>
    private static (string Glyph, string Text) Status()
    {
        var host = App.Host;
        if (!host.Timer.Idle)
        {
            var glyph = host.Timer.Paused ? Glyphs.Pause : host.Timer.Kind == IntervalKind.Break ? Glyphs.Coffee : Glyphs.Focus;
            return (glyph, TimeText.Countdown(host.Timer.SecondsLeft));
        }
        if (host.Awake.Session is { } awake)
            return (Glyphs.Awake, awake.Remaining(DateTimeOffset.Now) is { } left ? TimeText.Short(left) : "Awake");
        if (host.Media.Current is { Title.Length: > 0 } now) return (now.Playing ? Glyphs.Music : Glyphs.Pause, now.Title);
        return (Glyphs.Down, "");
    }

    private void OnPillClick(object sender, RoutedEventArgs e)
    {
        _hoverOpen.Stop();
        Expand(null);
    }

    private void OnPillEnter(object sender, MouseEventArgs e)
    {
        if (App.Host.Settings.OpenOnHover) _hoverOpen.Start();
    }

    private void OnPillLeave(object sender, MouseEventArgs e) => _hoverOpen.Stop();
    private void OnCollapse(object sender, RoutedEventArgs e) => Collapse();

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MenuButton, Placement = PlacementMode.Bottom };
        void Item(string header, Action action, string shortcut = "")
        {
            var item = new MenuItem { Header = header, InputGestureText = shortcut };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Tools", () => Expand(IslandTab.Tools), "Ctrl+Alt+K");
        Item("Settings", () => Expand(IslandTab.Settings));
        if (App.Host.Updates.HasNews) Item("Review update", ReviewUpdate);
        menu.Items.Add(new Separator());
        if (!_docked) Item("Return to the top", ReturnToTop);
        Item("Orbit website", () => Shell.Open("https://getorbitmac.com/"));
        menu.Items.Add(new Separator());
        Item("Quit Orbit", () => ((App)Application.Current).Quit());
        menu.IsOpen = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || !IsExpanded) return;
        e.Handled = true;
        if (Page.Content is GuideView) SkipGuide();
        else if (Page.Content is ToolsView { InTool: true } tools) tools.ShowGrid();
        else if (Page.Content is SettingsView { InReview: true } settings) settings.CloseReview();
        else Collapse();
    }

    private void OnDrag(object sender, DragEventArgs e)
    {
        if (_dragging || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // Text boxes handle text themselves before this runs.
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        // Orbit only remembers where a file is, so the source must never treat this as a move.
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
        e.Handled = true;
        if (!IsExpanded || _tab != IslandTab.Shelf) Expand(IslandTab.Shelf, activate: false);
        DropHint.Visibility = Visibility.Visible;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        if (_dragging || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        App.Host.Shelf.Add(paths);
        (Page.Content as IslandView)?.Refresh();
    }

    /// <summary>Runs a drag that starts inside Orbit without offering to shelve the same files again.</summary>
    public void DragOut(DependencyObject source, IDataObject data, DragDropEffects effects)
    {
        _dragging = true;
        try { DragDrop.DoDragDrop(source, data, effects); }
        finally { _dragging = false; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        (Page.Content as IslandView)?.Hidden();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        App.Host.Changed -= UpdateNow;
        App.Host.Tick -= OnTick;
        foreach (var key in _hotKeys) key.Dispose();
    }
}
