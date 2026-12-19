using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;

namespace ThixShred.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixShred 1.0.0", the state in words, "ThixShred öffnen", ThixShred's own items (Platten, Warteschlange,
/// Zertifikate), "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one waits, "Beenden". The state is the dot of the icon: ready green,
/// amber while disks are being erased.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private int _refreshPosted;
    private int _lastPercent = -1;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _ = _app.RequestExitAsync())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        DiskService.Changed += OnChanged;
        WipeService.Changed += OnChanged;
        WipeService.ProgressChanged += OnProgress;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: amber while disks are being erased, else ready.</summary>
    public static MatState State => WipeService.IsBusy ? MatState.Waiting : MatState.Running;

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixShred/Assets/tray-macos.png" : "avares://ThixShred/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixShred's own (TRAY-04: the queue is done, also with the window closed); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        DiskService.Changed -= OnChanged;
        WipeService.Changed -= OnChanged;
        WipeService.ProgressChanged -= OnProgress;
        _tray.Dispose();
    }

    private void OnChanged(object? sender, EventArgs e) => PostRefresh();

    private void OnProgress(object? sender, EventArgs e) => ShowPercent((int)(WipeService.Summary().Fraction * 100));

    /// <summary>The progress changes the tooltip only every whole percent.</summary>
    private void ShowPercent(int percent)
    {
        if (percent != _lastPercent)
        {
            _lastPercent = percent;
            PostRefresh();
        }
    }

    /// <summary>Something changed (any thread): the menu and the icon follow, once for many changes in a row.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, ThixShred's own items and whether an update waits.</summary>
    private void Update()
    {
        _menu.State = State;
        var connected = DiskService.Connected.Count;
        _menu.TooltipText = WipeService.IsBusy ? MainWindow.Describe(WipeService.Summary())
            : connected == 0 ? T("Bereit, keine Platte angeschlossen", "Ready, no disk connected") : F("Bereit, {0} angeschlossen", "Ready, {0} connected", Texts.Disks(connected));
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        _menu.AddOwn(T("Platten", "Disks"), () => _app.ShowMainWindow(window => window.ShowDisks()));
        _menu.AddOwn(T("Warteschlange", "Queue"), () => _app.ShowMainWindow(window => window.ShowQueue()));
        _menu.AddOwn(T("Zertifikate", "Certificates"), () => _app.ShowMainWindow(window => window.ShowLog()));
    }
}
