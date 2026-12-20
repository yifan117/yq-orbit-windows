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
using Orbit.Core.Tools;
using Orbit.Windows.Platform;
using Orbit.Windows.Views;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows;

/// <summary>
/// The island: a notch at the top centre of a display, or a pill floating anywhere, that opens into a tabbed panel.
/// The window is only ever as large as what it shows, so it never blocks clicks elsewhere.
/// </summary>
public partial class IslandWindow : Window
{
    private readonly Dictionary<IslandTab, IslandView> _views = [];
    private readonly Dictionary<string, RadioButton> _tabButtons = [];
    private readonly DispatcherTimer _hoverOpen = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _hoverClose = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly List<HotKey> _hotKeys = [];
    private IslandTab _tab = IslandTab.Music;
    private bool _openedByHover;
    private bool _dragging;
    private bool _selectingTab;
    private IntPtr _lastApp;
    private IntPtr _frontHook;
    private readonly NativeMethods.WinEventProc _frontChanged;

    public IslandWindow()
    {
        InitializeComponent();
        _frontChanged = (_, _, window, _, _, _, _) =>
        {
            // Windows brings helper windows forward for a moment while focus moves. By now they've gone.
            if (window == NativeMethods.GetForegroundWindow()) RememberApp(window);
        };
        RestorePosition();
        PillMark.Content = Ui.Mark(18);
        MenuMark.Content = Ui.Mark(17);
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
        App.Host.Layout.Changed += OnLayoutChanged;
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

        // When a click opens Orbit, the app before it is no longer in front, so keep track as the user moves around.
        RememberApp(NativeMethods.GetForegroundWindow());
        _frontHook = NativeMethods.WatchForeground(_frontChanged);
        App.Host.ClipboardWatcher.Attach(source);
        App.Host.ClipboardWatcher.SetEnabled(App.Host.Settings.ClipboardHistory);

        const uint modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        var open = new HotKey(source, 1, modifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.O));
        open.Pressed += Toggle;
        var tools = new HotKey(source, 2, modifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.K));
        tools.Pressed += SearchTools;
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

    /// <summary>Opens Tools, ready to type.</summary>
    public void SearchTools()
    {
        Expand(IslandTab.Tools);
        Tools.StartSearch();
    }

    public void EditTools()
    {
        Expand(IslandTab.Tools);
        Tools.Edit();
    }

    private void Expand(IslandTab? tab, bool activate)
    {
        var wasExpanded = IsExpanded;
        IsExpanded = true;
        if (!wasExpanded)
        {
            ChooseDirection();
            if (_tabButtons.Count == 0) BuildTabs(); // Left until now, so starting in the background stays light.
        }
        _openedByHover = false;
        Visibility = Visibility.Visible;
        Pill.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        var target = tab ?? _tab;
        if (tab is null && App.Host.Settings.ShowGuide) OpenGuide();
        else if (!wasExpanded || target != _tab || Page.Content is GuideView) Show(target);
        if (!wasExpanded) Animate();
        if (!activate) return;
        RememberApp(NativeMethods.GetForegroundWindow());
        Activate();
    }

    /// <summary>Notes the app to go back to. Orbit itself and parts of Windows such as the taskbar don't count.</summary>
    private void RememberApp(IntPtr window)
    {
        if (window != IntPtr.Zero && window != new WindowInteropHelper(this).Handle && !NativeMethods.IsShellSurface(window)) _lastApp = window;
    }

    /// <param name="returnFocus">Give the keyboard back to the app the user was in, so they can keep typing or paste.</param>
    public void Collapse(bool returnFocus = true)
    {
        if (!IsExpanded) return;
        if (returnFocus && IsActive && _lastApp != IntPtr.Zero) NativeMethods.SetForegroundWindow(_lastApp);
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

    private ToolsView Tools => (ToolsView)View(IslandTab.Tools);

    private IslandView View(IslandTab tab)
    {
        if (_views.TryGetValue(tab, out var view)) return view;
        view = tab switch
        {
            IslandTab.Music => new MusicView(),
            IslandTab.Shelf => new ShelfView(),
            IslandTab.Focus => new FocusView(),
            IslandTab.Awake => new AwakeView(),
            IslandTab.Usage => new UsageView(),
            IslandTab.Tools => new ToolsView(this),
            _ => new SettingsView(this),
        };
        if (view is ToolsView tools) tools.Navigated += SelectTab;
        return _views[tab] = view;
    }

    private void Show(IslandTab tab)
    {
        _tab = tab;
        var view = View(tab);
        if (!ReferenceEquals(Page.Content, view)) (Page.Content as IslandView)?.Hidden();
        Page.Content = view;
        TabStrip.Visibility = Visibility.Visible;
        if (IsExpanded) view.Shown();
        SelectTab();
    }

    private void OnLayoutChanged()
    {
        if (_tabButtons.Count > 0) BuildTabs();
    }

    /// <summary>Fills the tab bar in the user's order, with Settings as the gear on the right, as on the Mac.</summary>
    private void BuildTabs()
    {
        Tabs.Children.Clear();
        _tabButtons.Clear();
        var settings = ToolRegistry.Page(IslandTab.Settings).TabId;
        foreach (var id in App.Host.Layout.Tabs.Append(settings))
        {
            var (label, glyph) = ToolRegistry.Tab(id);
            var button = new RadioButton { Tag = glyph, Content = label, GroupName = "Tabs", Style = Ui.Style("TabButton") };
            AutomationProperties.SetName(button, label);
            DockPanel.SetDock(button, id == settings ? Dock.Right : Dock.Left);
            button.Checked += (_, _) => { if (!_selectingTab) ChooseTab(id); };
            _tabButtons[id] = button;
            Tabs.Children.Add(button);
        }
        IconOnly(_tabButtons[settings]);

        // Long names may not all fit, so the widest pinned tools show just their icon.
        var room = Panel.Width - Panel.Padding.Left - Panel.Padding.Right - 8;
        var icon = Width(_tabButtons[settings]);
        MarkSettingsTab(App.Host.Updates.HasNews);
        var needed = _tabButtons.Values.Sum(Width);
        foreach (var button in _tabButtons.Where(t => IsTool(t.Key)).Select(t => t.Value).OrderByDescending(Width).ToList())
        {
            if (needed <= room) break;
            needed -= Width(button) - icon;
            IconOnly(button);
        }
        SelectTab();

        static double Width(RadioButton button)
        {
            button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return button.DesiredSize.Width;
        }

        static void IconOnly(RadioButton button)
        {
            button.ToolTip = button.Content;
            button.Content = null;
        }
    }

    private static bool IsTool(string tabId) => tabId.StartsWith(OrderedIds.ToolPrefix, StringComparison.Ordinal);

    /// <summary>The tab of the open tool, if it has been pinned.</summary>
    private string? PinnedToolTab => _views.ContainsKey(IslandTab.Tools) && Tools.CurrentTool is { } tool
        && _tabButtons.ContainsKey(OrderedIds.ToolPrefix + tool) ? OrderedIds.ToolPrefix + tool : null;

    private void ChooseTab(string id)
    {
        if (IsTool(id))
        {
            Tools.Open(id[OrderedIds.ToolPrefix.Length..], fromTab: true);
            if (_tab != IslandTab.Tools) Show(IslandTab.Tools);
            return;
        }
        var tab = ToolRegistry.Pages.First(p => p.TabId == id).Tab;
        // A pinned tool belongs to its own tab, so the Tools tab goes back to the search page.
        if (tab == IslandTab.Tools && PinnedToolTab is not null) Tools.ShowHome();
        Show(tab);
    }

    /// <summary>Marks the tab for the page on screen, which may have no tab of its own.</summary>
    private void SelectTab()
    {
        var current = _tab == IslandTab.Tools && PinnedToolTab is { } pinned ? pinned : ToolRegistry.Page(_tab).TabId;
        _selectingTab = true;
        foreach (var (id, button) in _tabButtons) button.IsChecked = id == current;
        _selectingTab = false;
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
        if (_tabButtons.Count > 0) MarkSettingsTab(show);
    }

    /// <summary>Puts a dot beside the gear while there's a newer version. The tab bar can be rebuilt at any time.</summary>
    private void MarkSettingsTab(bool show)
    {
        var settings = _tabButtons[ToolRegistry.Page(IslandTab.Settings).TabId];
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
        Item("Search tools", SearchTools, "Ctrl+Alt+K");
        foreach (var page in ToolRegistry.PagesWithoutTabs(App.Host.Layout.Tabs)) Item(page.Name, () => Expand(page.Tab));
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
        else if (Page.Content is SettingsView { InReview: true } settings) settings.CloseReview();
        else if (Page.Content is not ToolsView tools || !tools.StepBack()) Collapse();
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
        App.Host.Layout.Changed -= OnLayoutChanged;
        foreach (var key in _hotKeys) key.Dispose();
        NativeMethods.UnhookWinEvent(_frontHook);
    }
}
