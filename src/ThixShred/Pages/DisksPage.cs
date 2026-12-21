using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Models;
using ThixShred.Dialogs;

namespace ThixShred.Pages;

/// <summary>
/// "Platten" (the start): every disk at the computer with what matters of its health. One or many are ticked and erased ("Löschen …" opens <see cref="WipePage"/>); a disk that must never be erased is
/// protected here. The disk of the system can be seen, but never chosen for anything.
/// </summary>
public sealed class DisksPage : UserControl, IShredPage
{
    private readonly ListToolbar _toolbar = new(T("Modell, Seriennummer, Platz", "Model, serial number, slot"),
        [T("Alle", "All"), T("Löschbar", "Can be erased"), T("Geschützt", "Protected"), T("In der Warteschlange", "In the queue")],
        [T("Nach Nummer", "By number"), T("Nach Steckplatz", "By slot"), T("Nach Modell", "By model"), T("Nach Größe", "By size"), T("Nach Zustand", "By health")]);

    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _wipe = PageLayout.Primary("trash", T("Löschen …", "Erase …"));
    private readonly Button _details = PageLayout.Button("activity", T("SMART-Werte", "SMART values"));
    private readonly Button _all = PageLayout.Button("check-square", T("Alle löschbaren auswählen", "Select all that can be erased"));
    private int _isShowPosted;
    private readonly Button _protect = PageLayout.Button("shield", T("Schützen", "Protect"));
    private readonly Button _release = PageLayout.Button("lock", T("Schreibschutz aufheben …", "Remove write protection …"));
    private bool _isReleasing;

    public DisksPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Platte", "Disk"), new GridLength(1, GridUnitType.Star), row => Look.DiskName(((DiskDevice)row).Model, ((DiskDevice)row).Serial, DiskService.WhyNot((DiskDevice)row) is null)),
            new TableColumn(T("Steckplatz", "Slot"), new GridLength(88), row => Look.DiskNumber(Texts.Number((DiskDevice)row), Texts.Slot((DiskDevice)row), Texts.NumberHint((DiskDevice)row))),
            new TableColumn(T("Größe", "Size"), new GridLength(74), row => Look.DiskNumber(Texts.DiskSize(((DiskDevice)row).Size), Texts.Kind(((DiskDevice)row).Bus, ((DiskDevice)row).IsSolidState), "")),
            new TableColumn(T("Zustand", "Health"), new GridLength(150), row => HealthOf((DiskDevice)row)),
            new TableColumn("°C", new GridLength(26), row => DataTable.Text(SmartService.TemperatureOf((DiskDevice)row)?.ToString(Culture) ?? "–", muted: true), HorizontalAlignment.Right),
            new TableColumn(T("Darauf", "Contents"), new GridLength(90), row => DataTable.Text(Texts.OnDisk((DiskDevice)row), muted: true)),
            new TableColumn("Status", new GridLength(124), row => StateOf((DiskDevice)row)),
        ], T("Platten", "Disks"), pageSize: 100) { IsDense = true, HasCheckBoxes = true, KeyOf = row => ((DiskDevice)row).Id + ((DiskDevice)row).Key, EmptyText = T("Keine Platte gefunden.", "No disk found.") };
        _toolbar.Changed += (_, _) => Show();
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => OpenDetails((DiskDevice)row);
        _wipe.Click += (_, _) => OpenPlan();
        _details.Click += (_, _) =>
        {
            if (Selected() is [var device, ..])
            {
                OpenDetails(device);
            }
        };
        _all.Click += (_, _) => _table.Select([.. _table.Items.Cast<DiskDevice>().Where(device => DiskService.WhyNot(device) is null)]);
        _protect.Click += (_, _) => ToggleProtection();
        _release.Click += async (_, _) => await AskReleaseAsync(Selected());
        Content = PageLayout.List(T("Platten", "Disks"),
            T("Hake eine oder viele Platten an und lösche sie. Schütze Platten, die nie gelöscht werden dürfen.",
                "Tick one disk or many and erase them. Protect disks that must never be erased."),
            _toolbar, _message, _table, new ActionBar { Children = { _wipe, _details, _all, _protect, _release } }, _count);
        DiskService.Changed += (_, _) => Ui.Post(Show);
        WipeService.Changed += (_, _) => Ui.Post(Show);
        SmartService.Changed += (_, _) => ShowSoon();
        Show();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public Button WipeButton => _wipe;

    public Button SelectAllButton => _all;

    public Button DetailsButton => _details;

    public Button ProtectButton => _protect;

    public Button ReleaseButton => _release;

    public void Refresh()
    {
        Show();
        _ = Task.Run(DiskService.Refresh);
    }

    /// <summary>Forty disks tell their health one after the other: the list is drawn once for all of them.</summary>
    private void ShowSoon()
    {
        if (Interlocked.Exchange(ref _isShowPosted, 1) == 0)
        {
            Ui.Post(() => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                Interlocked.Exchange(ref _isShowPosted, 0);
                Show();
            }, TimeSpan.FromMilliseconds(250)));
        }
    }

    /// <summary>The verdict, and under it what matters most (<see cref="SmartTexts.Brief"/>); the tooltip has all of it.</summary>
    private static Control HealthOf(DiskDevice device)
    {
        if (SmartService.Of(device) is not { } reading)
        {
            return DataTable.Text("…", muted: true);
        }

        var health = reading.Health;
        var brief = SmartTexts.Brief(health);
        if (brief.Length == 0)
        {
            brief = health.IsStuck ? T("antwortet nicht", "does not answer")
                : health.Source == SmartSource.System ? T("Urteil von macOS", "verdict of macOS")
                : !SmartService.CanAskDirectly(device) ? T("verrät nichts", "tells nothing")
                : SmartService.IsAskingWithRights ? T("fragt mit Rechten …", "asking with rights …")
                : T("nur mit Adminrechten", "only with admin rights");
        }

        var line = new TextBlock { Text = brief, FontSize = MatTokens.Type.FsXs, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
        var cell = new StackPanel { Spacing = 1, Children = { DiskPage.HealthLook(health.Verdict), line } };
        var details = SmartTexts.Details(health, reading.WasAskedDirectly);
        ToolTip.SetTip(cell, details.Length > 0 ? details : null);
        return cell;
    }

    private void OpenDetails(DiskDevice device) => (Ui.WindowOf(this) as MainWindow)?.ShowDisk(device);

    private static Control StateOf(DiskDevice device)
    {
        if (device.IsSystem)
        {
            return Look.State("lock", "Mat.TextMuted", T("System", "System"), DiskService.WhyNot(device));
        }

        if (DiskService.IsProtected(device))
        {
            return Look.State("shield", "Mat.TextMuted", T("Geschützt", "Protected"), DiskService.WhyNot(device));
        }

        if (WipeService.OpenJobOf(device) is { } job)
        {
            return Look.State(job.State);
        }

        if (device.IsReadOnly || device.IsHeldBack)
        {
            return Look.State("lock", "Mat.WarningText", T("Schreibgeschützt", "Write-protected"), DiskService.WhyNot(device));
        }

        return WipeService.LastErased(device) is { Finished: { } finished } erased
            ? Look.State("check-circle", "Mat.SuccessText", F("Gelöscht, {0}", "Erased, {0}", Ui.FormatTime(finished)), $"{Texts.Method(erased.Method)}, {Ui.FormatDateTime(finished)}")
            : DataTable.Text(T("Bereit", "Ready"), muted: true);
    }

    private void OpenPlan()
    {
        var chosen = Selected();
        if (chosen.Count == 0)
        {
            return;
        }

        // one that cannot be erased is named, the others are not thrown away for it
        var blocked = chosen.Where(device => DiskService.WhyNot(device) is not null).ToList();
        var usable = chosen.Except(blocked).ToList();
        if (usable.Count == 0)
        {
            // many disks, one reason: it is said once
            _message.Show(string.Join("\n", blocked.GroupBy(DiskService.WhyNot).Select(same => $"{(same.Count() == 1 ? Texts.Name(same.First().Model) : Texts.Disks(same.Count()))}: {same.Key}")), InfoSeverity.Warning);
            if (blocked.Any(device => device.IsHeldBack))
            {
                _message.ShowAction(T("Schreibschutz aufheben …", "Remove write protection …"), async () => await AskReleaseAsync(blocked));
            }

            return;
        }

        _message.Hide();
        (Ui.WindowOf(this) as MainWindow)?.ShowPlan(usable);
    }

    /// <summary>The write protection of Windows is there for a reason: the person is asked before it goes.</summary>
    private async Task AskReleaseAsync(IReadOnlyList<DiskDevice> chosen)
    {
        var held = chosen.Where(device => device is { IsHeldBack: true, IsSystem: false }).ToList();
        if (held.Count > 0 && await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("Schreibschutz von {0} aufheben?", "Remove the write protection of {0}?", Texts.Disks(held.Count)), Texts.ReleaseQuestion(held),
                T("Aufheben", "Remove"), icon: "lock"))
        {
            await ReleaseAsync(held);
        }
    }

    /// <summary>The answer was yes.</summary>
    public async Task ReleaseAsync(IReadOnlyList<DiskDevice> held)
    {
        _isReleasing = true;
        UpdateActions();
        try
        {
            _message.Hide();
            var problems = await WipeService.ReleaseAsync(held);
            if (problems.Count > 0)
            {
                _message.Show(string.Join("\n", problems), InfoSeverity.Error);
            }
            else
            {
                _message.Show(F("Schreibschutz von {0} aufgehoben.", "Write protection of {0} removed.", Texts.Disks(held.Count)), InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _message.Show(F("Der Hilfsprozess ließ sich nicht starten: {0}", "The helper process could not be started: {0}", exception.Message), InfoSeverity.Error);
        }
        finally
        {
            _isReleasing = false;
            Show();
        }
    }

    private void ToggleProtection()
    {
        var chosen = Selected().Where(device => !device.IsSystem).ToList();
        var protect = chosen.Any(device => !DiskService.IsProtected(device));
        try
        {
            _message.Hide();
            DiskService.Protect(chosen, protect);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Show();
    }

    private List<DiskDevice> Selected() => [.. _table.SelectedItems.OfType<DiskDevice>()];

    private void Show()
    {
        var all = DiskService.Connected;
        var shown = all.Where(device => _toolbar.Matches(device.Model, device.Serial, Texts.OnDisk(device), Texts.Number(device), Texts.Slot(device))).Where(device => _toolbar.FilterIndex switch
        {
            1 => DiskService.WhyNot(device) is null,
            2 => device.IsSystem || DiskService.IsProtected(device),
            3 => WipeService.OpenJobOf(device) is not null,
            _ => true,
        });
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(device => device.Slot is null).ThenBy(device => device.Port?.Controller).ThenBy(device => device.Bus == DiskBus.Sata ? device.Port?.Path : device.Port?.Target).ThenBy(device => device.Number),
            2 => shown.OrderBy(device => device.Model, StringComparer.CurrentCultureIgnoreCase).ThenBy(device => device.Serial, StringComparer.Ordinal),
            3 => shown.OrderByDescending(device => device.Size).ThenBy(device => device.Number),
            4 => shown.OrderByDescending(device => SmartService.Of(device)?.Health.Verdict ?? DiskHealth.Unknown).ThenBy(device => device.Number),
            _ => shown.OrderBy(device => device.Number),
        };
        _table.Items = [.. shown];
        UpdateActions();
    }

    private void UpdateActions()
    {
        var chosen = Selected();
        var usable = chosen.Count(device => DiskService.WhyNot(device) is null);
        _count.Text = chosen.Count > 0 ? F("{0} von {1} ausgewählt, {2}", "{0} of {1} selected, {2}", chosen.Count, Texts.Disks(_table.Items.Count), Texts.DiskSize(chosen.Sum(device => device.Size))) : Texts.Disks(_table.Items.Count);
        // a disk Windows holds back can be chosen to erase: the page says why not, and offers the way out
        _wipe.IsEnabled = usable > 0 || chosen.Any(device => device is { IsHeldBack: true, IsSystem: false });
        _details.IsEnabled = chosen.Count == 1;
        _all.IsEnabled = _table.Items.Cast<DiskDevice>().Any(device => DiskService.WhyNot(device) is null);
        var own = chosen.Where(device => !device.IsSystem).ToList();
        var isRelease = own.Count > 0 && own.All(DiskService.IsProtected);
        _protect.IsEnabled = own.Count > 0 && !AccessPolicy.IsConfigurationLocked;
        _release.IsVisible = DiskService.Connected.Any(device => device is { IsHeldBack: true, IsSystem: false });
        _release.IsEnabled = !_isReleasing && !AccessPolicy.IsWipingDisabled && chosen.Any(device => device is { IsHeldBack: true, IsSystem: false });
        ((IconLabel)_protect.Content!).Text = isRelease ? T("Schutz aufheben", "Remove protection") : T("Schützen", "Protect");
    }
}
