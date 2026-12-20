using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using Avalonia.Threading;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Infrastructure.Disks;
using ThixShred.Core.Models;
using ThixShred.Core.Wiping;
using ThixShred.Reports;

namespace ThixShred;

/// <summary>
/// "ThixShred.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could
/// break silently: JSON of settings and update manifest, SQLite and the jobs, the helper process with its pipe erasing a disk in memory (one that is fine, one with a defect), the random data, the
/// certificate as a PDF (Skia), Windows shortcuts (COM), the disks of this computer (only asking) and the windows of the app. It runs in a fresh temporary data folder (Program sets it), never opens a
/// real disk, writes a report and ends with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"ThixShred {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        DiskService.ListForTests = () => [];

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { NotifyWhenDone = false, Theme = ThemeChoice.Dark });
            SettingsStore.Reset();
            Ensure(SettingsService.Get() is { NotifyWhenDone: false, Theme: ThemeChoice.Dark }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixShredSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixShredSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixShredSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("random data: the processor and the library agree", () =>
        {
            using var stream = new RandomStream([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]);
            byte[] direct = new byte[4096], portable = new byte[4096];
            stream.Fill(direct, 1L << 40);
            stream.FillPortable(portable, 1L << 40);
            Ensure(direct.AsSpan().SequenceEqual(portable), "other bytes");
            return Task.FromResult("");
        });

        await Check("two disks in memory are erased through the pipe, one has a defect", async () =>
        {
            DiskDevice[] devices = [Device(1, "SN-1"), Device(2, "SN-2")];
            var disks = devices.ToDictionary(device => device.Id, device => new MemoryDisk(device.Size, device.Number == 2 ? 5 * 1024 * 1024 : -1));
            DiskService.ListForTests = () => devices;
            DiskService.Refresh();
            ElevatedHelper.ServeForTests = pipe => WiperHost.Serve(pipe, () => devices, (device, _) => disks[device.Id], _ => new HealthReport { Temperature = 30, PowerOnHours = 1 }.Judge());
            var done = new TaskCompletionSource<QueueSummary>();
            WipeService.QueueEnded += (_, summary) => done.TrySetResult(summary);
            await WipeService.AddAsync(devices, new WipePlan(WipeMethodId.Dod, Verification.Full, "self test"));
            var summary = await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
            Ensure(summary is { Erased: 1, Bad: 1 }, $"{summary.Erased} erased, {summary.Bad} bad");
            WipeService.Reset(); // the jobs come back from the database
            ShredStore.Close();
            var history = WipeService.History;
            Ensure(history.Count == 2 && history.Single(job => job.Serial == "SN-2") is { State: WipeState.Incomplete, UnwrittenBytes: 4096 }, "the log is not whole");
            using var pages = CertificateSheet.Create(history);
            using var pdf = new MemoryStream();
            pages.Write(pdf, CertificateSheet.Title);
            Ensure(pages.Count >= 3 && Encoding.ASCII.GetString(pdf.ToArray(), 0, 5) == "%PDF-", "no PDF written");
            ElevatedHelper.ServeForTests = null;
            return Texts.Speed(history[0].AverageSpeed);

            static DiskDevice Device(int number, string serial) => new() { Id = $"memory{number}", Number = number, Model = "Test", Serial = serial, Size = 24 * 1024 * 1024, Bus = DiskBus.Sata };
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixShred.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });

            await Check("disks of this computer (only asking)", () =>
            {
                var disks = SystemDisks.List();
                Ensure(disks.Count > 0 && disks.Any(disk => disk.IsSystem), "no system disk found");
                var told = disks.Count(disk => SystemDisks.ReadHealth(disk.Id, mayAskDirectly: false).Verdict != DiskHealth.Unknown);
                return Task.FromResult($"{disks.Count} disks, {disks.Count(disk => disk.Serial.Length > 0)} with a serial number, {told} with SMART values");
            });
        }

        await Check("windows and bindings", async () =>
        {
            DiskService.ListForTests = () => SampleData.Disks;
            DiskService.Refresh();
            ElevatedHelper.DeclineForTests = () => true; // the window never starts the real helper process in the self test
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            Ensure(window.DisksPage.Table.Items.Count == SampleData.Disks.Count, "disks not listed");
            window.ShowPlan([.. SampleData.Disks.Skip(2)]);
            await Settle();
            WipeService.ShowSample(SampleData.Jobs());
            window.ShowQueue();
            await Settle();
            Ensure(window.QueuePage.Table.Items.Count == SampleData.Disks.Count - 2, "queue not listed");
            window.ShowLog();
            await Settle();
            Ensure(window.LogPage.Table.Items.Count == 9, "log not listed");
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixShredSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        DiskService.ListForTests = null;
        WipeService.Reset();
        ShredStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
