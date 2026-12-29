using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Core.Platform;
using ThixShred.Core.Wiping;

namespace ThixShred;

/// <summary>
/// "ThixShred --snapshot &lt;folder&gt;": draws the windows of ThixShred into PNG files without a screen (Avalonia headless
/// with Skia, the real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the
/// pictures of the design system and of docs/images, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the sample
/// disks (SampleData), a pinned clock, version 1.0.0 on the release channel and a fixed computer name: no real disk, tray icon, registry value, network or
/// update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en": the English pictures (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 30 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 30, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixShred";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixShred";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-disks", "main-disk", "main-disk-nvme", "main-plan", "main-plan-ssd", "main-queue", "main-queue-list", "main-log", "main-settings", "main-wiping", "main-certificates", "main-connections", "main-about", "main-folded", "certificate", "certificate-plain", "certificate-record", "certificate-curves", "certificate-smart", "certificate-computer", "certificate-list", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-macos.png",
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixShred {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        WipeService.Reset();
        ShredStore.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            DiskService.Refresh();
            DiskService.Protect([SampleData.Protected], true);
            foreach (var disk in SampleData.Disks)
            {
                SmartService.KeepForSnapshots(disk, SampleData.HealthOf(disk.Id));
            }

            SettingsService.Update(settings => settings with
            {
                // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
                Language = MatDesktop.MatLanguage.Setting,
                Customers = [SampleData.Customer], Customer = SampleData.Customer.Name,
            });
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderCertificate(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixShredSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixShredSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport(F("Installiere ThixShred nach {0}", "Installing ThixShred to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Autostart bei der Windows-Anmeldung eingerichtet", "Autostart at Windows sign-in set up"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;
        Settle(window, waitLonger: true);

        var disks = DiskService.Connected;
        foreach (var (name, show) in new (string, Action)[]
                 {
                     ("disks", () =>
                     {
                         window.ShowDisks();
                         window.DisksPage.Table.Select([.. disks.Skip(2).Take(7)]);
                     }),
                     ("disk", () => window.ShowDisk(disks[16])),
                     ("disk-nvme", () => window.ShowDisk(disks[39])),
                     ("plan", () =>
                     {
                         window.ShowPlan([.. disks.Skip(2)]);
                         ((Pages.WipePage)window.CurrentPage!).NoteBox.Text = T("Auftrag 2026-118", "Order 2026-118");
                     }),
                     ("plan-ssd", () => window.ShowPlan([.. disks.Where(disk => disk is { Bus: DiskBus.Nvme, IsSystem: false })])),
                     ("queue", () =>
                     {
                         window.DisksPage.Table.Select([]);
                         WipeService.ShowSample(SampleData.Jobs());
                         window.ShowQueue();
                     }),
                     ("queue-list", () => window.QueuePage.ViewButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent))),
                     ("log", () =>
                     {
                         SettingsService.Remember(settings => settings with { ShowsTiles = null });
                         window.ShowLog();
                     }),
                     ("settings", () => window.ShowSettings(Pages.SettingsPage.GeneralTab)),
                     ("wiping", () => window.ShowSettings(Pages.SettingsPage.WipingTab)),
                     ("certificates", () =>
                     {
                         window.ShowSettings(Pages.SettingsPage.CertificatesTab);
                         var page = window.SettingsPage;
                         var us = SampleData.Performer;
                         (page.OrganizationBox.Text, page.AddressBox.Text, page.ContactBox.Text, page.PhoneBox.Text, page.OperatorBox.Text) = (us.Name, us.Address, us.Contact, us.Phone, "Anna Berger");
                         page.FolderRow.Description = (OperatingSystem.IsMacOS() ? "/Users/anna/Documents/" : OperatingSystem.IsLinux() ? "/home/anna/Documents/" : @"C:\Users\Anna\Documents\") + AppInfo.ProductName;
                     }),
                     ("connections", () => window.ShowSettings(Pages.SettingsPage.ConnectionsTab)),
                 })
        {
            show();
            Settle(window, waitLonger: true);
            Save(window, folder, $"main-{name}-{theme}.png", report);
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (Pages.AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixShred" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowQueue();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);
        WipeService.ShowSample([]);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>The certificate of one disk, as it comes out of the printer (paper is white in both themes).</summary>
    private static void RenderCertificate(string folder, string theme, SnapshotReport report)
    {
        using (var list = Reports.CertificateSheet.Create([.. SampleData.Jobs().Select(sample => sample.Job).Where(finished => finished.HasCertificate)]))
        {
            using var first = list.Picture(0, 1.4f);
            first.Save(Path.Combine(folder, $"certificate-list-{theme}.png"));
            report.Written.Add($"certificate-list-{theme}.png");
        }

        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        using var pages = Reports.CertificateSheet.Create([job]);
        foreach (var (page, name) in new[] { (0, "certificate"), (1, "certificate-record"), (2, "certificate-curves"), (3, "certificate-smart"), (4, "certificate-computer") })
        {
            using var picture = pages.Picture(page, 1.4f);
            picture.Save(Path.Combine(folder, $"{name}-{theme}.png"));
            report.Written.Add($"{name}-{theme}.png");
        }

        // nobody given who erases and for whom: only the erasure
        using var plain = Reports.CertificateSheet.Create([job with { Performer = Party.Nobody, Customer = Party.Nobody, Operator = "", Note = "" }]);
        using var only = plain.Picture(0, 1.4f);
        only.Save(Path.Combine(folder, $"certificate-plain-{theme}.png"));
        report.Written.Add($"certificate-plain-{theme}.png");
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show(T("Warteschlange fertig", "Queue finished"), F("{0} gelöscht.", "{0} erased.", Texts.Disks(40)));
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the green dot – and on macOS the template image.</summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            var name = $"tray-icon-{platform}.png";
            using var mark = Tray.TrayIcon.Mark(template);
            File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, MatState.Running, template));
            report.Written.Add(name);
        }
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        // "using" keeps the bitmap alive until Skia has encoded it (otherwise the finalizer may free its pixels mid-encode) and frees it right after
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        DiskService.ListForTests = () => SampleData.PictureDisks;
        SmartService.ReadForTests = SampleData.HealthOf;
        ElevatedHelper.DeclineForTests = () => true; // the window never starts the real helper process here
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        return new Restore(() =>
        {
            ElevatedHelper.DeclineForTests = null;
            ProcessRunner.ForTests = null;
            DiskService.ListForTests = null;
            SmartService.ReadForTests = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixShred --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
