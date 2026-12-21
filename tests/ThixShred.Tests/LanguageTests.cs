using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixShred.Core.Business;
using ThixShred.Core.Models;
using ThixShred.Pages;

namespace ThixShred.Tests;

/// <summary>
/// ThixShred in English (MatDesign docs/LANGUAGES.md, section 6): every page and tab of the main window, opened with the sample disks, shows no German text: no ä, ö, ü or ß and
/// none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and header of a control, a
/// watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields.
/// The tests run one after the other (TestData: no parallel tests), so switching the language of the process here touches no other test.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Laufwerk|Laufwerke|Sicherung|Sicherungen|Profil|Verlauf|Schreiben|Stick erstellen|Formatieren|Prüfen|Auswerfen|Eigene|Datei|Dateien|Ordner|Einstellungen|Allgemein|Erweitert|Speichern|Zurück|Abbrechen|Neu|Bearbeiten|Suchen|Strg|Uhr|Anmelden|Trennen|Verbinden|Verbindungen?|Bitte|Images herunterladen|Neueste|Benutzer|Zeitzone|Tastatur|Konto)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_page_and_tab_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        DiskService.ListForTests = () => SampleData.Disks;
        DiskService.Refresh();
        DiskService.Protect([SampleData.Protected], true);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        void Look(TopLevel top, string where)
        {
            Settle(top, false);
            foreach (var text in TextsOf(top).Where(text => !Allowed.Contains(text) && GermanWord().IsMatch(text)))
            {
                found.Add($"{where}: {text}");
            }
        }

        var window = new MainWindow { Width = 1180, Height = 1700 }; // tall: rows out of sight are not there and would not be read
        window.ShowFromTray();
        Look(window, "Disks");
        SmartService.ReadForTests = SampleData.HealthOf;
        Task.WaitAll([.. SampleData.Disks.Select(SmartService.RefreshAsync)]);
        window.DisksPage.Refresh();
        Look(window, "Disks with their health");
        foreach (var disk in SampleData.Disks.Where((_, index) => index is 3 or 9 or 16 or 39 or 41))
        {
            window.ShowDisk(disk);
            Look(window, $"Disk {disk.Number}");
        }

        window.ShowPlan([.. SampleData.Disks.Skip(2)]);
        Look(window, "Plan");
        window.ShowPlan([.. SampleData.Disks.Where(disk => disk is { Bus: DiskBus.Nvme, IsSystem: false }).Take(1)]);
        Look(window, "Plan of an SSD");
        WipeService.ShowSample(SampleData.Jobs());
        window.ShowQueue();
        Look(window, "Queue as tiles");
        SettingsService.Remember(settings => settings with { ShowsTiles = false });
        window.QueuePage.Refresh();
        Look(window, "Queue as a list");
        window.ShowLog();
        Look(window, "Log");
        window.ShowDisks();
        Look(window, "Disks in the queue");
        using (var pages = Reports.CertificateSheet.Create([.. SampleData.Jobs().Select(sample => sample.Job with { Contents = "", Note = "" })]))
        {
            foreach (var text in pages.Texts.Where(text => GermanWord().IsMatch(text)))
            {
                found.Add($"Certificate: {text}");
            }
        }

        foreach (var text in StateTexts().Where(text => GermanWord().IsMatch(text)))
        {
            found.Add($"States: {text}");
        }

        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.WipingTab, SettingsPage.CertificatesTab, SettingsPage.ConnectionsTab, SettingsPage.UpdatesTab })
        {
            window.ShowSettings(tab);
            Look(window, $"Settings, {tab}");
        }

        window.SettingsPage.Tabs.SelectedItem = window.SettingsPage.Tabs.Items.OfType<TabItem>().Last();
        Look(window, "Settings, advanced");
        window.ShowAbout();
        Look(window, "About");
        window.IsExiting = true;
        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    /// <summary>The words of every state, problem, method and reason, which no page shows at rest.</summary>
    private static IEnumerable<string> StateTexts()
    {
        foreach (var method in Enum.GetValues<WipeMethodId>())
        {
            yield return $"{Texts.Method(method)} {Texts.MethodHint(method)} {Texts.Passes(method)}";
        }

        foreach (var verification in Enum.GetValues<Verification>())
        {
            yield return $"{Texts.Verify(verification)} {Texts.VerifyHint(verification)}";
        }

        foreach (var state in Enum.GetValues<WipeState>())
        {
            foreach (var problem in Enum.GetValues<WipeProblem>())
            {
                var job = new WipeJob { State = state, Problem = problem, Unwritten = [new ByteRange(0, 4096)], Unverified = [new ByteRange(0, 4096)] };
                yield return $"{Texts.State(state)} {Texts.Outcome(job)} {Texts.Outcome(job with { Started = DateTimeOffset.UnixEpoch, Compared = 4096 })} {Texts.Outcome(job with { Method = WipeMethodId.Firmware })}";
            }
        }

        var incomplete = new WipeJob { State = WipeState.Incomplete, Size = 1L << 40, Unverified = [new ByteRange(0, 4096)] };
        foreach (var job in new[]
                 {
                     incomplete, incomplete with { Unreadable = [] }, incomplete with { Unreadable = [], Size = 1 << 30, Unverified = [new ByteRange(1 << 29, 4096)] }, incomplete with { Unreadable = incomplete.Unverified },
                     incomplete with { Unreadable = incomplete.Unverified, HealthAfter = new HealthReport { PendingSectors = 1 } }, incomplete with { HealthAfter = new HealthReport { PendingSectors = 2 } },
                 })
        {
            yield return Texts.OutcomeAndWayOut(job);
        }

        foreach (var phase in Enum.GetValues<WipePhase>())
        {
            yield return Texts.Step(new WipeJob { Phase = phase, Method = WipeMethodId.Dod }) + Texts.Step(new WipeJob { Phase = phase });
        }

        foreach (var id in Enumerable.Range(0, 256).Concat(Enumerable.Range(1000, 15)).Concat(Enumerable.Range(2000, 12)))
        {
            yield return $"{SmartTexts.Name(id)} {SmartTexts.Raw(new SmartValue(id, 31))}";
        }

        foreach (var source in Enum.GetValues<SmartSource>())
        {
            yield return SmartTexts.Source(source);
        }

        yield return DiskService.WhyNot(new DiskDevice { IsSystem = true })!;
        yield return DiskService.WhyNot(new DiskDevice { IsReadOnly = true })!;
        yield return DiskService.WhyNot(SampleData.Protected)!;
        foreach (var seconds in new[] { 5d, 500, 50_000, 500_000 })
        {
            yield return Texts.Duration(seconds);
        }
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    private static void Settle(TopLevel top, bool longer)
    {
        for (var round = 0; round < (longer ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(longer ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        top.UpdateLayout();
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(TopLevel top)
    {
        var controls = top.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(top.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
