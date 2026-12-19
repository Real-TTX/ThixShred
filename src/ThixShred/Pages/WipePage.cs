using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Models;

namespace ThixShred.Pages;

/// <summary>
/// How the chosen disks are erased: the method, the verification, a note for the certificate, and the question that cannot be answered by mistake – the word has to be typed. Every disk is named with its
/// serial number and what is on it. From here the disks go into the queue.
/// </summary>
public sealed class WipePage : UserControl, IShredPage
{
    private readonly IReadOnlyList<DiskDevice> _devices;
    private readonly InfoBar _message = new();
    private readonly InfoBar _volumes = new();
    private readonly InfoBar _hint = new();
    private readonly ListBox _methods = new() { SelectionMode = SelectionMode.Single | SelectionMode.AlwaysSelected };
    private readonly ComboBox _verification = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly MatFormField _verificationField;
    private readonly TextBox _note = FormFields.TextBox(T("z. B. Auftrag 2026-118", "e.g. order 2026-118"));
    private readonly TextBox _confirm = FormFields.TextBox();
    private readonly TextBlock _estimate = Look.Muted("");
    private readonly Button _start;
    private readonly Button _back = PageLayout.Back();
    private bool _isStarting;

    public WipePage(IReadOnlyList<DiskDevice> devices)
    {
        _devices = devices;
        this.Use(BackgroundProperty, "Mat.Surface");
        var settings = SettingsService.Get();
        var canEraseItself = devices.All(DiskService.CanEraseItself);
        var methods = (canEraseItself ? new[] { WipeMethodId.Firmware } : []).Concat(WipeMethods.Overwriting).ToList();
        _methods.Theme = Ui.Theme("MatList");
        _methods.ItemContainerTheme = Ui.Theme("MatCardRow");
        _methods.ItemsSource = methods;
        _methods.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<WipeMethodId>((method, _) => Row(method), supportsRecycling: false);
        _methods.SelectedItem = canEraseItself ? WipeMethodId.Firmware : methods.Contains(settings.Method) ? settings.Method : WipeMethodId.Zeros;
        AutomationProperties.SetName(_methods, T("Verfahren", "Method"));
        _methods.SelectionChanged += (_, _) => Update();
        _verification.ItemsSource = Enum.GetValues<Verification>().Select(Texts.Verify).ToList();
        _verification.SelectedIndex = (int)settings.Verification;
        _verification.SelectionChanged += (_, _) => Update();
        _note.MaxLength = 200;
        _confirm.TextChanged += (_, _) => Update();

        var title = devices.Count == 1 ? F("{0} löschen", "Erase {0}", Texts.Name(devices[0].Model)) : F("{0} löschen", "Erase {0}", Texts.Disks(devices.Count));
        _start = PageLayout.Delete(devices.Count == 1 ? T("Platte endgültig löschen", "Erase the disk for good") : F("{0} endgültig löschen", "Erase {0} for good", Texts.Disks(devices.Count)));
        ActionBar.SetSeparated(_start, false);
        _start.Click += async (_, _) => await StartAsync();
        _back.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.ShowDisks();

        _verificationField = FormFields.Field(T("Prüfung danach", "Verification afterwards"), _verification, "Verification");
        var left = new StackPanel { Margin = new Thickness(0, 0, 20, 8), Children = { Heading(T("Verfahren", "Method")), _methods } };
        var right = new StackPanel
        {
            Margin = new Thickness(16, 0, 12, 8),
            Children =
            {
                Heading(devices.Count == 1 ? T("Diese Platte", "This disk") : T("Diese Platten", "These disks")),
                DiskList(),
                _volumes,
                _hint,
                _verificationField,
                FormFields.Field(T("Notiz fürs Zertifikat", "Note for the certificate"), _note, "Note"),
            },
        };
        var second = Scroll(right);
        Grid.SetColumn(second, 1);

        // below both columns, right above the button it opens: always in sight
        var question = new TextBlock { Text = F("Tippe {0}, um zu bestätigen:", "Type {0} to confirm:", ConfirmationWord), VerticalAlignment = VerticalAlignment.Center };
        _confirm.Width = 180;
        AutomationProperties.SetName(_confirm, question.Text);
        var confirmation = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 0), Child = Look.Line(12, question, _confirm) }.Use(Border.BorderBrushProperty, "Mat.Border");
        DockPanel.SetDock(confirmation, Dock.Bottom);
        Content = PageLayout.Form(PageLayout.Header(new TextBlock { Text = title }, _estimate), _message,
            new DockPanel { Children = { confirmation, new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { Scroll(left), second } } } }, new ActionBar { Children = { _start, _back } });
        ShowVolumes();
        Update();
    }

    /// <summary>What has to be typed: nobody types it by mistake.</summary>
    public static string ConfirmationWord => T("LÖSCHEN", "ERASE");

    public ListBox Methods => _methods;

    public ComboBox VerificationBox => _verification;

    public TextBox NoteBox => _note;

    public TextBox ConfirmBox => _confirm;

    public Button StartButton => _start;

    public InfoBar Message => _message;

    public InfoBar Hint => _hint;

    public InfoBar Volumes => _volumes;

    private WipeMethodId Method => _methods.SelectedItem is WipeMethodId method ? method : WipeMethodId.Zeros;

    private Verification Verification => (Verification)Math.Max(0, _verification.SelectedIndex);

    private bool IsConfirmed => string.Equals(_confirm.Text?.Trim(), ConfirmationWord, StringComparison.CurrentCultureIgnoreCase);

    public void Refresh() => Update();

    /// <summary>Puts the disks into the queue and shows it.</summary>
    public async Task StartAsync()
    {
        if (_isStarting || !IsConfirmed)
        {
            return;
        }

        _isStarting = true;
        Update();
        try
        {
            _message.Hide();
            var window = Ui.WindowOf(this) as MainWindow;
            await WipeService.AddAsync(_devices, new WipePlan(Method, Method == WipeMethodId.Firmware ? Verification.Sample : Verification, _note.Text ?? ""));
            window?.ShowQueue();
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
            _isStarting = false;
            Update();
        }
    }

    private static TextBlock Heading(string text) => new TextBlock { Text = text, Margin = new Thickness(0, 4, 0, 8) }.Themed("MatText.SectionTitle");

    private static ScrollViewer Scroll(Control content) => new() { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    private static Control Row(WipeMethodId method)
    {
        var passes = DataTable.Badge(Texts.Passes(method));
        passes.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(passes, 1);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Children = { Look.Strong(Texts.Method(method)), passes } };
        return new StackPanel { Spacing = 4, Children = { head, Look.Muted(Texts.MethodHint(method)) } };
    }

    private Border DiskList()
    {
        var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var device in _devices)
        {
            var size = Look.Muted(Texts.DiskSize(device.Size), wrap: false);
            size.VerticalAlignment = VerticalAlignment.Top;
            size.Margin = new Thickness(0, 2, 0, 0);
            Grid.SetColumn(size, 1);
            var name = Look.DiskName(device.Model, string.Join(" · ", new[] { device.Serial, Texts.OnDisk(device) }.Where(part => part.Length > 0 && part != "–")));
            list.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Children = { name, size } });
        }

        var scroll = Scroll(list);
        scroll.MaxHeight = 250;
        return new Border { Child = scroll, Margin = new Thickness(0, 0, 0, 12) }.Themed("MatCard");
    }

    private void ShowVolumes()
    {
        var mounted = _devices.SelectMany(device => device.Volumes).Where(volume => volume.MountPoint.Length > 0).Select(volume => $"{volume.MountPoint} {volume.Label}".Trim()).ToList();
        if (mounted.Count > 0)
        {
            _volumes.Show(_devices.Count == 1
                ? F("Auf der Platte liegen noch Laufwerke: {0}. Alles darauf geht verloren.", "There are still drives on the disk: {0}. Everything on them will be lost.", string.Join(", ", mounted))
                : F("Auf den Platten liegen noch Laufwerke: {0}. Alles darauf geht verloren.", "There are still drives on the disks: {0}. Everything on them will be lost.", string.Join(", ", mounted)), InfoSeverity.Warning);
        }
    }

    private void Update()
    {
        var method = Method;
        var isFirmware = method == WipeMethodId.Firmware;
        _verification.IsVisible = !isFirmware;
        _verification.IsEnabled = !_isStarting;
        _verificationField.Hint = isFirmware
            ? T("Vorher und nachher werden 2000 Stellen gelesen. Steht irgendwo noch dasselbe, gilt die SSD nicht als gelöscht.", "2000 places are read before and after. If one of them still holds the same, the SSD does not count as erased.")
            : Texts.VerifyHint(Verification);
        var longest = Texts.Duration(_devices.Max(device => WipeService.EstimateSeconds(device, method, Verification)));
        _estimate.Text = $"{Texts.DiskSize(_devices.Sum(device => device.Size))} · "
                         + (_devices.Count == 1 ? F("dauert geschätzt {0}", "takes an estimated {0}", longest) : F("die langsamste braucht geschätzt {0}", "the slowest takes an estimated {0}", longest));
        ShowHint(isFirmware);
        _start.IsEnabled = IsConfirmed && !_isStarting;
        foreach (var control in new Control[] { _methods, _note, _confirm, _back })
        {
            control.IsEnabled = !_isStarting;
        }
    }

    private void ShowHint(bool isFirmware)
    {
        var solid = _devices.Count(device => device.IsSolidState == true || device.Bus == DiskBus.SdCard || device is { Bus: DiskBus.Usb, IsRemovable: true });
        var hints = new List<string>();
        if (!isFirmware && solid > 0)
        {
            hints.Add((solid == _devices.Count
                          ? T("SSDs und Sticks halten Speicher in Reserve, den Überschreiben nicht erreicht.", "SSDs and sticks keep memory in reserve that overwriting does not reach.")
                          : F("{0} davon sind SSDs oder Sticks. Sie halten Speicher in Reserve, den Überschreiben nicht erreicht.", "{0} of them are SSDs or sticks. They keep memory in reserve that overwriting does not reach.", solid))
                      + " " + T("Bei sehr vertraulichen Daten zerstöre sie danach.", "Destroy them afterwards when the data is highly confidential."));
        }

        if (_devices.Any(device => device.Bus == DiskBus.Raid))
        {
            hints.Add(T("Hinter einem RAID-Controller sieht ThixShred nur den Verbund, nicht die einzelnen Platten.", "Behind a RAID controller ThixShred only sees the array, not the single disks."));
        }

        if (hints.Count > 0)
        {
            _hint.Show(string.Join("\n", hints), InfoSeverity.Info);
        }
        else
        {
            _hint.Hide();
        }
    }
}
