using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Dialogs;

namespace ThixShred.Pages;

/// <summary>
/// "Warteschlange": all disks that are erased, wait or are done. Above them the whole: the speed of all together, what is done, when the last one will be. Every disk has its progress, its speed now and
/// over the way, the rest of the time and its temperature. The buttons are for the chosen disks, or for all when none is chosen.
/// </summary>
public sealed class QueuePage : UserControl, IShredPage
{
    /// <summary>How many at once the choice offers; 0 is all of them.</summary>
    private static readonly int[] Limits = [0, 1, 2, 4, 6, 8, 12, 16, 24, 32, 48, 64];

    /// <summary>From this many disks on the tiles come by themselves.</summary>
    private const int Many = 12;

    private readonly StatTile _speed = new("activity", T("Tempo gesamt", "Total speed"), compact: true);
    private readonly StatTile _running = new("hard-drive", T("Platten", "Disks"), compact: true);
    private readonly StatTile _done = new("check", T("Geschafft", "Done"), compact: true);
    private readonly StatTile _rest = new("clock", T("Fertig in etwa", "Finished in about"), compact: true);
    private readonly ProgressBar _progress = new ProgressBar { Maximum = 1, Height = 6 }.Themed("MatProgress");
    private readonly ListToolbar _toolbar = new(T("Modell, Seriennummer, Notiz", "Model, serial number, note"), [T("Alle", "All"), T("Offen", "Open"), T("Fertig", "Done"), T("Braucht dich", "Needs you")]);
    private readonly ComboBox _limit = new() { MinWidth = 170 };
    private readonly DataTable _table;
    private readonly ListBox _wall = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Button _view = PageLayout.Button("grid", "");
    private readonly InfoBar _message = new();
    private readonly InfoBar _reason = new() { Margin = new Avalonia.Thickness(0, 12, 0, 0) };
    private readonly Button _pause = PageLayout.Button("pause", T("Anhalten", "Pause"));
    private readonly Button _continue = PageLayout.Button("play", T("Fortsetzen", "Continue"));
    private readonly Button _front = PageLayout.Button("arrow-up", T("Als Nächste", "Next up"));
    private readonly Button _certificate = PageLayout.Button("file-text", T("Zertifikat", "Certificate"));
    private readonly Button _clear = PageLayout.Button("check", T("Fertige ausblenden", "Hide finished"));
    private readonly Button _cancel = PageLayout.Delete(T("Abbrechen", "Cancel"));
    private readonly Dictionary<Guid, QueueRow> _rows = [];
    private bool _isFilling;

    public QueuePage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Platte", "Disk"), new GridLength(1, GridUnitType.Star), row => NameOf(((QueueRow)row).Job)),
            new TableColumn(T("Fortschritt", "Progress"), new GridLength(1.25, GridUnitType.Star), row => ((QueueRow)row).ProgressCell(), HorizontalAlignment.Stretch),
            new TableColumn(T("Tempo", "Speed"), new GridLength(84), row => ((QueueRow)row).SpeedCell(), HorizontalAlignment.Right),
            new TableColumn(T("Verlauf", "Course"), new GridLength(112), row => ((QueueRow)row).CurveCell(), HorizontalAlignment.Stretch),
            new TableColumn(T("Noch", "Left"), new GridLength(102), row => ((QueueRow)row).RestCell(), HorizontalAlignment.Right),
            new TableColumn("°C", new GridLength(30), row => ((QueueRow)row).TemperatureCell(), HorizontalAlignment.Right),
        ], T("Warteschlange", "Queue"), pageSize: 100)
        {
            IsDense = true,
            KeyOf = row => ((QueueRow)row).Id,
            EmptyText = T("Die Warteschlange ist leer. Wähle unter „Platten“, was gelöscht werden soll.", "The queue is empty. Choose under “Disks” what to erase."),
        };
        AutomationProperties.SetName(_progress, T("Fortschritt gesamt", "Total progress"));
        AutomationProperties.SetName(_limit, T("Gleichzeitig", "At once"));
        ToolTip.SetTip(_limit, T("Wie viele Platten gleichzeitig gelöscht werden. Die anderen warten.", "How many disks are erased at once. The others wait."));
        _limit.ItemsSource = Limits.Select(limit => limit == 0 ? T("Alle gleichzeitig", "All at once") : F("{0} gleichzeitig", "{0} at once", limit)).ToList();
        _limit.SelectionChanged += (_, _) => ChangeLimit();
        _toolbar.AddExtra(_limit);
        _toolbar.AddExtra(_view);
        _wall.Theme = Ui.Theme("MatList");
        _wall.ItemContainerTheme = DataTable.DenseRow(gap: 0);
        _wall.ItemsPanel = new FuncTemplate<Panel?>(() => new TilePanel { MinTileWidth = 200, Spacing = 6, Margin = new Thickness(0, 0, 10, 0) });
        _wall.ItemTemplate = new FuncDataTemplate<QueueRow>((row, _) => row?.Tile() ?? new Panel(), supportsRecycling: false);
        AutomationProperties.SetName(_wall, T("Warteschlange", "Queue"));
        _wall.SelectionChanged += (_, _) => UpdateActions();
        _wall.DoubleTapped += (_, _) =>
        {
            if (Selected() is [var job])
            {
                Open(job);
            }
        };
        _view.Click += (_, _) =>
        {
            var tiles = !ShowsTiles;
            SettingsService.Remember(settings => settings with { ShowsTiles = tiles });
            Show();
        };
        ((IconLabel)_cancel.Content!).Icon = "x";
        _toolbar.Changed += (_, _) => Show();
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => Open(((QueueRow)row).Job);
        _pause.Click += (_, _) => WipeService.Pause(Ids(Chosen().Where(job => job.State == WipeState.Running)));
        _continue.Click += async (_, _) => await ContinueAsync();
        _front.Click += (_, _) => WipeService.MoveToFront(Ids(Chosen()));
        _certificate.Click += (_, _) => OpenCertificate(Chosen());
        _clear.Click += (_, _) => WipeService.ClearFinished();
        _cancel.Click += async (_, _) => await CancelAsync();

        var tiles = new TilePanel { MinTileWidth = 160, Children = { _speed, _running, _done, _rest } };
        Content = PageLayout.List(T("Warteschlange", "Queue"), "", _toolbar, _message, PageLayout.WithBelow(new Panel { Children = { _table, _wall } }, _reason), new ActionBar { Children = { _pause, _continue, _front, _certificate, _clear, _cancel } },
            top: new StackPanel { Spacing = 12, Children = { tiles, _progress } });
        WipeService.Changed += (_, _) => Ui.Post(Show);
        WipeService.ProgressChanged += (_, _) => Ui.Post(ShowProgress);
        SettingsService.Changed += (_, _) => Ui.Post(ShowLimit);
        ShowLimit();
        Show();
    }

    public DataTable Table => _table;

    public ListBox Wall => _wall;

    public Button ViewButton => _view;

    /// <summary>Tiles or the list: as the person chose, else by the number of disks.</summary>
    public bool ShowsTiles => SettingsService.Get().ShowsTiles ?? WipeService.Queue.Count > Many;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    /// <summary>Why the chosen disk is not erased completely, and what helps.</summary>
    public InfoBar Reason => _reason;

    public ComboBox LimitBox => _limit;

    public StatTile SpeedTile => _speed;

    public StatTile DisksTile => _running;

    public StatTile DoneTile => _done;

    public Button PauseButton => _pause;

    public Button ContinueButton => _continue;

    public Button CancelButton => _cancel;

    public Button ClearButton => _clear;

    public Button CertificateButton => _certificate;

    public void Refresh() => Show();

    private static Control NameOf(WipeJob job) =>
        Look.DiskName(job.Model, $"{Texts.DiskSize(job.Size)} · {(job.Serial.Length > 0 ? job.Serial : T("ohne Seriennummer", "no serial number"))}", !job.IsFinished);

    private static List<Guid> Ids(IEnumerable<WipeJob> jobs) => [.. jobs.Select(job => job.Id)];

    /// <summary>The chosen disks; without a choice all.</summary>
    private List<WipeJob> Chosen()
    {
        var chosen = Selected();
        return chosen.Count > 0 ? chosen : [.. WipeService.Queue];
    }

    private List<WipeJob> Selected() => [.. (_wall.IsVisible ? _wall.SelectedItems?.Cast<object>() ?? [] : _table.SelectedItems).OfType<QueueRow>().Select(row => row.Job)];

    /// <summary>Paused disks go on at once; for interrupted ones the person looks once more which disks they are.</summary>
    private async Task ContinueAsync()
    {
        const int shown = 12;
        var chosen = Chosen();
        var interrupted = chosen.Where(job => job.State == WipeState.Interrupted).ToList();
        if (interrupted.Count > 0)
        {
            var names = interrupted.Take(shown).Select(job => $"{Texts.Name(job.Model)}, {Texts.DiskSize(job.Size)}, {(job.Serial.Length > 0 ? job.Serial : T("ohne Seriennummer", "no serial number"))}").ToList();
            if (interrupted.Count > shown)
            {
                names.Add(F("und {0} weitere", "and {0} more", interrupted.Count - shown));
            }

            names.Add("");
            names.Add(T("Alles darauf geht verloren. Was schon überschrieben ist, wird nicht noch einmal geschrieben.", "Everything on them will be lost. What is overwritten already is not written again."));
            if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), interrupted.Count == 1 ? T("Diese Platte weiter löschen?", "Go on erasing this disk?") : F("{0} weiter löschen?", "Go on erasing {0}?", Texts.Disks(interrupted.Count)),
                    string.Join("\n", names), T("Weiter löschen", "Go on erasing"), isDestructive: true, icon: "play"))
            {
                return;
            }
        }

        try
        {
            _message.Hide();
            var problems = await WipeService.ContinueAsync(Ids(chosen));
            if (problems.Count > 0)
            {
                _message.Show(string.Join("\n", problems), InfoSeverity.Warning);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task CancelAsync()
    {
        var open = Chosen().Where(job => !job.IsFinished).ToList();
        if (open.Count == 0)
        {
            return;
        }

        var consequence = open.All(job => job.Started is null)
            ? T("Auf ihnen wurde noch nichts verändert. Sie kommen nur aus der Warteschlange.", "Nothing was changed on them yet. They only leave the queue.")
            : T("Was schon angefangen ist, ist teilweise überschrieben. Es gilt nicht als gelöscht, und die Daten kommen auch nicht zurück.", "What was begun is partly overwritten. It does not count as erased, and the data does not come back either.");
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("Löschen von {0} abbrechen?", "Cancel erasing {0}?", Texts.Disks(open.Count)), consequence, T("Löschen abbrechen", "Cancel erasing"), isDestructive: true, icon: "x"))
        {
            WipeService.Cancel(Ids(open));
        }
    }

    /// <summary>A disk that is done shows its certificate, one that is not its SMART values.</summary>
    private void Open(WipeJob job)
    {
        if (job.IsFinished)
        {
            OpenCertificate([job]);
        }
        else if (DiskService.Connected.FirstOrDefault(device => device.Id == job.DiskId && job.IsFor(device)) is { } device)
        {
            (Ui.WindowOf(this) as MainWindow)?.ShowDisk(device);
        }
    }

    private void OpenCertificate(IReadOnlyList<WipeJob> jobs)
    {
        var finished = jobs.Where(job => job.IsFinished).ToList();
        if (finished.Count > 0)
        {
            LogPage.OpenPdf(finished, _message);
        }
    }

    private void ChangeLimit()
    {
        if (_isFilling || _limit.SelectedIndex < 0)
        {
            return;
        }

        try
        {
            SettingsService.Update(settings => settings with { MaximumAtOnce = Limits[_limit.SelectedIndex] });
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            ShowLimit();
        }
    }

    private void ShowLimit()
    {
        _isFilling = true;
        var limit = SettingsService.Get().MaximumAtOnce;
        _limit.SelectedIndex = limit == 0 ? 0 : Array.FindLastIndex(Limits, candidate => candidate <= limit);
        _limit.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        _isFilling = false;
    }

    /// <summary>The list is new: which disks, in which state. The rows stay the same objects, so nothing flickers.</summary>
    private void Show()
    {
        var jobs = WipeService.Queue;
        var rows = new List<object>();
        foreach (var job in jobs.OrderBy(job => job.IsActive ? 0 : job.IsFinished ? 2 : 1))
        {
            if (!_rows.TryGetValue(job.Id, out var row))
            {
                _rows[job.Id] = row = new QueueRow(job);
            }

            row.Update(job, WipeService.LiveOf(job.Id));
            var isShown = _toolbar.FilterIndex switch
            {
                1 => !job.IsFinished,
                2 => job.IsFinished,
                3 => job.State is WipeState.Interrupted or WipeState.Failed or WipeState.Incomplete,
                _ => true,
            };
            if (isShown && _toolbar.Matches(job.Model, job.Serial, job.Note))
            {
                rows.Add(row);
            }
        }

        foreach (var gone in _rows.Keys.Except(jobs.Select(job => job.Id)).ToList())
        {
            _rows.Remove(gone);
        }

        var tiles = ShowsTiles && rows.Count > 0;
        (_wall.IsVisible, _table.IsVisible) = (tiles, !tiles);
        ((IconLabel)_view.Content!).Icon = tiles ? "list" : "grid";
        ((IconLabel)_view.Content!).Text = tiles ? T("Als Liste", "As a list") : T("Als Kacheln", "As tiles");
        if (!_table.Items.SequenceEqual(rows))
        {
            var kept = _wall.SelectedItems?.Cast<object>().Intersect(rows).ToList() ?? [];
            _table.Items = rows;
            _wall.ItemsSource = rows;
            kept.ForEach(row => _wall.SelectedItems?.Add(row));
        }

        ShowTotal();
        UpdateActions();
    }

    private void ShowProgress()
    {
        if (!IsEffectivelyVisible)
        {
            return;
        }

        foreach (var job in WipeService.Queue.Where(job => job.IsActive))
        {
            _rows.GetValueOrDefault(job.Id)?.Update(job, WipeService.LiveOf(job.Id));
        }

        ShowTotal();
    }

    private void ShowTotal()
    {
        var summary = WipeService.Summary();
        _speed.Value = Texts.Speed(summary.Speed);
        _speed.SetDetail(summary.Running == 0 ? T("Keine Platte läuft", "No disk is running")
            : summary.Speed > 0 ? F("im Schnitt {0} je Platte", "{0} per disk on average", Texts.Speed(summary.Speed / summary.Running)) : T("läuft an", "starting up"));
        _running.Value = F("{0} laufen", "{0} running", summary.Running);
        var others = string.Join(", ", new[]
        {
            summary.Waiting > 0 ? F("{0} warten", "{0} waiting", summary.Waiting) : "",
            summary.Paused > 0 ? F("{0} angehalten", "{0} paused", summary.Paused) : "",
            summary.Interrupted > 0 ? F("{0} unterbrochen", "{0} interrupted", summary.Interrupted) : "",
        }.Where(part => part.Length > 0));
        _running.SetDetail(others.Length > 0 ? others : T("keine wartet", "none is waiting"));
        _done.Value = summary.Fraction.ToString("P0", Culture);
        if (summary.Bad > 0)
        {
            _done.SetDetail(F("{0} gelöscht, {1} mit Fehler", "{0} erased, {1} with an error", summary.Erased, summary.Bad), "alert", "Mat.DangerText");
        }
        else
        {
            _done.SetDetail(F("{0} gelöscht", "{0} erased", summary.Erased));
        }

        _rest.Value = summary.RemainingSeconds is { } seconds ? Texts.Duration(seconds) : "–";
        _rest.SetDetail(summary.RemainingSeconds is { } rest ? AppClock.UtcNow.AddSeconds(rest).ToLocalTime().ToString(IsGerman ? "dddd, HH:mm 'Uhr'" : "dddd, h:mm tt", Culture) : "");
        _progress.Value = summary.Fraction;
    }

    private void UpdateActions()
    {
        var chosen = Chosen();
        var hasChoice = Selected().Count > 0;
        _reason.Explain(hasChoice && chosen is [var only] ? only : null);
        _pause.IsEnabled = chosen.Any(job => job.State == WipeState.Running);
        _continue.IsEnabled = !AccessPolicy.IsWipingDisabled && chosen.Any(job => job.State is WipeState.Paused or WipeState.Interrupted);
        _front.IsEnabled = hasChoice && chosen.Any(job => job.State == WipeState.Waiting);
        _certificate.IsEnabled = chosen.Any(job => job.IsFinished);
        _clear.IsEnabled = WipeService.Queue.Any(job => job.IsFinished);
        _cancel.IsEnabled = chosen.Any(job => !job.IsFinished);
        ((IconLabel)_pause.Content!).Text = hasChoice ? T("Anhalten", "Pause") : T("Alle anhalten", "Pause all");
        ((IconLabel)_continue.Content!).Text = hasChoice ? T("Fortsetzen", "Continue") : T("Alle fortsetzen", "Continue all");
        ((IconLabel)_cancel.Content!).Text = hasChoice ? T("Abbrechen", "Cancel") : T("Alle abbrechen", "Cancel all");
    }
}
