using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Dialogs;
using ThixShred.Pages;

[assembly: AvaloniaTestApplication(typeof(ThixShred.Tests.UiTestApp))]

namespace ThixShred.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a person would (choosing disks, the plan with its question, the queue with pausing and the limit, the certificates, protecting a disk, the sections and their keys) and
/// screenshots of every page in light and dark (set THIXSHRED_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README, from the snapshot command).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXSHRED_SCREENSHOTS");

    [AvaloniaFact]
    public void Disks_are_chosen_confirmed_and_erased()
    {
        using var data = new TestData();
        var system = data.Connect("SYS", isSystem: true, model: "System");
        var mounted = data.Connect("SN-1", mountPoint: "E:");
        var second = data.Connect("SN-2");
        var window = Open();
        Assert.Equal("3 Platten angeschlossen", window.StatusLine);
        var page = window.DisksPage;
        Assert.False(page.WipeButton.IsEnabled);
        page.Table.Select([system]);
        Assert.False(page.WipeButton.IsEnabled);
        Click(window, page.SelectAllButton);
        Assert.Equal(["SN-1", "SN-2"], page.Table.SelectedItems.Cast<DiskDevice>().Select(device => device.Serial));
        Click(window, page.WipeButton);

        var plan = Assert.IsType<WipePage>(window.CurrentPage);
        var texts = TextsOf(window);
        Assert.Contains("2 Platten löschen", texts);
        Assert.Contains(texts, text => text.Contains("SN-1", StringComparison.Ordinal));
        Assert.Contains("E: Daten", plan.Volumes.Text, StringComparison.Ordinal);
        Assert.False(plan.StartButton.IsEnabled);
        plan.ConfirmBox.Text = "ja";
        Settle(window);
        Assert.False(plan.StartButton.IsEnabled);
        Assert.Empty(WipeService.Queue);

        plan.Methods.SelectedItem = WipeMethodId.Vsitr;
        plan.VerificationBox.SelectedIndex = (int)Verification.Full;
        plan.NoteBox.Text = "Auftrag 12";
        plan.ConfirmBox.Text = "löschen";
        Settle(window);
        Assert.True(plan.StartButton.IsEnabled);
        Save(window, "plan-confirmed");
        Click(window, plan.StartButton);
        WaitUntil(window, () => WipeService.Queue.Count == 2 && WipeService.Queue.All(job => job.IsFinished));
        Settle(window);

        Assert.IsType<QueuePage>(window.CurrentPage);
        Assert.Equal(2, TextsOf(window).Count(text => text == "Gelöscht"));
        Assert.All(WipeService.Queue, job => Assert.Equal((WipeState.Erased, WipeMethodId.Vsitr, 7, "Auftrag 12"), (job.State, job.Method, job.Passes.Count(pass => pass.Phase == WipePhase.Write), job.Note)));
        Assert.All(new[] { mounted, second }, device => Assert.True(data.Contents[device.Id].Data.AsSpan().IndexOfAnyExcept((byte)0xAA) < 0));
        Assert.NotEqual(0, data.Contents[system.Id].Data.AsSpan().IndexOfAnyExcept((byte)0xAA) + 1);
        Assert.Equal(WipeMethodId.Vsitr, SettingsService.Get().Method);

        // the log has them, and the certificates open
        window.ShowLog();
        Settle(window);
        Assert.Equal(2, window.LogPage.Table.Items.Count);
        Assert.Contains("Ablage im Browser", window.LogPage.CloudText, StringComparison.Ordinal);
        Click(window, window.LogPage.OpenButton);
        Assert.EndsWith(".pdf", Assert.Single(data.Opened), StringComparison.Ordinal);
        Assert.True(new FileInfo(data.Opened[0]).Length > 1000);
        window.ShowDisks();
        Settle(window);
        Assert.Equal(2, TextsOf(window).Count(text => text.StartsWith("Gelöscht, ", StringComparison.Ordinal)));
        window.Close();
    }

    [AvaloniaFact]
    public void The_queue_shows_the_speed_pauses_and_lets_more_disks_run()
    {
        using var data = new TestData();
        SettingsService.Update(settings => settings with { MaximumAtOnce = 2 });
        var devices = Enumerable.Range(1, 5).Select(index => data.Connect($"SN-{index}", megabytes: 64)).ToList();
        var pause = 900;
        foreach (var disk in data.Contents.Values)
        {
            disk.Before = (_, _, _) => Thread.Sleep(Volatile.Read(ref pause)); // a quarter of a minute for each disk: a slow computer must not find them done
        }

        var window = Open();
        Wait(window, WipeService.AddAsync(devices, new WipePlan(WipeMethodId.Zeros, Verification.None)));
        window.ShowQueue();
        var page = window.QueuePage;
        WaitUntil(window, () => WipeService.Summary().Speed > 0);
        WaitUntil(window, () => page.SpeedTile.Value.EndsWith("/s", StringComparison.Ordinal));
        Assert.Equal(("2 laufen", "3 warten"), (page.DisksTile.Value, page.DisksTile.Detail));
        Assert.StartsWith("2 Platten · ", window.StatusLine, StringComparison.Ordinal);
        Assert.Contains(TextsOf(window), text => text.EndsWith(" MB/s", StringComparison.Ordinal) && !text.StartsWith('Ø'));
        Assert.False(page.ShowsTiles);
        Save(window, "queue-running");

        Click(window, page.PauseButton); // without a choice: all
        WaitUntil(window, () => WipeService.Summary().Paused >= 2);
        page.LimitBox.SelectedIndex = 0; // all at once
        Settle(window);
        Assert.Equal(0, SettingsService.Get().MaximumAtOnce);
        WaitUntil(window, () => WipeService.Summary().Waiting == 0);

        Click(window, page.ViewButton);
        Assert.True(page.ShowsTiles && page.Wall.IsVisible && !page.Table.IsVisible);
        Assert.Equal(5, page.Wall.ItemCount);
        Assert.Contains("Angehalten", TextsOf(window));
        page.Wall.SelectedItems!.Add(page.Wall.Items[0]);
        Settle(window);
        Assert.Equal("Fortsetzen", ((IconLabel)page.ContinueButton.Content!).Text);
        page.Wall.SelectedItems.Clear();
        Settle(window);
        Volatile.Write(ref pause, 1);
        Click(window, page.ContinueButton);
        WaitUntil(window, () => WipeService.Queue.All(job => job.IsFinished));
        Settle(window);
        Assert.Equal("100 %", page.DoneTile.Value.Replace('\u00A0', ' '));
        Click(window, page.ClearButton);
        Assert.Empty(WipeService.Queue);
        Assert.Equal(5, WipeService.History.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void The_demo_erases_forty_simulated_disks_at_the_speed_of_real_ones()
    {
        using var data = new TestData();
        SampleData.UseForDemo();
        DiskService.Refresh();
        var window = Open();
        Assert.Contains(TextsOf(window), text => text.StartsWith("Demo: Alle Platten sind simuliert", StringComparison.Ordinal));
        Click(window, window.DisksPage.SelectAllButton);
        Click(window, window.DisksPage.WipeButton);
        var plan = Assert.IsType<WipePage>(window.CurrentPage);
        plan.Methods.SelectedItem = WipeMethodId.Random; // the most work for the processor
        plan.ConfirmBox.Text = WipePage.ConfirmationWord;
        Settle(window);
        Click(window, plan.StartButton);
        WaitUntil(window, () => window.CurrentPage is QueuePage && WipeService.Summary().Running == 40);
        WaitUntil(window, () => WipeService.Summary().Speed > 6e9);
        for (var round = 0; round < 25; round++)
        {
            Settle(window); // the pages keep up while forty disks tell their numbers
        }

        // 12 + 8 disks of 4 TB, 8 of 6 TB, 4 of 16 TB, 5 SATA SSDs, 2 NVMe, a stick: about 11 GB/s together, as the simulated disks allow
        var summary = WipeService.Summary();
        Assert.InRange(summary.Speed, 8e9, 13e9);
        Assert.Equal((40, 0), (summary.Running, summary.Bad));
        Save(window, "demo-forty-disks");
        Click(window, window.QueuePage.PauseButton);
        WaitUntil(window, () => WipeService.Summary().Speed < 1);
        Assert.Equal(40, WipeService.Summary().Paused);
        window.Close();
    }

    [AvaloniaFact]
    public void The_customer_is_chosen_with_the_disks_and_stands_beside_the_confirmation()
    {
        using var data = new TestData();
        var disk = data.Connect("SN-1");
        SettingsService.SaveCustomer(new Party("Stadtwerke", "Am Hafen 3"));
        var window = Open();
        window.ShowPlan([disk]);
        Settle(window);
        var page = Assert.IsType<WipePage>(window.CurrentPage);
        Assert.Equal((0, "Zertifikat ohne Kunde"), (page.CustomerBox.SelectedIndex, page.ForText));
        page.CustomerBox.SelectedIndex = 1;
        Settle(window);
        Assert.Equal("Zertifikat für Stadtwerke", page.ForText);

        // a new one in its dialog: a name that exists already is refused there
        var dialog = new CustomerDialog();
        dialog.Show(window);
        Settle(window);
        dialog.NameBox.Text = "stadtwerke";
        dialog.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Null(dialog.Customer);
        Assert.True(dialog.IsVisible);
        (dialog.NameBox.Text, dialog.AddressBox.Text) = ("Praxis Dr. Klein", "Markt 1");
        dialog.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Markt 1", dialog.Customer?.Address);
        Assert.False(dialog.IsVisible);

        page.ConfirmBox.Text = WipePage.ConfirmationWord;
        Settle(window);
        Click(window, page.StartButton);
        WaitUntil(window, () => WipeService.History.Count == 1);
        Assert.Equal("Am Hafen 3", WipeService.History[0].Customer.Address);

        // the same customer is chosen again the next time, in plain sight
        window.ShowPlan([disk]);
        Settle(window);
        Assert.Equal("Zertifikat für Stadtwerke", ((WipePage)window.CurrentPage!).ForText);
        window.Close();
    }

    [AvaloniaFact]
    public void The_page_of_a_disk_shows_every_smart_value()
    {
        using var data = new TestData();
        var sata = data.Connect("SN-1");
        var dock = data.Connect("SN-2", bus: DiskBus.Usb);
        data.Health[sata.Id] = SampleData.HealthOf(SampleData.Disks[16].Id);
        data.Health[dock.Id] = SampleData.HealthOf(SampleData.Disks[9].Id); // what the dock lets through with rights
        SmartService.ReadForTests = id => id == dock.Id ? new HealthReport() : data.Health.GetValueOrDefault(id) ?? new HealthReport();
        Task.WaitAll(SmartService.RefreshAsync(sata), SmartService.RefreshAsync(dock));
        Assert.Equal(0, data.Helpers); // no question of the system before the window is there
        var window = Open();
        var page = window.DisksPage;
        Assert.Contains("Gut", TextsOf(window));

        // the window is there: the disk in the dock is asked with rights by itself, and the list tells what matters of every disk
        if (!OperatingSystem.IsMacOS())
        {
            WaitUntil(window, () => SmartService.Of(dock) is { WasAskedDirectly: true } && SmartService.Of(sata) is { WasAskedDirectly: true });
            Assert.Equal(1, data.Helpers);
            page.Refresh(); // the list draws itself a moment after the values came, with a timer
            Settle(window);
            Assert.Contains("Auffällig", TextsOf(window));
        }

        Assert.Contains(TextsOf(window), text => text.Contains("Std.", StringComparison.Ordinal));
        page.Table.Select([sata]);
        Click(window, page.DetailsButton);
        var disk = Assert.IsType<DiskPage>(window.CurrentPage);
        Assert.Equal(("Gut", data.Health[sata.Id].Values.Count), (disk.HealthTile.Value, disk.Table.Items.Count));
        Assert.Contains("Unlesbare Sektoren, die warten", TextsOf(window));
        Assert.Contains(TextsOf(window), text => text.StartsWith(OperatingSystem.IsMacOS() ? "SMART-Tabelle der Platte, über Windows" : "SMART-Tabelle der Platte, direkt gefragt", StringComparison.Ordinal));
        Save(window, "disk-smart");

        // an SSD has one tile more
        var ssd = data.Connect("SN-3", model: "Samsung SSD 870 EVO 500GB");
        data.Health[ssd.Id] = SampleData.HealthOf(SampleData.Disks.First(sample => sample is { Bus: DiskBus.Sata, IsSolidState: true }).Id);
        Task.WaitAll(SmartService.RefreshAsync(ssd));
        window.ShowDisk(ssd);
        Settle(window);
        Save(window, "disk-ssd");

        // the dock told everything with rights; on macOS it keeps silent, and the page says why
        window.ShowDisk(dock);
        Settle(window);
        disk = Assert.IsType<DiskPage>(window.CurrentPage);
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal("Unbekannt", disk.HealthTile.Value);
            Assert.Empty(disk.Table.Items);
        }
        else
        {
            Assert.Equal(("Auffällig", data.Health[dock.Id].Values.Count), (disk.HealthTile.Value, disk.Table.Items.Count));
        }

        // a disk that keeps silent even with rights
        var silent = data.Connect("SN-4", bus: DiskBus.Usb);
        data.Health[silent.Id] = new HealthReport();
        Task.WaitAll(SmartService.RefreshAsync(silent));
        window.ShowDisk(silent);
        Settle(window);
        disk = Assert.IsType<DiskPage>(window.CurrentPage);
        Assert.Equal("Unbekannt", disk.HealthTile.Value);
        Assert.Empty(disk.Table.Items);

        window.Close();
    }

    [AvaloniaFact]
    public void Many_disks_are_ticked_without_ctrl()
    {
        using var data = new TestData();
        var disks = Enumerable.Range(1, 4).Select(number => data.Connect($"SN-{number}")).ToList();
        var window = Open();
        var page = window.DisksPage;
        string[] Chosen() => [.. page.Table.SelectedItems.Cast<DiskDevice>().Select(device => device.Serial)];

        Tick(window, BoxOf(page.Table, 0));
        Tick(window, BoxOf(page.Table, 2));
        Assert.Equal(["SN-1", "SN-3"], Chosen());
        Assert.Null(page.Table.CheckAll.IsChecked); // some of them
        Assert.Contains(TextsOf(window), text => text.StartsWith("2 von 4 Platten ausgewählt", StringComparison.Ordinal));
        Assert.True(page.WipeButton.IsEnabled);

        // the box of a row takes it away again, the box above takes all of them
        Tick(window, BoxOf(page.Table, 0));
        Assert.Equal(["SN-3"], Chosen());
        Tick(window, page.Table.CheckAll);
        Assert.Equal(4, Chosen().Length);
        Assert.True(page.Table.CheckAll.IsChecked);
        Tick(window, page.Table.CheckAll);
        Assert.Empty(Chosen());
        Assert.False(page.Table.CheckAll.IsChecked);

        // Ctrl still works, and the boxes say the same
        page.Table.Select([disks[1], disks[3]]);
        Settle(window);
        Assert.Equal([false, true, false, true], Enumerable.Range(0, 4).Select(row => BoxOf(page.Table, row).IsChecked == true));
        Save(window, "disks-ticked");
        window.Close();
    }

    [AvaloniaFact]
    public void A_disk_Windows_holds_back_says_so_and_is_released_from_the_list()
    {
        using var data = new TestData();
        data.Connect("SN-1");
        var held = data.Connect("SN-2", isHeldBack: true);
        var window = Open();
        var page = window.DisksPage;
        Assert.Contains("Platte 2", TextsOf(window));
        Assert.Contains("Steckplatz 2", TextsOf(window));
        Assert.Contains("Schreibgeschützt", TextsOf(window)); // the state of the row
        Assert.True(page.ReleaseButton is { IsVisible: true, IsEnabled: false });

        // erasing it says why not, and offers the way out
        page.Table.Select([held]);
        Settle(window);
        Assert.True(page.ReleaseButton.IsEnabled);
        Click(window, page.WipeButton);
        Assert.Contains("„Schreibschutz aufheben“", page.Message.Text, StringComparison.Ordinal);
        Save(window, "disks-held-back");

        Wait(window, page.ReleaseAsync([held]));
        Assert.Equal("Schreibschutz von 1 Platte aufgehoben.", page.Message.Text);
        Assert.False(page.ReleaseButton.IsVisible);
        Assert.Contains("Testplatte SN-2", Texts.ReleaseQuestion([held]).Replace(" · ", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_disk_that_is_not_erased_completely_says_why_below_the_list()
    {
        using var data = new TestData();
        var bad = data.Connect("SN-BAD");
        var good = data.Connect("SN-GOOD");
        data.Contents[bad.Id].Before = (what, offset, length) =>
        {
            if (what == "read" && offset <= 8 << 20 && offset + length > 8 << 20)
            {
                throw new IOException("CRC error");
            }
        };
        data.Health[bad.Id] = new HealthReport { PowerOnHours = 92_084, PendingSectors = 6 }.Judge();
        var window = Open();
        Wait(window, WipeService.AddAsync([bad, good], new WipePlan(WipeMethodId.Zeros, Verification.Full)));
        window.ShowQueue();
        WaitUntil(window, () => WipeService.History.Count == 2);
        Settle(window);
        var queue = window.QueuePage;
        Assert.False(queue.Reason.IsVisible);
        queue.Table.Select([queue.Table.Items.Cast<QueueRow>().Single(row => row.Job.Serial == "SN-BAD")]);
        Settle(window);
        Assert.True(queue.Reason.IsVisible);
        Assert.StartsWith("4,00 KB ließen sich nicht zurücklesen. Die Platte meldet selbst 6 defekte Sektoren.", queue.Reason.Text, StringComparison.Ordinal);
        Assert.Contains("Alles zurücklesen", queue.Reason.Text, StringComparison.Ordinal);
        Save(window, "queue-incomplete");
        queue.Table.Select([queue.Table.Items.Cast<QueueRow>().Single(row => row.Job.Serial == "SN-GOOD")]);
        Settle(window);
        Assert.False(queue.Reason.IsVisible);

        window.ShowLog();
        Settle(window);
        var log = window.LogPage;
        log.Table.Select([log.Table.Items.Cast<WipeJob>().Single(job => job.Serial == "SN-BAD")]);
        Settle(window);
        Assert.Equal((true, true), (log.Reason.IsVisible, log.Reason.Text?.Contains("Alles zurücklesen", StringComparison.Ordinal)));
        Save(window, "log-incomplete");
        log.Table.Select([]);
        Settle(window);
        Assert.False(log.Reason.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_protected_disk_cannot_be_chosen_for_erasing()
    {
        using var data = new TestData();
        var device = data.Connect("MINE");
        var window = Open();
        var page = window.DisksPage;
        page.Table.Select([device]);
        Click(window, page.ProtectButton);
        Assert.True(DiskService.IsProtected(device));
        Assert.Contains("Geschützt", TextsOf(window));
        page.Table.Select(page.Table.Items);
        Assert.False(page.WipeButton.IsEnabled);
        Assert.Equal("Schutz aufheben", ((IconLabel)page.ProtectButton.Content!).Text);
        Click(window, page.ProtectButton);
        Assert.False(DiskService.IsProtected(device));
        Assert.True(page.WipeButton.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void An_ssd_is_offered_to_erase_itself_and_the_others_get_a_hint()
    {
        using var data = new TestData();
        var ssd = data.Connect("SSD", bus: DiskBus.Nvme, isSolidState: true);
        var sata = data.Connect("SATA-SSD", isSolidState: true);
        var window = Open();
        window.ShowPlan([ssd]);
        Settle(window);
        var plan = Assert.IsType<WipePage>(window.CurrentPage);
        Assert.Equal(WipeMethodId.Firmware, plan.Methods.SelectedItem);
        Assert.False(plan.Hint.IsVisible);
        plan.Methods.SelectedItem = WipeMethodId.Zeros;
        Settle(window);
        Assert.Contains("Reserve", plan.Hint.Text, StringComparison.Ordinal);
        window.ShowPlan([ssd, sata]);
        Settle(window);
        Assert.DoesNotContain(WipeMethodId.Firmware, Assert.IsType<WipePage>(window.CurrentPage).Methods.Items.Cast<WipeMethodId>());
        window.Close();
    }

    [AvaloniaFact]
    public void The_certificate_says_what_was_reached_and_nothing_more()
    {
        using var data = new TestData();
        var jobs = SampleData.Jobs().Select(sample => sample.Job).Where(job => job.IsFinished).ToList();
        using (var all = Reports.CertificateSheet.Create(jobs))
        {
            Assert.True(all.Count > jobs.Count * 2, $"{all.Count} pages"); // the list, and two or more for each
            Assert.Contains("9 Platten, davon 8 gelöscht und 1 nicht gelöscht.", all.Texts);
        }

        using (var good = Reports.CertificateSheet.Create([jobs.First(job => job is { State: WipeState.Erased, Method: WipeMethodId.Dod })]))
        {
            Assert.InRange(good.Count, 5, OperatingSystem.IsLinux() ? 6 : 5); // Linux has no Segoe UI: its font is wider
            Assert.Contains("Löschzertifikat", good.Texts);
            Assert.Contains("GELÖSCHT", good.Texts);
            Assert.Contains(good.Texts, text => text.StartsWith("Nr. TS-", StringComparison.Ordinal));
            Assert.Contains("Clear nach NIST SP 800-88", good.Texts);
            Assert.Contains("Berger IT-Service", good.Texts);
            Assert.Contains("SMART-Werte vorher und nachher", good.Texts);
            Assert.Contains(good.Texts, text => text.EndsWith("an einer Stichprobe von 10 % geprüft.", StringComparison.Ordinal));
            Assert.DoesNotContain("Grenzen des Überschreibens", good.Texts);
        }

        using (var itself = Reports.CertificateSheet.Create([jobs.First(job => job.Method == WipeMethodId.Firmware)]))
        {
            Assert.Contains("Purge nach NIST SP 800-88", itself.Texts);
        }

        using (var bad = Reports.CertificateSheet.Create([jobs.Single(job => job.State == WipeState.Incomplete)]))
        {
            Assert.Contains(bad.Texts, text => text.StartsWith("Dieser Datenträger ist NICHT sicher gelöscht.", StringComparison.Ordinal));
            Assert.DoesNotContain("Löschzertifikat", bad.Texts);
            Assert.DoesNotContain("GELÖSCHT", bad.Texts);
            Assert.DoesNotContain(bad.Texts, text => text.Contains("Clear nach", StringComparison.Ordinal));
            Assert.Contains("Nicht überschriebene Stellen", bad.Texts);
        }

        // the table for a spreadsheet: one line each, a note that looks like a formula stays text
        var path = Path.Combine(data.Folder, "log.csv");
        LogPage.SaveCsv([jobs[0] with { Note = "=1+1", Operator = "A;B" }], path);
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Contains(";'=1+1;\"A;B\";", lines[1], StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        DiskService.ListForTests = () => SampleData.Disks;
        DiskService.Refresh();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            Assert.IsType<DisksPage>(window.CurrentPage);
            Assert.Equal("42 Platten angeschlossen", window.StatusLine);
            foreach (var (key, page, name) in new (PhysicalKey Key, Type Page, string Name)[]
                     {
                         (PhysicalKey.Digit2, typeof(QueuePage), "queue"), (PhysicalKey.Digit3, typeof(LogPage), "log"), (PhysicalKey.Comma, typeof(SettingsPage), "settings"), (PhysicalKey.Digit1, typeof(DisksPage), "disks"),
                     })
            {
                window.KeyPressQwerty(key, CommandModifier);
                Settle(window, waitLonger: true);
                Assert.IsType(page, window.CurrentPage);
                Save(window, $"{name}-{theme}");
            }

            Assert.Equal(42, window.DisksPage.Table.Items.Count);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            Settle(window);
            Assert.True(window.IsSidebarCollapsed);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen
        Assert.Equal((1180, 820), PictureSize(folder, "main-disks-dark.png"));
        Assert.Contains("main-queue-light.png", report.Written);
        Assert.Contains("certificate-light.png", report.Written);
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version and computer name run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_ThixShred_in_the_title_bar_on_About_and_in_the_setup()
    {
        // "Thix" and the name in the accent: one word mark everywhere (no name of another app left over from a template)
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["ThixShred"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["ThixShred", "ThixShred"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.ThixShredSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixShred", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["ThixShred"], WordMarks(setup));
            setup.Close();
        }
    }

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        Assert.Equal(expected, window.Sidebar.VersionText);
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixShredSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixShred", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixShred()
    {
        using var data = new TestData();
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (an ordinary program): no icon, the X ends ThixShred instead of hiding into a tray that is not there
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            window.ShowSettings();
            Settle(window);
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixShred", page.TrayRow.Description);
            page.TraySwitch.IsChecked = true;
            Settle(window);
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends ThixShred
            window.ShowFromTray();
            Settle(window);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
            window.IsExiting = true;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        using var tray = new Tray.TrayIcon(App.Instance);
        var roles = tray.Menu.Build().Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, ThixShred's own items, Settings and the log folder, Quit last; no Uninstall.
        Assert.Equal(
            [MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator],
            roles.Take(5));
        Assert.Equal([MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit], roles.TakeLast(4));
        var entries = tray.Menu.Build();
        Assert.Equal($"ThixShred {AppInfo.Version}", entries[0].Text);
        Assert.Equal("ThixShred öffnen", entries[3].Text);
        Assert.Equal(["Platten", "Warteschlange", "Zertifikate"], entries.Where(entry => entry.Role == MatTrayRole.Own).Select(entry => entry.Text));
        Assert.Equal(MatState.Running, Tray.TrayIcon.State);
        Assert.Equal("Beenden", entries[^1].Text);

        // An update waiting adds "Update installieren …" before the separator above Quit.
        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value ThixShred gives is its accent (App.Accent).
        var source = Path.Combine(Repository.Root, "src", "ThixShred");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/ThixShred there) and never edited here: every
        // file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "ThixShred", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 900, WindowHeight = 600 });
        var window = new MainWindow();
        window.ShowFromTray();
        Settle(window);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((900d, 600d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1000;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1000d, 600d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(defaults.WindowWidth * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Thix".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    /// <summary>Every text a person reads in the window.</summary>
    private static List<string> TextsOf(Window window) => [.. Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Where(IsShown).Select(text => text.Text ?? "")];

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1180, double height = 820)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>A box clicked with the mouse, as a person would (raising Click would not tick it).</summary>
    private static void Tick(Window window, CheckBox box)
    {
        Assert.True(box.IsEffectivelyEnabled);
        var center = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window) ?? throw new InvalidOperationException("The box is not in the window.");
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Settle(window);
    }

    private static CheckBox BoxOf(DataTable table, int row) =>
        table.List.ContainerFromIndex(row)?.GetVisualDescendants().OfType<CheckBox>().First() ?? throw new InvalidOperationException($"Row {row} is not shown.");

    private static void Click(Window window, Button button)
    {
        Assert.True(button.IsEffectivelyEnabled, (button.Content as IconLabel)?.Text);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher runs (its continuations come back here), at most a minute.</summary>
    private static void Wait(Window window, Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Settle(window);
        }

        task.GetAwaiter().GetResult();
        Settle(window);
    }

    /// <summary>Runs the dispatcher until the condition holds (background work), at most half a minute.</summary>
    /// <summary>Fails with the words of the condition when it does not become true: a wait that ends in silence only shows up somewhere else.</summary>
    private static void WaitUntil(Window window, Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string what = "")
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(45), "Not so after 45 s: " + what);
            Settle(window);
        }
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>The control and every logical parent are visible (IsEffectivelyVisible lags behind for a control that was never laid out).</summary>
    private static bool IsShown(Control control) =>
        control.IsVisible && control.GetLogicalAncestors().OfType<Control>().All(parent => parent.IsVisible);

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
