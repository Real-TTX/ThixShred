using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Models;

namespace ThixShred.Pages;

/// <summary>
/// One disk: what it is, and everything it tells of its health – the few values that matter as tiles, below them every SMART value with its marks and limits. A disk behind a dock keeps silent until it
/// is asked with administrator rights: ThixShred does that by itself (<see cref="SmartService.AskWithRights"/>), and "Neu lesen" does it when the person said no to the rights before.
/// </summary>
public sealed class DiskPage : UserControl, IShredPage
{
    private readonly DiskDevice _device;
    private readonly InfoBar _message = new();
    private readonly StatTile _health = new("activity", T("Zustand", "Health"), compact: true);
    private readonly StatTile _hours = new("clock", T("Laufzeit", "Running time"), compact: true);
    private readonly StatTile _temperature = new("sun", T("Temperatur", "Temperature"), compact: true);
    private readonly StatTile _moved = new("replace", T("Ersetzte Sektoren", "Reallocated sectors"), compact: true);
    private readonly StatTile _unreadable = new("alert", T("Unlesbare Sektoren", "Unreadable sectors"), compact: true);
    private readonly StatTile _wear = new("layers", T("Abnutzung", "Wear"), compact: true);
    private readonly DataTable _table;
    private readonly TextBlock _read = Look.Muted("");
    private readonly Button _wipe = PageLayout.Primary("trash", T("Löschen …", "Erase …"));
    private readonly Button _refresh = PageLayout.Button("refresh", T("Neu lesen", "Read again"));
    private readonly TableColumn _limit = new(T("Grenze", "Limit"), new GridLength(52), row => DataTable.Text(Mark(((SmartValue)row).Threshold), muted: true), HorizontalAlignment.Right);
    private bool _isReading;

    public DiskPage(DiskDevice device)
    {
        _device = device;
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Nr.", "No."), new GridLength(34), row => DataTable.Text(Number((SmartValue)row), muted: true), HorizontalAlignment.Right),
            new TableColumn(T("Wert", "Value"), new GridLength(1, GridUnitType.Star), row => NameCell((SmartValue)row)),
            new TableColumn(T("Zähler", "Counter"), new GridLength(170), row => DataTable.Text(SmartTexts.Raw((SmartValue)row), strong: true), HorizontalAlignment.Right),
            new TableColumn(T("Note", "Mark"), new GridLength(48), row => DataTable.Text(Mark(((SmartValue)row).Current)), HorizontalAlignment.Right),
            new TableColumn(T("Tiefste", "Worst"), new GridLength(54), row => DataTable.Text(Mark(((SmartValue)row).Worst), muted: true), HorizontalAlignment.Right),
            _limit,
            new TableColumn(T("Urteil", "Verdict"), new GridLength(110), row => Verdict((SmartValue)row)),
        ], T("SMART-Werte", "SMART values"), pageSize: 100) { IsDense = true, KeyOf = row => ((SmartValue)row).Id };

        _wipe.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.ShowPlan([_device]);
        ToolTip.SetTip(_refresh, T("Liest die Werte noch einmal. Hält die Platte ohne Administratorrechte etwas zurück, fragt ThixShred sie mit Rechten; gelesen wird nur.",
            "Reads the values again. When the disk keeps something back without administrator rights, ThixShred asks it with rights; it only reads."));
        _refresh.Click += async (_, _) => await ReadAsync(() => SmartService.RefreshAsync(_device));
        var back = PageLayout.Back();
        back.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.ShowDisks();

        var contents = Texts.OnDisk(device);
        var facts = string.Join(" · ", new[]
        {
            Texts.DiskSize(device.Size), Texts.Kind(device.Bus, device.IsSolidState), device.Serial.Length > 0 ? device.Serial : T("ohne Seriennummer", "no serial number"), Texts.Number(device), Texts.Slot(device),
            contents == "–" ? "" : contents,
        }.Where(part => part.Length > 0));
        var tiles = new TilePanel { MinTileWidth = 130, Spacing = 10, Children = { _health, _hours, _temperature, _moved, _unreadable, _wear } };
        var head = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 10), Children = { tiles, _read } };
        Grid.SetRow(_table, 1);
        Content = PageLayout.Form(PageLayout.Header(new TextBlock { Text = Texts.Name(device.Model) }, new TextBlock { Text = facts }), _message,
            new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(0, 6, 0, 0), Children = { head, _table } }, new ActionBar { Children = { _wipe, _refresh, back } });

        // a page of its own for every disk that is looked at: it listens only while it is on the screen
        AttachedToVisualTree += (_, _) =>
        {
            SmartService.Changed += OnChanged;
            WipeService.Changed += OnChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            SmartService.Changed -= OnChanged;
            WipeService.Changed -= OnChanged;
        };
        Show();
    }

    public DataTable Table => _table;

    public StatTile HealthTile => _health;

    public StatTile HoursTile => _hours;

    public Button RefreshButton => _refresh;

    public InfoBar Message => _message;

    public void Refresh()
    {
        Show();
        if (SmartService.Of(_device) is null)
        {
            _ = SmartService.RefreshAsync(_device);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Show);

    /// <summary>What worries first; what it means under its name (the same as in ThixRescue).</summary>
    private static int Weight(SmartValue value) => value.Verdict switch { DiskHealth.Bad => 2, DiskHealth.Watch => 1, _ => 0 };

    private static Control NameCell(SmartValue value)
    {
        var (name, meaning) = (SmartTexts.Name(value.Id), SmartTexts.Meaning(value.Id));
        Control cell = Weight(value) > 0 && meaning.Length > 0 ? DataTable.TwoLines(name, meaning) : DataTable.Text(name);
        ToolTip.SetTip(cell, meaning.Length > 0 ? meaning : null);
        return cell;
    }

    private static string Number(SmartValue value) => value.Id < 256 ? value.Id.ToString(Culture) : "";

    private static string Mark(int? mark) => mark is { } number ? number.ToString(Culture) : "–";

    private static Control Verdict(SmartValue value) => value.Verdict == DiskHealth.Unknown && !value.IsRated ? DataTable.Text("–", muted: true) : HealthLook(value.Verdict == DiskHealth.Unknown ? DiskHealth.Good : value.Verdict);

    /// <summary>A verdict with its icon and word.</summary>
    internal static Control HealthLook(DiskHealth health)
    {
        var (icon, colour) = Texts.HealthLook(health);
        return Look.State(icon, colour, Texts.Health(health));
    }

    private async Task ReadAsync(Func<Task> read)
    {
        if (_isReading)
        {
            return;
        }

        _isReading = true;
        Show();
        try
        {
            _message.Hide();
            await read();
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
            _isReading = false;
            Show();
        }
    }

    private void Show()
    {
        var reading = SmartService.Of(_device);
        var health = reading?.Health ?? new HealthReport();
        var (icon, colour) = Texts.HealthLook(health.Verdict);
        _health.Value = reading is null ? "…" : Texts.Health(health.Verdict);
        _health.SetDetail(reading is null ? T("wird gelesen", "reading") : Advice(health), icon, colour);
        Fill(_hours, health.PowerOnHours is { } hours ? SmartTexts.Hours(hours) : null, health.PowerOnHours is { } on ? SmartTexts.Years(on) : "");
        var temperature = SmartService.TemperatureOf(_device);
        Fill(_temperature, temperature is { } degrees ? $"{degrees} °C" : null, temperature is >= 55 && _device.IsSolidState != true ? T("sehr warm", "very warm") : T("jetzt", "now"));
        Fill(_moved, health.ReallocatedSectors is { } moved ? Ui.FormatCount(moved) : null, health.ReallocatedSectors > 0 ? T("durch Reserve ersetzt", "replaced by spare ones") : T("keine", "none"));
        var waiting = health.PendingSectors is null && health.UncorrectableSectors is null ? null : (long?)((health.PendingSectors ?? 0) + (health.UncorrectableSectors ?? 0));
        Fill(_unreadable, waiting is { } bad ? Ui.FormatCount(bad) : null, waiting > 0 ? T("bleiben evtl. unlöschbar", "may resist erasing") : T("keine", "none"));
        _moved.IsVisible = health.Source != SmartSource.Nvme; // an NVMe SSD does not count them: its spare stands in the table
        _wear.IsVisible = health.WearPercent is not null;
        Fill(_wear, health.WearPercent is { } wear ? $"{wear} %" : null, T("der Lebensdauer", "of its life"));

        _table.ShowColumn(_limit, health.Values.Any(value => value.Threshold is not null));
        _table.Items = [.. health.Values.OrderByDescending(Weight)];
        _table.EmptyText = reading is null ? T("Wird gelesen …", "Reading …")
            : OperatingSystem.IsMacOS() ? T("macOS verrät nur, ob die Platte gesund ist, nicht ihre einzelnen Werte.", "macOS only tells whether the disk is healthy, not its single values.")
            : health.IsStuck ? T("Die Platte oder ihr Dock hat nicht geantwortet. ThixShred fragt von selbst nicht noch einmal, erst wenn du auf „Neu lesen“ klickst.", "The disk or its dock did not answer. ThixShred does not ask again by itself, only when you click “Read again”.")
            : reading.WasAskedDirectly || !SmartService.CanAskDirectly(_device) ? T("Die Platte oder ihr Dock gibt keine SMART-Werte heraus.", "The disk or its dock does not give out any SMART values.")
            : SmartService.IsAskingWithRights ? T("Ohne Administratorrechte gibt diese Platte nichts heraus, oft wegen eines USB-Docks. ThixShred fragt sie gleich mit Rechten …",
                "Without administrator rights this disk gives nothing out, often because of a USB dock. ThixShred is about to ask it with rights …")
            : T("Ohne Administratorrechte gibt diese Platte nichts heraus, oft wegen eines USB-Docks. „Neu lesen“ fragt sie mit Rechten.", "Without administrator rights this disk gives nothing out, often because of a USB dock. “Read again” asks it with rights.");
        _read.Text = reading is null || health.Source == SmartSource.None ? "" : $"{SmartTexts.Source(health.Source, reading.WasAskedDirectly)} · {F("Stand: {0}", "As of: {0}", Ui.FormatDateTime(reading.Read))}"
                                                                                                 + (SmartService.CanAskDirectly(_device) && !SmartService.IsAskingWithRights ? " · " + T("die Grenzwerte erst mit Administratorrechten („Neu lesen“)", "the limits only with administrator rights (“Read again”)") : "")
                                                                                                 + (health.Hidden is { State: HiddenState.None or HiddenState.Found } ? " · " + F("Versteckte Bereiche: {0}", "Hidden areas: {0}", Texts.Hidden(health.Hidden)) : "");
        _read.IsVisible = _read.Text.Length > 0;
        _refresh.IsEnabled = !_isReading;
        _wipe.IsEnabled = DiskService.WhyNot(_device) is null;
        ToolTip.SetTip(_wipe, DiskService.WhyNot(_device));
    }

    private static string Advice(HealthReport health) => health.Verdict switch
    {
        DiskHealth.Good => T("unauffällig", "nothing unusual"),
        DiskHealth.Watch => T("erste Anzeichen von Verschleiß", "first signs of wear"),
        DiskHealth.Bad => health.PredictsFailure ? T("die Platte erwartet ihren Ausfall", "the disk expects to fail") : T("nicht mehr benutzen", "do not use any more"),
        _ => T("die Platte verrät nichts", "the disk keeps silent"),
    };

    private static void Fill(StatTile tile, string? value, string detail)
    {
        tile.Value = value ?? "–";
        tile.SetDetail(value is null ? T("nicht gemeldet", "not reported") : detail);
    }
}
