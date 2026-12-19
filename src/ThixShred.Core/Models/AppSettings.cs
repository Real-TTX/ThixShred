namespace ThixShred.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The setting "Sprache": null = like the system, "de" or "en" (MatDesktop's MatLanguage; takes effect at the next start).</summary>
    public string? Language { get; init; }

    // ---- Erasing --------------------------------------------------------------------------------------------------

    /// <summary>How many disks are erased at once; the others wait in the queue. 0: all of them.</summary>
    public int MaximumAtOnce { get; init; }

    /// <summary>A hard disk rests from this temperature on (degrees Celsius) until it has cooled down; 0: never.</summary>
    public int RestAt { get; init; } = 60;

    /// <summary>The disks nobody can choose by mistake (<see cref="DiskDevice.Key"/>).</summary>
    public IReadOnlyList<string> ProtectedDisks { get; init; } = [];

    /// <summary>The method and verification chosen last.</summary>
    public WipeMethodId Method { get; init; } = WipeMethodId.Zeros;

    public Verification Verification { get; init; } = Verification.Sample;

    /// <summary>Who erases, for the certificate.</summary>
    public string Operator { get; init; } = "";

    /// <summary>The organization that erases, for the certificate.</summary>
    public Party Performer { get; init; } = Party.Nobody;

    /// <summary>Whose disks are erased; one is chosen for every order. Each name once.</summary>
    public IReadOnlyList<Party> Customers { get; init; } = [];

    /// <summary>The name of the customer chosen last; empty: none.</summary>
    public string Customer { get; init; } = "";

    /// <summary>The certificate names the computer (maker, model, serial number, processor).</summary>
    public bool ShowsComputer { get; init; } = true;

    /// <summary>A PDF for every disk the moment it is done, and a list when the queue is.</summary>
    public bool SavesCertificates { get; init; } = true;

    /// <summary>Where the PDFs go; empty: "Löschzertifikate" in the person's documents.</summary>
    public string CertificateFolder { get; init; } = "";

    /// <summary>The connection to MatCloud (only <see cref="Business.CloudService"/>).</summary>
    public CloudSettings Cloud { get; init; } = new();

    /// <summary>A notification when the queue is done or a disk needs the person (also when the window is closed, TRAY-04).</summary>
    public bool NotifyWhenDone { get; init; } = true;

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it). Never while a job runs.</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixShred and a start
    /// in the background shows the window. Off by default: ThixShred is an ordinary program, opened for a pile of disks and closed again.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1180;

    public double WindowHeight { get; init; } = 820;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The queue as tiles (true) or as a list (false); null: tiles as soon as there are many disks.</summary>
    public bool? ShowsTiles { get; init; }

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain).</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud; it stays when the connection is taken away, so it need not be typed again.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The device token, protected for this user (Windows); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    /// <summary>The folder of the certificates in the Drive; 0: not made yet.</summary>
    public long FolderId { get; init; }

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
