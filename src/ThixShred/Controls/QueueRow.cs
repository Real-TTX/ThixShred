using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixShred.Core.Models;

namespace ThixShred.Controls;

/// <summary>
/// A disk in the queue. The numbers change twice a second for forty disks at once, so the cells are not built anew: each one listens to its row as long as it is on the screen, and only its words change.
/// </summary>
internal sealed class QueueRow(WipeJob job)
{
    /// <summary>A disk that has finished nothing for this long seems to hang.</summary>
    private const double SilentAfter = 30;

    /// <summary>From here on a hard disk should get more air.</summary>
    private const int Warm = 55;

    private event Action? Updated;

    private bool IsSilent => Job.State == WipeState.Running && Live.SilentSeconds >= SilentAfter && Job.Method != WipeMethodId.Firmware;

    public Guid Id => Job.Id;

    public WipeJob Job { get; private set; } = job;

    public WipeLive Live { get; private set; } = new();

    public void Update(WipeJob current, WipeLive live)
    {
        if (ReferenceEquals(Job, current) && ReferenceEquals(Live, live))
        {
            return;
        }

        (Job, Live) = (current, live);
        Updated?.Invoke();
    }

    /// <summary>The whole row as a small tile: the disk, its bar, its speed and the rest of the time. Forty of them fit on a screen.</summary>
    public Control Tile()
    {
        var icon = new MatIcon { Size = 15, VerticalAlignment = VerticalAlignment.Center };
        var name = Look.Strong(Texts.Name(Job.Model), MatTokens.Type.FsSm);
        var temperature = Look.Muted("", MatTokens.Type.FsXs, wrap: false);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(temperature, 2);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6, Children = { icon, name, temperature } };
        var serial = Look.Muted($"{Texts.DiskSize(Job.Size)} · {(Job.Serial.Length > 0 ? Job.Serial : T("ohne Seriennummer", "no serial number"))}", MatTokens.Type.FsXs, wrap: false);
        var bar = new ProgressBar { Maximum = 1, Height = 5, MinWidth = 40, Margin = new Thickness(0, 4, 0, 2) }.Themed("MatProgress");
        AutomationProperties.SetName(bar, T("Fortschritt", "Progress"));
        var left = new TextBlock { FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var right = Look.Muted("", MatTokens.Type.FsXs, wrap: false);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 1);
        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { left, right } };
        return Bind(new StackPanel { Spacing = 2, Children = { head, serial, bar, foot } }, () =>
        {
            var isRunning = Job.State == WipeState.Running;
            var needsLook = IsSilent || Live.IsTooHot;
            var (symbol, colour) = needsLook ? ("alert", "Mat.WarningText") : Texts.StateLook(Job.State);
            icon.Icon = symbol;
            icon.Use(MatIcon.ForegroundProperty, colour);
            temperature.Text = Job.IsActive && Live.Temperature is { } degrees ? $"{degrees} °C" : "";
            bar.Value = Job.State is WipeState.Erased ? 1 : Job.Fraction;
            bar.IsIndeterminate = isRunning && Job.Method == WipeMethodId.Firmware;
            bar.Opacity = Job.IsFinished ? 0.45 : 1;
            left.Text = Live.IsTooHot ? T("Kühlt ab", "Cooling") : IsSilent ? T("Antwortet nicht", "No answer") : isRunning && Live.Speed > 0 ? Texts.Speed(Live.Speed) : isRunning ? Texts.Step(Job) : Texts.State(Job.State);
            left.Use(TextBlock.ForegroundProperty, isRunning && !needsLook ? "Mat.Text" : colour);
            right.Text = isRunning && Live.RemainingSeconds is { } seconds ? $"{Texts.Percent(Job.Fraction)} · {Texts.Duration(seconds)}" : Job.IsActive ? Texts.Percent(Job.Fraction)
                : Job.IsFinished && Job.ActiveSeconds > 0 ? Texts.Duration(Job.ActiveSeconds) : "";
            ToolTip.SetTip(head, $"{Job.Model}\n{Texts.Method(Job.Method)}\n{(Job.IsActive ? Texts.Step(Job) : Job.State == WipeState.Waiting ? Texts.State(Job.State) : Texts.OutcomeAndWayOut(Job))}");
        });
    }

    /// <summary>The bar with what the disk is doing and how far it is; for one that ended or stopped, what came out.</summary>
    public Control ProgressCell()
    {
        var bar = new ProgressBar { Maximum = 1, Height = 5, MinWidth = 40 }.Themed("MatProgress");
        AutomationProperties.SetName(bar, T("Fortschritt", "Progress"));
        var icon = new MatIcon { Size = 14, VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var percent = Look.Muted("", wrap: false);
        Grid.SetColumn(words, 1);
        Grid.SetColumn(percent, 2);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6, Children = { icon, words, percent } };
        var detail = Look.Muted("", MatTokens.Type.FsXs, wrap: false);
        return Bind(new StackPanel { Spacing = 3, Children = { line, bar, detail } }, () =>
        {
            var isFirmware = Job.Method == WipeMethodId.Firmware;
            var isRunning = Job.State == WipeState.Running;
            var isSilent = IsSilent;
            var (name, colour) = isSilent || Live.IsTooHot ? ("alert", "Mat.WarningText") : Texts.StateLook(Job.State);
            icon.Icon = name;
            icon.Use(MatIcon.ForegroundProperty, colour);
            words.Use(TextBlock.ForegroundProperty, isRunning && !isSilent && !Live.IsTooHot ? "Mat.Text" : colour);
            words.Text = isSilent ? F("Antwortet seit {0} nicht", "No answer for {0}", Ui.FormatDuration(TimeSpan.FromSeconds(Live.SilentSeconds)))
                : Live.IsTooHot ? T("Zu heiß, kühlt ab", "Too hot, cooling down")
                : isRunning ? Texts.Step(Job)
                : Job.State == WipeState.Paused ? $"{Texts.State(Job.State)} · {Texts.Step(Job)}" : Texts.State(Job.State);
            percent.IsVisible = !Job.IsFinished && Job.Started is not null && !isFirmware;
            percent.Text = Texts.Percent(Job.Fraction);
            bar.IsVisible = percent.IsVisible || (isRunning && isFirmware);
            bar.IsIndeterminate = isRunning && isFirmware;
            bar.Value = Job.Fraction;
            var hasDefects = !Job.IsFinished && Job.Unwritten.Count > 0;
            detail.Text = Job.IsFinished || Job.State == WipeState.Interrupted ? Texts.Outcome(Job)
                : hasDefects ? F("{0} lassen sich nicht beschreiben", "{0} cannot be written", Ui.FormatSize(Job.UnwrittenBytes)) : Texts.Method(Job.Method);
            detail.Use(TextBlock.ForegroundProperty, hasDefects || Job.State is WipeState.Incomplete or WipeState.Failed ? "Mat.DangerText" : "Mat.TextMuted");
            ToolTip.SetTip(detail, Job.IsFinished ? Texts.OutcomeAndWayOut(Job) : detail.Text);
        });
    }

    /// <summary>The speed now; when the disk is done, its average.</summary>
    public Control SpeedCell()
    {
        var now = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        var average = Look.Muted("", MatTokens.Type.FsXs, wrap: false);
        average.HorizontalAlignment = HorizontalAlignment.Right;
        return Bind(new StackPanel { Spacing = 2, Children = { now, average } }, () =>
        {
            var isRunning = Job.State == WipeState.Running;
            now.Text = isRunning ? Texts.Speed(Live.Speed) : Job.IsFinished ? Texts.Speed(Job.AverageSpeed) : "–";
            now.FontWeight = isRunning ? FontWeight.SemiBold : FontWeight.Normal;
            average.IsVisible = Job.AverageSpeed > 0;
            average.Text = Job.IsFinished ? T("im Schnitt", "on average") : $"Ø {Texts.Speed(Job.AverageSpeed)}";
        });
    }

    public Control CurveCell()
    {
        var curve = new SpeedCurve { Height = 30 };
        AutomationProperties.SetName(curve, T("Tempo über den Fortschritt", "Speed over the progress"));
        return Bind(curve, () =>
        {
            curve.Points = Job.Curve;
            var measured = Job.Curve.Where(point => point > 0).ToList();
            ToolTip.SetTip(curve, measured.Count < 2 ? null : F("Am schnellsten {0}, am langsamsten {1}", "Fastest {0}, slowest {1}", Texts.Speed(measured.Max()), Texts.Speed(measured.Min())));
        });
    }

    /// <summary>The rest of the time; when the disk is done, how long it took.</summary>
    public Control RestCell()
    {
        var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
        return Bind(text, () =>
        {
            text.Text = Job.IsFinished ? Job.Started is null ? "–" : Texts.Duration(Job.ActiveSeconds) : Job.State == WipeState.Running && Live.RemainingSeconds is { } seconds ? Texts.Duration(seconds) : "–";
            text.Use(TextBlock.ForegroundProperty, Job.IsFinished ? "Mat.TextMuted" : "Mat.Text");
            ToolTip.SetTip(text, Job.IsFinished ? T("So lange hat es gedauert", "How long it took") : null);
        });
    }

    public Control TemperatureCell()
    {
        var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        return Bind(text, () =>
        {
            text.Text = Job.IsActive && Live.Temperature is { } temperature ? temperature.ToString(Culture) : "–";
            var isWarm = Job.IsActive && Live.Temperature >= Warm && Job.IsSolidState != true;
            text.Use(TextBlock.ForegroundProperty, isWarm ? "Mat.WarningText" : "Mat.TextMuted");
            text.FontWeight = isWarm ? FontWeight.SemiBold : FontWeight.Normal;
            ToolTip.SetTip(text, isWarm ? T("Die Platte ist sehr warm. Sorge für mehr Luft.", "The disk is very warm. Give it more air.") : null);
        });
    }

    private TControl Bind<TControl>(TControl control, Action update)
        where TControl : Control
    {
        update();
        control.AttachedToVisualTree += (_, _) =>
        {
            update();
            Updated += update;
        };
        control.DetachedFromVisualTree += (_, _) => Updated -= update;
        return control;
    }
}
