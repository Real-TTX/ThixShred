using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace ThixShred;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application, the helper process that erases the disks and - on Windows - its setup.
    /// The application ends through "Beenden" (tray / menu bar) – when its window closes only with "Anwendung ins Tray minimieren" off
    /// (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // The helper process (started by the app with administrator rights): no window, no data folder. It erases what the app tells it to and ends with the app.
        if (args is [ThixShred.Core.Wiping.WiperHost.Argument, var pipe])
        {
            return ThixShred.Core.Wiping.WiperHost.Run(pipe);
        }

        // First of all: no error ends ThixShred without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        ThixShred.Core.Infrastructure.ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(ThixShred.Core.Infrastructure.AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "thixshred-snapshot" : "thixshred-self-test", Guid.NewGuid().ToString("N")));
        }

        // The demo is an instance of its own: simulated disks, its own queue and log.
        if (args.Contains(ThixShred.Core.Business.SampleData.DemoArgument))
        {
            Environment.SetEnvironmentVariable(ThixShred.Core.Infrastructure.AppPaths.DataDirectoryVariable, Path.Combine(Path.GetTempPath(), "thixshred-demo"));
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off: an ordinary app in the Dock.
            // macOS: DisableDefaultApplicationMenuItems leaves out Avalonia's English items of the menu of the program, MatAppMenu gives it its own in German
            // (ausblenden, beenden …); not UseMatAppMenu(): Avalonia keeps only the last options of a type
            .With(new MacOSPlatformOptions { ShowInDock = !ThixShred.Core.Business.SettingsService.Get().MinimizeToTray, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
