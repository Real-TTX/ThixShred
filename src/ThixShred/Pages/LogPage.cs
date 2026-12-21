using System.Text;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Dialogs;
using ThixShred.Reports;

namespace ThixShred.Pages;

/// <summary>
/// "Zertifikate": every disk that was erased, or where it did not work – with its PDF to print, sign and pass on, where that lies (on this computer, in MatCloud), and as a table for a spreadsheet. The
/// buttons are for the chosen entries, or for all that are listed when none is chosen.
/// </summary>
public sealed class LogPage : UserControl, IShredPage
{
    private readonly ListToolbar _toolbar = new(T("Modell, Seriennummer, Notiz", "Model, serial number, note"), [T("Alle", "All"), T("Gelöscht", "Erased"), T("Nicht gelöscht", "Not erased")],
        [T("Neueste zuerst", "Newest first"), T("Nach Modell", "By model"), T("Nach Notiz", "By note")]);

    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly InfoBar _reason = new() { Margin = new Avalonia.Thickness(0, 12, 0, 0) };
    private readonly TextBlock _count = new();
    private readonly TextBlock _cloud = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly MatIcon _cloudIcon = new() { Icon = "cloud", Size = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cloudButton = new Button { VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Ghost");
    private readonly Button _open = PageLayout.Primary("file-text", T("Zertifikat öffnen", "Open certificate"));
    private readonly Button _folder = PageLayout.Button("folder-open", T("Ordner öffnen", "Open folder"));
    private readonly Button _save = PageLayout.Button("download", T("Als PDF speichern …", "Save as PDF …"));
    private readonly Button _table2 = PageLayout.Button("table", T("Als Tabelle (CSV) …", "As a table (CSV) …"));
    private readonly Button _delete = PageLayout.Delete(T("Einträge löschen", "Delete entries"));

    public LogPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Platte", "Disk"), new GridLength(1, GridUnitType.Star), row => Look.DiskName(((WipeJob)row).Model, ((WipeJob)row).Serial, false)),
            new TableColumn(T("Größe", "Size"), new GridLength(58), row => DataTable.Text(Texts.DiskSize(((WipeJob)row).Size)), HorizontalAlignment.Right),
            new TableColumn(T("Ergebnis", "Result"), new GridLength(122), row => Result((WipeJob)row)),
            new TableColumn(T("Verfahren", "Method"), new GridLength(136), row => DataTable.Text(Texts.Method(((WipeJob)row).Method), muted: true)),
            new TableColumn(T("Liegt in", "Kept in"), new GridLength(58), row => Places((WipeJob)row)),
            new TableColumn(T("Notiz", "Note"), new GridLength(104), row => DataTable.Text(((WipeJob)row).Note, muted: true)),
            new TableColumn(T("Fertig", "Finished"), new GridLength(92), row => DataTable.Text(Ui.FormatTime(((WipeJob)row).Finished ?? default), muted: true)),
        ], T("Zertifikate", "Certificates")) { IsDense = true, KeyOf = row => ((WipeJob)row).Id, EmptyText = T("Noch keine Platte gelöscht.", "No disk erased yet.") };
        _toolbar.Changed += (_, _) => Show();
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => OpenPdf([(WipeJob)row], _message);
        _open.Click += (_, _) => OpenPdf(Chosen(), _message);
        _folder.Click += (_, _) => OpenFolder();
        _cloudButton.Click += (_, _) =>
        {
            if (CloudService.IsConnected)
            {
                CloudService.Kick();
            }
            else
            {
                (Ui.WindowOf(this) as MainWindow)?.ShowSettings(SettingsPage.ConnectionsTab);
            }
        };
        _save.Click += async (_, _) => await SaveAsync(".pdf", FilePickerFileTypes.Pdf, (jobs, path) => CertificateSheet.Save(jobs, path, CertificateKeeper.Look));
        _table2.Click += async (_, _) => await SaveAsync(".csv", new FilePickerFileType("CSV") { Patterns = ["*.csv"] }, SaveCsv);
        _delete.Click += async (_, _) => await DeleteAsync();
        var cloud = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _cloudIcon, _cloud, _cloudButton } };
        Content = PageLayout.List(T("Zertifikate", "Certificates"),
            T("Der Nachweis für jede Platte als PDF: Verfahren, Prüfung und SMART-Werte.", "The proof for every disk as a PDF: technique, verification and SMART values."),
            _toolbar, _message, PageLayout.WithBelow(_table, _reason), new ActionBar { Children = { _open, _folder, _save, _table2, _delete } }, _count, top: cloud);
        WipeService.Changed += (_, _) => Ui.Post(Show);
        CloudService.StatusChanged += (_, _) => Ui.Post(ShowCloud);
        SettingsService.Changed += (_, _) => Ui.Post(ShowCloud);
        CertificateKeeper.Failed += (_, message) => Ui.Post(() => _message.Show(message, InfoSeverity.Error));
        Show();
    }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    /// <summary>Why the chosen disk is not erased completely, and what helps.</summary>
    public InfoBar Reason => _reason;

    public Button OpenButton => _open;

    /// <summary>What the line about MatCloud says (tests).</summary>
    public string CloudText => _cloud.Text ?? "";

    public void Refresh() => Show();

    /// <summary>The certificates as a PDF in the program the system uses for it.</summary>
    internal static void OpenPdf(IReadOnlyList<WipeJob> jobs, InfoBar message)
    {
        try
        {
            message.Hide();
            if (jobs is [{ } job])
            {
                Ui.OpenExternal(CertificateKeeper.PathOf(job));
                return;
            }

            Directory.CreateDirectory(AppPaths.TempDirectory);
            var path = Path.Combine(AppPaths.TempDirectory, NameOf(jobs) + ".pdf");
            CertificateSheet.Save(jobs, path, CertificateKeeper.Look);
            Ui.OpenExternal(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>One line for each disk; a spreadsheet in German expects semicolons.</summary>
    internal static void SaveCsv(IReadOnlyList<WipeJob> jobs, string path)
    {
        string[] head =
        [
            T("Modell", "Model"), T("Seriennummer", "Serial number"), T("Größe (Byte)", "Size (bytes)"), T("Art", "Kind"), T("Ergebnis", "Result"), T("Verfahren", "Method"), T("Prüfung", "Verification"),
            T("Geprüft (Byte)", "Verified (bytes)"), T("Nicht überschrieben (Byte)", "Not overwritten (bytes)"), T("Nicht bestätigt (Byte)", "Not confirmed (bytes)"), T("Begonnen", "Started"), T("Fertig", "Finished"), T("Minuten", "Minutes"),
            T("Versteckt (Byte)", "Hidden (bytes)"), T("Schreibfehler", "Write errors"), T("Prüffehler", "Verification errors"), T("Neu versucht", "Tried again"),
            T("Kunde", "Customer"), T("Notiz", "Note"), T("Bearbeiter", "Operator"), T("Organisation", "Organization"), T("Computer", "Computer"), "ThixShred", T("Zertifikat", "Certificate"),
        ];
        var separator = IsGerman ? ';' : ',';
        string Line(IEnumerable<string> cells) => string.Join(separator, cells.Select(cell => cell.IndexOfAny([separator, '"', '\n', '\r']) >= 0 ? $"\"{cell.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : Harmless(cell)));
        static string Time(DateTimeOffset? time) => time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        static string Number(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lines = jobs.Select(job => Line(
        [
            job.Model, job.Serial, Number(job.Size), Texts.Kind(job.Bus, job.IsSolidState), Texts.Result(job), Texts.Method(job.Method), Texts.Verify(job.Verification), Number(job.Compared), Number(job.UnwrittenBytes),
            Number(job.UnverifiedBytes), Time(job.Started), Time(job.Finished), Number((long)Math.Round(job.ActiveSeconds / 60)), 
            job.HealthBefore?.Hidden is { State: not HiddenState.Unknown } ? Number(job.HiddenBytes) : "", Number(job.Unwritten.Count), Number(job.Unverified.Count), Number(job.Retries),
            job.Customer.Name, job.Note, job.Operator, job.Performer.Name, job.Computer, job.Version, job.State == WipeState.Erased ? job.CertificateNumber : "",
        ]));
        File.WriteAllLines(path, [Line(head), .. lines], new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>A note that begins like a formula stays a text in the spreadsheet.</summary>
    private static string Harmless(string cell) => cell.Length > 0 && cell[0] is '=' or '+' or '@' ? $"'{cell}" : cell;

    private static string NameOf(IReadOnlyList<WipeJob> jobs)
    {
        var name = jobs is [{ } job] ? Path.GetFileNameWithoutExtension(CertificateKeeper.NameOf(job)) : $"{T("Löschzertifikate", "Certificates of erasure")} {AppClock.Today:yyyy-MM-dd}";
        return string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) || character is ':' or '\\' ? '-' : character));
    }

    private static Control Result(WipeJob job)
    {
        var (icon, colour) = job is { State: WipeState.Erased, HiddenBytes: > 0 } ? ("alert", "Mat.WarningText") : Texts.StateLook(job.State);
        return Look.State(icon, colour, Texts.State(job.State), Texts.OutcomeAndWayOut(job));
    }

    /// <summary>Where the PDF lies: on this computer, in MatCloud. Each with its own picture and words.</summary>
    private static Control Places(WipeJob job)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Add(string icon, string text)
        {
            var mark = new MatIcon { Icon = icon, Size = 15 }.Use(MatIcon.ForegroundProperty, "Mat.SuccessText");
            ToolTip.SetTip(mark, text);
            Avalonia.Automation.AutomationProperties.SetName(mark, text);
            line.Children.Add(mark);
        }

        if (job.CertificatePath.Length > 0)
        {
            Add("file-text", F("Auf diesem Computer: {0}", "On this computer: {0}", job.CertificatePath));
        }

        if (job.CloudFileId is not null)
        {
            Add("cloud", T("In MatCloud", "In MatCloud"));
        }

        return line.Children.Count > 0 ? line : DataTable.Text("–", muted: true);
    }

    private void OpenFolder()
    {
        try
        {
            _message.Hide();
            Directory.CreateDirectory(CertificateKeeper.Folder);
            Ui.OpenExternal(CertificateKeeper.Folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void ShowCloud()
    {
        var status = CloudService.Status;
        var isConnected = CloudService.IsConnected;
        var isBad = status.State is CloudState.Offline or CloudState.Refused or CloudState.SignedOut;
        _cloudIcon.Use(MatIcon.ForegroundProperty, isBad ? "Mat.WarningText" : isConnected ? "Mat.SuccessText" : "Mat.TextMuted");
        _cloud.Use(TextBlock.ForegroundProperty, isBad ? "Mat.WarningText" : "Mat.TextMuted");
        _cloud.Text = isConnected || isBad ? $"MatCloud: {status.Message}" : T("Mit MatCloud verbunden liegen die Zertifikate auch in deiner Ablage im Browser.", "Connected to MatCloud, the certificates are also in your Drive in the browser.");
        _cloudButton.Content = isConnected ? T("Jetzt hochladen", "Upload now") : T("Verbinden …", "Connect …");
        _cloudButton.IsVisible = !AccessPolicy.IsCloudDisabled && !SampleData.IsDemo && (!isConnected || CloudService.Waiting.Count > 0);
    }

    private List<WipeJob> Chosen()
    {
        var chosen = _table.SelectedItems.OfType<WipeJob>().ToList();
        return chosen.Count > 0 ? chosen : [.. _table.Items.OfType<WipeJob>()];
    }

    private async Task SaveAsync(string extension, FilePickerFileType type, Action<IReadOnlyList<WipeJob>, string> save)
    {
        var jobs = Chosen();
        if (jobs.Count == 0 || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Zertifikate speichern", "Save the certificates"), SuggestedFileName = NameOf(jobs) + extension, DefaultExtension = extension[1..], FileTypeChoices = [type] });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            save(jobs, path);
            _message.Show(F("Gespeichert: {0}", "Saved: {0}", path), InfoSeverity.Success);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task DeleteAsync()
    {
        var chosen = _table.SelectedItems.OfType<WipeJob>().ToList();
        if (chosen.Count == 0 || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), chosen.Count == 1 ? T("Diesen Eintrag löschen?", "Delete this entry?") : F("{0} Einträge löschen?", "Delete {0} entries?", chosen.Count),
                T("ThixShred vergisst diese Platten und kann ihr Zertifikat nicht mehr erstellen. PDFs, die schon gespeichert sind, bleiben. Das lässt sich nicht rückgängig machen.", "ThixShred forgets these disks and can no longer make their certificates. PDFs that are saved already stay. This cannot be undone."),
                T("Einträge löschen", "Delete entries"), isDestructive: true))
        {
            return;
        }

        try
        {
            WipeService.DeleteHistory([.. chosen.Select(job => job.Id)]);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Show()
    {
        var shown = WipeService.History.Where(job => _toolbar.Matches(job.Model, job.Serial, job.Note)).Where(job => _toolbar.FilterIndex switch
        {
            1 => job.State == WipeState.Erased,
            2 => job.State != WipeState.Erased,
            _ => true,
        });
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(job => job.Model, StringComparer.CurrentCultureIgnoreCase).ThenBy(job => job.Serial, StringComparer.Ordinal),
            2 => shown.OrderBy(job => job.Note, StringComparer.CurrentCultureIgnoreCase),
            _ => shown,
        };
        _table.Items = [.. shown];
        ShowCloud();
        UpdateActions();
    }

    private void UpdateActions()
    {
        var chosen = _table.SelectedItems.Count;
        _count.Text = chosen > 0 ? F("{0} von {1} ausgewählt", "{0} of {1} selected", chosen, _table.Items.Count) : Texts.Count(_table.Items.Count, T("Eintrag", "entry"), T("Einträge", "entries"));
        _open.IsEnabled = _save.IsEnabled = _table2.IsEnabled = _table.Items.Count > 0;
        _delete.IsEnabled = chosen > 0 && !AccessPolicy.IsConfigurationLocked;
        _reason.Explain(_table.SelectedItems is [WipeJob only] ? only : null);
    }
}
