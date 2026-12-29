using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Platform;
using ThixShred.Pages;

namespace ThixShred;

/// <summary>
/// The main window: Platten (with the plan for the chosen ones), Warteschlange, Zertifikate, the settings and About in one window (DESK-03/04). The middle of the title bar shows how many disks are being
/// erased, how fast and how far, or the disks connected. With "Anwendung ins Tray minimieren" (TrayBehavior) closing the window only hides it; without it closing ends ThixShred like "Beenden".
/// Keys: Ctrl/Cmd+1 … 3 the sections, +, settings, +B fold the menu, F5 refresh.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly Lazy<DisksPage> _disks = new(() => new DisksPage());
    private readonly Lazy<QueuePage> _queue = new(() => new QueuePage());
    private readonly Lazy<LogPage> _log = new(() => new LogPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly MatNavItem _navDisks;
    private readonly MatNavItem _navQueue;
    private readonly MatNavItem _navLog;
    private readonly MatNavItem _navSettings;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        DemoBar.IsVisible = SampleData.IsDemo;
        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navDisks = new MatNavItem("hard-drive", T("Platten", "Disks"), $"{command}+1");
        _navQueue = new MatNavItem("list", T("Warteschlange", "Queue"), $"{command}+2");
        _navLog = new MatNavItem("file-text", T("Zertifikate", "Certificates"), $"{command}+3");
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Items.AddRange([_navDisks, _navQueue, _navLog]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        StatusButton.Click += (_, _) =>
        {
            if (WipeService.Queue.Any(job => !job.IsFinished))
            {
                ShowQueue();
            }
            else
            {
                ShowDisks();
            }
        };
        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        DiskService.Changed += (_, _) => Ui.Post(RefreshStatus);
        WipeService.Changed += (_, _) => Ui.Post(RefreshStatus);
        WipeService.ProgressChanged += (_, _) => Ui.Post(RefreshStatus);
        ApplySidebar();
        RefreshStatus();
        ShowDisks();

        // the person sees the window: from now on a disk that keeps something back is asked with administrator rights (never out of the tray at the start of Windows)
        Opened += (_, _) => SmartService.AskWithRights();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    /// <summary>The words in the middle of the title bar (tests).</summary>
    public string StatusLine => StatusText.Text ?? "";

    public DisksPage DisksPage => _disks.Value;

    public QueuePage QueuePage => _queue.Value;

    public LogPage LogPage => _log.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        var wasHidden = !IsVisible;
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (wasHidden && PageHost.Content is IShredPage page)
        {
            page.Refresh();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    public void ShowDisks() => Select(_navDisks, _disks.Value);

    /// <summary>One disk with its SMART values.</summary>
    public void ShowDisk(DiskDevice device) => Select(_navDisks, new DiskPage(device));

    /// <summary>How these disks are erased; nothing happens before the person confirms it there.</summary>
    public void ShowPlan(IReadOnlyList<DiskDevice> devices) => Select(_navDisks, new WipePage(devices));

    public void ShowQueue() => Select(_navQueue, _queue.Value);

    public void ShowLog() => Select(_navLog, _log.Value);

    public void ShowSettings(string? tab = null)
    {
        Select(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        PageHost.Content = _about.Value;
    }

    /// <summary>The person closes the window. Not so when ThixShred ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixShred keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then
        // it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixShred ("Anwendung ins Tray minimieren" is off); App ends it like "Beenden" (asking while a
    /// job runs). Tests listen here instead of ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixShred ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private void Select(MatNavItem item, Control page)
    {
        Sidebar.Select(item);
        PageHost.Content = page;
        if (page is IShredPage shredPage)
        {
            shredPage.Refresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e.Key == Key.F5 && PageHost.Content is IShredPage page)
        {
            e.Handled = true;
            page.Refresh();
            return;
        }

        if (!e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            return;
        }

        Action? show = e.Key switch
        {
            Key.D1 => ShowDisks,
            Key.D2 => ShowQueue,
            Key.D3 => ShowLog,
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            _ => null,
        };
        if (show is not null)
        {
            e.Handled = true;
            show();
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else if (item == _navQueue)
        {
            ShowQueue();
        }
        else if (item == _navLog)
        {
            ShowLog();
        }
        else
        {
            ShowDisks();
        }
    }

    // ---- The middle of the title bar ------------------------------------------------------------------------------------

    /// <summary>"12 Platten · 2,31 GB/s · 45 %".</summary>
    internal static string Describe(QueueSummary summary) => string.Join(" · ", new[]
    {
        summary.Running > 0 ? Texts.Disks(summary.Running) : T("Angehalten", "Paused"), summary.Speed > 0 ? Texts.Speed(summary.Speed) : "", Texts.Percent(summary.Fraction),
    }.Where(part => part.Length > 0));

    /// <summary>The disks that are being erased with their speed and progress, else the disks connected.</summary>
    private void RefreshStatus()
    {
        var summary = WipeService.Summary();
        var isBusy = summary.Running + summary.Paused > 0;
        StatusProgress.IsVisible = isBusy;
        if (isBusy)
        {
            StatusIcon.Icon = "activity";
            StatusText.Text = Describe(summary);
            StatusProgress.Value = summary.Fraction;
            Title = $"{Texts.Percent(summary.Fraction)} – ThixShred";
        }
        else
        {
            var connected = DiskService.Connected.Count;
            StatusIcon.Icon = "hard-drive";
            StatusText.Text = connected == 0 ? T("Keine Platte angeschlossen", "No disk connected") : F("{0} angeschlossen", "{0} connected", Texts.Disks(connected));
            Title = "ThixShred";
        }

        AutomationProperties.SetName(StatusButton, StatusText.Text);
    }

    private void ApplySidebar() => Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
}

/// <summary>A page of the window: shown again (switching to it, F5, back from the tray) it reads what it shows anew.</summary>
public interface IShredPage
{
    void Refresh();
}
