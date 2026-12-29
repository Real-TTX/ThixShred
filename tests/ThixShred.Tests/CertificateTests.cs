using System.Net;
using System.Net.Http.Json;
using Avalonia.Headless.XUnit;
using MatCloud.Contract;
using MatCloud.Contract.Drive;
using SkiaSharp;
using ThixShred.Core.Business;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;
using ThixShred.Reports;

namespace ThixShred.Tests;

/// <summary>The PDFs that make themselves – on this computer and in MatCloud –, and that none of them says more than is true.</summary>
public sealed class CertificateTests : IDisposable
{
    private static readonly WipePlan Zeros = new(WipeMethodId.Zeros, Verification.Full, "Auftrag 7");

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CertificateTests()
    {
        CloudService.HandlerForTests = () => _cloud;
        TokenStore.UseMemoryForTests(true);
        CertificateKeeper.Start();
    }

    private string Folder => Path.Combine(_data.Folder, "ThixShred");

    private List<string> Files => Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)] : [];

    public void Dispose()
    {
        CertificateKeeper.Stop();
        CloudService.StopAsync().Wait();
        CloudService.ResetForTests();
        CloudService.HandlerForTests = null;
        TokenStore.UseMemoryForTests(false);
        _data.Dispose();
    }

    // ---- On this computer ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_disk_gets_its_pdf_the_moment_it_is_done_and_the_queue_a_list()
    {
        var good = _data.Connect("SN-1", model: "ST4000NM0035");
        var bad = _data.Connect("SN/2", model: "WDC: Red");
        _data.Contents[bad.Id].DefectAt = 1 << 20;
        await WipeService.AddAsync([good, bad], Zeros);
        await TestData.Until(() => Files.Count == 3 && WipeService.History.All(job => job.CertificatePath.Length > 0), "three PDFs");
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        Assert.Contains($"{day} ST4000NM0035 SN-1 gelöscht.pdf", Files);
        Assert.Contains($"{day} WDC- Red SN-2 NICHT gelöscht.pdf", Files);
        Assert.Contains(Files, name => name.EndsWith("Übersicht 2 Platten.pdf", StringComparison.Ordinal));
        Assert.All(Files, name => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Folder, name)), 0, 4)));
        Assert.All(WipeService.History, job => Assert.Equal(job.CertificatePath, CertificateKeeper.PathOf(job)));

        // the same disk once more: the first certificate stays
        await WipeService.AddAsync([good], Zeros);
        await TestData.Until(() => Files.Contains($"{day} ST4000NM0035 SN-1 gelöscht (2).pdf"), "a second PDF of the disk");
    }

    /// <summary>The fonts of Linux are wider than those of Windows: numbers and dates broke in the middle.</summary>
    [Fact]
    public async Task No_number_and_no_date_of_the_list_is_torn_apart()
    {
        SettingsService.Update(settings => settings with { SavesCertificates = false }); // no file is written behind this test
        await WipeService.AddAsync([_data.Connect("ZC1B4547"), _data.Connect("ZC1B4548")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 2, "two disks");
        using var pages = CertificateSheet.Create(WipeService.History);
        Assert.All(WipeService.History, job =>
        {
            Assert.Equal(20, job.CertificateNumber.Length);
            Assert.Contains(job.CertificateNumber, pages.CellLines);
        });
        Assert.Equal(2, pages.CellLines.Count(line => System.Text.RegularExpressions.Regex.IsMatch(line, @"^\d\d\.\d\d\.\d{4},$")));
    }

    [Fact]
    public async Task Turned_off_or_canceled_nothing_is_written_and_a_missing_drive_is_told()
    {
        SettingsService.Update(settings => settings with { SavesCertificates = false });
        var device = _data.Connect("SN-1");
        await WipeService.AddAsync([device], Zeros);
        await TestData.Until(() => WipeService.History.Count == 1, "done");
        await Task.Delay(200);
        Assert.Empty(Files);

        // the chosen folder cannot be made: a file stands in its place
        var blocked = Path.Combine(_data.Folder, "blocked");
        await File.WriteAllTextAsync(blocked, "");
        SettingsService.Update(settings => settings with { SavesCertificates = true, CertificateFolder = Path.Combine(blocked, "pdf") });
        string? told = null;
        CertificateKeeper.Failed += OnFailed;
        await WipeService.AddAsync([device], Zeros);
        await TestData.Until(() => told is not null, "the failure is told");
        CertificateKeeper.Failed -= OnFailed;
        Assert.Contains("blocked", told, StringComparison.Ordinal);
        Assert.Equal("", WipeService.History[0].CertificatePath);
        Assert.True(File.Exists(CertificateKeeper.PathOf(WipeService.History[0]))); // it can still be opened

        Assert.Equal("CertificateFolder", Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { CertificateFolder = "pdf" })).Field);

        void OnFailed(object? sender, string message) => told = message;
    }

    [Fact]
    public async Task Certificates_move_along_from_the_folder_of_earlier_versions_and_nothing_else_does()
    {
        await WipeService.AddAsync([_data.Connect("SN-1")], Zeros);
        await TestData.Until(() => WipeService.History is [{ CertificatePath.Length: > 0 }], "the PDF");
        var job = WipeService.History[0];
        CertificateKeeper.Stop();

        // as 0.1.15 left it: with a list, with files of the person, and with one of the same name in the new folder
        var former = Directory.CreateDirectory(Path.Combine(_data.Folder, "Löschzertifikate")).FullName;
        var name = Path.GetFileName(job.CertificatePath);
        File.Move(job.CertificatePath, Path.Combine(former, name));
        WipeService.KeepCertificate(job.Id, Path.Combine(former, name));
        await File.WriteAllTextAsync(Path.Combine(Folder, name), "another one");
        await File.WriteAllTextAsync(Path.Combine(former, "2026-12-19 1530 Übersicht 2 Platten.pdf"), "list");
        await File.WriteAllTextAsync(Path.Combine(former, "Vertrag.pdf"), "of the person");
        var other = Directory.CreateDirectory(Path.Combine(_data.Folder, "Certificates of erasure")).FullName;
        await File.WriteAllTextAsync(Path.Combine(other, "2026-12-19 Disk SN erased.pdf"), "English");

        CertificateKeeper.Start();
        await TestData.Until(() => Files.Count == 4 && !Directory.Exists(other), "the files in the new folder");
        Assert.Equal(["Vertrag.pdf"], Directory.GetFiles(former).Select(Path.GetFileName));
        Assert.Contains("2026-12-19 1530 Übersicht 2 Platten.pdf", Files);
        Assert.Equal("another one", await File.ReadAllTextAsync(Path.Combine(Folder, name)));
        await TestData.Until(() => WipeService.History[0].CertificatePath.EndsWith("gelöscht (2).pdf", StringComparison.Ordinal), "the entry knows the new place");
        Assert.True(File.Exists(WipeService.History[0].CertificatePath));
    }

    [AvaloniaFact]
    public void Without_an_organization_and_a_customer_the_certificate_keeps_to_the_erasure()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        string[] people = ["Durchgeführt von", "Kunde", "Ort, Datum", "Organisation"];
        var plain = Read("plain", job with { Performer = Party.Nobody, Customer = Party.Nobody, Operator = "", Note = "" });
        Assert.DoesNotContain(plain, text => people.Contains(text) || text.StartsWith("Unterschrift", StringComparison.Ordinal) || text == "Gelöscht von" || text == "Bearbeitung");
        Assert.Contains("ThixShred", plain);
        Assert.Contains("Verlauf", plain);
        Assert.Contains("GELÖSCHT", plain);

        // a name alone belongs to the erasure, nobody signs
        var named = Read("named", job with { Performer = Party.Nobody, Customer = Party.Nobody });
        Assert.Equal(2, named.Count(text => text == "Gelöscht von")); // page one and the record
        Assert.DoesNotContain(named, people.Contains);

        // only one side: the other is not even a heading
        var customer = Read("customer", job with { Performer = Party.Nobody });
        Assert.DoesNotContain("Durchgeführt von", customer);
        Assert.Contains("Ort, Datum", customer);
        var performer = Read("performer", job with { Customer = Party.Nobody });
        Assert.DoesNotContain("Kunde", performer);
        Assert.Contains("Unterschrift (Anna Berger)", performer);

        // the same holds for the list of a queue
        using var list = CertificateSheet.Create([.. Enumerable.Repeat(job with { Performer = Party.Nobody, Customer = Party.Nobody }, 2)]);
        Assert.DoesNotContain(list.Texts, people.Contains);

        Read("bad", SampleData.Jobs().Select(sample => sample.Job).Single(candidate => candidate.State == WipeState.Incomplete) with { Performer = Party.Nobody, Customer = Party.Nobody });
        Read("itself", SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Firmware }));

        static List<string> Read(string name, WipeJob paper)
        {
            using var pages = CertificateSheet.Create([paper]);
            if (Environment.GetEnvironmentVariable("THIXSHRED_SCREENSHOTS") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                CertificateSheet.Save([paper], Path.Combine(folder, $"certificate-{name}.pdf"));
                for (var page = 0; page < pages.Count; page++)
                {
                    using var picture = pages.Picture(page, 1.4f);
                    picture.Save(Path.Combine(folder, $"certificate-{name}-{page + 1}.png"));
                }
            }

            return [.. pages.Texts];
        }
    }

    /// <summary>The disks of 21.12.2026: written everywhere, a few KB could not be read back. "Destroy it" alone told neither why nor what else helps.</summary>
    [AvaloniaFact]
    public void An_incomplete_disk_says_why_and_what_helps()
    {
        const long tb = 4_000_787_030_016;
        ByteRange[] places = [new(3_768_023_670_784, 4096), new(3_771_924_893_696, 4096)];
        var bad = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod }) with
        {
            State = WipeState.Incomplete, Size = tb, Unverified = places, Unreadable = places, HealthAfter = new HealthReport { PendingSectors = 6 },
        };
        Assert.Equal("8,00 KB ließen sich nicht zurücklesen. Die Platte meldet selbst 6 defekte Sektoren. Dort können alte Daten stehen.", Texts.Outcome(bad));
        Assert.Equal("Zerstöre die Platte mechanisch. Oder lösche sie noch einmal mit der Prüfung „Alles zurücklesen“: Beim Schreiben ersetzt sie defekte Sektoren oft durch Reserve.", Texts.WayOut(bad));
        Assert.Contains("Vermutlich sind dort Sektoren defekt.", Texts.Outcome(bad with { HealthAfter = null, HealthBefore = null }), StringComparison.Ordinal);
        Assert.Contains("einen defekten Sektor.", Texts.Outcome(bad with { HealthAfter = new HealthReport { PendingSectors = 1 } }), StringComparison.Ordinal);

        // erased by an older version: nobody wrote down why, what the disk told afterwards does
        var old = bad with { Unreadable = null };
        Assert.Equal("8,00 KB ließen sich nicht bestätigen. Die Platte meldet selbst 6 defekte Sektoren. Dort können alte Daten stehen.", Texts.Outcome(old));
        Assert.Equal(Texts.WayOut(bad), Texts.WayOut(old));
        var unknown = old with { HealthBefore = null, HealthAfter = null };
        Assert.Equal(("8,00 KB ließen sich nicht bestätigen. Dort können alte Daten stehen.", "Zerstöre die Platte mechanisch."), (Texts.Outcome(unknown), Texts.WayOut(unknown)));

        // read, but something else: at the edge it may be a new partition table, elsewhere the disk does not keep what is written
        var table = bad with { Unverified = [new ByteRange(0, 20480), new ByteRange(tb - 20480, 20480)], Unreadable = [], HealthAfter = null, HealthBefore = null };
        Assert.Equal("40,0 KB enthalten etwas anderes, als geschrieben wurde. Dort können alte Daten stehen.", Texts.Outcome(table));
        Assert.Contains("eine neue Partitionstabelle", Texts.WayOut(table), StringComparison.Ordinal);
        Assert.StartsWith("Lösche die Platte noch einmal", Texts.WayOut(table with { Unverified = places }), StringComparison.Ordinal);

        // what cannot even be written has no second way, and a disk that is erased needs none
        Assert.Equal("Zerstöre die Platte mechanisch.", Texts.WayOut(bad with { Unwritten = places }));
        Assert.Equal("8,00 KB ließen sich nicht überschreiben. Die Platte meldet selbst 6 defekte Sektoren. Dort können alte Daten stehen.", Texts.Outcome(bad with { Unwritten = places })); // told once
        Assert.Equal("", Texts.WayOut(bad with { State = WipeState.Erased }));

        // it stands on the paper, with the reason for every place, and fits into a notification of Windows
        using var paper = CertificateSheet.Create([bad with { Unverified = [places[0], new ByteRange(places[1].Start, 8192), new ByteRange(3_900_000_000_000, 4096)] }]);
        Assert.Contains(paper.Texts, text => text.Contains("Alles zurücklesen", StringComparison.Ordinal));
        Assert.Equal(["nicht lesbar", "teils nicht lesbar", "anderer Inhalt"], paper.Texts.Where(text => text is "nicht lesbar" or "teils nicht lesbar" or "anderer Inhalt"));
        using var before = CertificateSheet.Create([old]);
        Assert.DoesNotContain("Grund", before.Texts);
        Assert.InRange($"{Texts.Name(bad.Model)} {bad.Serial}: {Texts.Outcome(bad with { Unwritten = [new ByteRange(0, 4096)], Unreadable = [places[0]] })}".Length, 1, 255);
        if (Environment.GetEnvironmentVariable("THIXSHRED_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            for (var page = 0; page < 2; page++)
            {
                using var picture = paper.Picture(page, 1.2f);
                picture.Save(Path.Combine(folder, $"certificate-incomplete-{page + 1}.png"));
            }
        }
    }

    [AvaloniaFact]
    public void A_certificate_never_says_more_than_was_done()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        IReadOnlyList<string> Read(WipeJob paper)
        {
            using var pages = CertificateSheet.Create([paper]);
            return [.. pages.Texts];
        }

        Assert.Contains(Read(job with { Verification = Verification.Full }), text => text.EndsWith("Das Ergebnis wurde vollständig zurückgelesen und geprüft.", StringComparison.Ordinal));
        Assert.Contains(Read(job), text => text.EndsWith("Das Ergebnis wurde an einer Stichprobe von 10 % geprüft.", StringComparison.Ordinal));
        Assert.Contains(Read(job with { Verification = Verification.None, Compared = 0 }), text => text.EndsWith("Das Ergebnis wurde nicht zurückgelesen.", StringComparison.Ordinal));

        // what overwriting cannot reach is told
        Assert.Contains(Read(job with { HealthAfter = job.HealthAfter! with { ReallocatedSectors = 112 } }), text => text.StartsWith("Die Platte hat 112 defekte Sektoren", StringComparison.Ordinal));
        Assert.Contains(Read(job with { IsSolidState = true }), text => text.StartsWith("Eine SSD hält Reservebereiche zurück", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void A_warm_disk_is_not_called_bad_on_its_certificate()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        IReadOnlyList<string> Read(params SmartValue[] values)
        {
            var health = new HealthReport { Source = SmartSource.Ata, Values = values, PowerOnHours = 5, PredictsFailure = values.Any(value => value.HasFailed) }.Judge();
            using var pages = CertificateSheet.Create([job with { HealthBefore = health, HealthAfter = health }]);
            return [.. pages.Texts.SkipWhile(text => text != "SMART-Werte vorher und nachher").TakeWhile(text => text != "Computer")];
        }

        // the temperature of a Seagate at its limit: only its own line says so
        var airflow = new SmartValue(SmartId.AirflowTemperature, 56, 44, 40, 45);
        var warm = Read(airflow);
        Assert.Equal((2, 1), (warm.Count(text => text == "Gut"), warm.Count(text => text == "Auffällig"))); // the health before and after; the line
        Assert.DoesNotContain("Schlecht", warm);
        Assert.Equal(3, Read(airflow with { IsPrefailure = true }).Count(text => text == "Schlecht"));

        // 254 is no mark: there is nothing to judge
        var unrated = Read(airflow with { IsPrefailure = true, Current = 254, Threshold = 254 });
        Assert.Equal((2, 0, 0), (unrated.Count(text => text == "Gut"), unrated.Count(text => text == "Auffällig"), unrated.Count(text => text == "Schlecht")));
    }

    /// <summary>Everything that stands on the certificate of nwipe (ShredOS): the person asked for all of it.</summary>
    [AvaloniaFact]
    public void The_certificate_holds_everything_the_one_of_ShredOS_holds()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod });
        using var pages = CertificateSheet.Create([job]);
        var all = string.Join('\n', pages.Texts);
        foreach (var text in new[]
                 {
                     "Berger IT-Service", "Lindenstraße 12", "Anna Berger", "+49 221 5550123", // who erases: name, address, contact, phone
                     "Stadtwerke Musterstadt", "Am Hafen 3", "Jonas Weber", "+49 30 5550177", // the customer
                     $"{job.Model}:{job.Serial}", // the barcode
                     "Modell", "Seriennummer", "Größe, sichtbar", "Größe, tatsächlich", "4.000.787.030.016 Byte", "HDD, SAS", // the disk
                     "Beginn", "Ende", "Dauer", "Ergebnis", "Verfahren", "Zufallsgenerator", "AES-128 im Zählermodus", "Letzter Durchgang", "Zufallsdaten", "Prüfung", "Stichprobe (10 %)", // the erasure
                     "Mindestens einmal gelöscht", "(100 %)", "3 von 3 erledigt", "Versteckte Bereiche (HPA/DCO)", "Tempo im Schnitt", "Schreiben 0, Cache leeren 0, Prüfen 0; neu versucht 0",
                     "Unterschrift (Anna Berger)", "Gelöscht von", "Auftrag 2026-118", $"ThixShred {job.Version}", // who signs, the tag, the program
                     "Tempo über den Fortschritt", "Temperatur über den Fortschritt", "Kleinster Wert", "Schnitt ", // the profile
                     "SMART-Werte vorher und nachher", "Betriebsstunden", "Höchste erlaubte Temperatur", // everything the disk tells
                     "Supermicro", "S412987X1A05512", "3A5B7C1D-4E2F-4A60-9B8C-7D6E5F4A3B2C", "1.4a", "X12SPA-TF", "Server", "Xeon", "3000 MHz", // the computer
                 })
        {
            Assert.True(all.Contains(text, StringComparison.Ordinal), $"missing: {text}");
        }

        Assert.InRange(pages.Count, 5, OperatingSystem.IsLinux() ? 6 : 5); // Linux has no Segoe UI: its font is wider
    }

    [AvaloniaFact]
    public void Long_names_are_cut_on_the_first_page_and_whole_in_the_record()
    {
        var name = "Gemeinschaftspraxis für Innere Medizin und Kardiologie Dr. med. Schneider-Hohenfels und Kollegen";
        var party = new Party(name, "Am Alten Güterbahnhof 117, Gebäude C, Hinterhaus, 3. Obergeschoss, 98765 Oberunterhausen an der Straße", "Maximiliane Schneider-Hohenfels", "+49 1234 5678-901 oder 0170 5550199");
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod }) with { Performer = party, Customer = party, Note = new string('x', 200) };
        job = job with { HealthBefore = job.HealthBefore! with { Hidden = new HiddenArea(HiddenState.Found, 2_000_000_000) } };
        using var pages = CertificateSheet.Create([job]);
        Assert.Contains(pages.Texts, text => text.StartsWith("Gemeinschaftspraxis", StringComparison.Ordinal) && text.EndsWith('…'));
        Assert.Contains(pages.Texts, text => text.StartsWith(name + ", Am Alten", StringComparison.Ordinal));
        Assert.Contains(job.Note, pages.Texts);
        Assert.Equal(2, pages.Texts.Count(text => text == "Datenträger")); // tried several times, but drawn once here and once in the record
        if (Environment.GetEnvironmentVariable("THIXSHRED_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var picture = pages.Picture(0, 1.2f);
            picture.Save(Path.Combine(folder, "certificate-long.png"));
        }
    }

    [AvaloniaFact]
    public void Hidden_areas_stand_on_the_first_page_and_unknown_is_called_unknown()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate is { State: WipeState.Erased, Method: WipeMethodId.Dod }) with { Bus = DiskBus.Sata };
        IReadOnlyList<string> Read(HiddenArea? hidden)
        {
            using var pages = CertificateSheet.Create([job with { HealthBefore = job.HealthBefore! with { Hidden = hidden } }]);
            return [.. pages.Texts];
        }

        if (Environment.GetEnvironmentVariable("THIXSHRED_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var pages = CertificateSheet.Create([job with { HealthBefore = job.HealthBefore! with { Hidden = new HiddenArea(HiddenState.Found, 2_000_000_000) } }]);
            using var picture = pages.Picture(0, 1.2f);
            picture.Save(Path.Combine(folder, "certificate-hidden.png"));
        }

        var found = Read(new HiddenArea(HiddenState.Found, 2_000_000_000));
        Assert.Contains(found, text => text.EndsWith("Ausgenommen sind 2 GB, die die Platte verbirgt (HPA/DCO): Sie wurden NICHT gelöscht.", StringComparison.Ordinal));
        Assert.Contains("EINGESCHRÄNKT", found);
        Assert.DoesNotContain("GELÖSCHT", found);
        Assert.Contains("Clear nach NIST SP 800-88, nur der sichtbare Bereich", found);
        Assert.DoesNotContain("Clear nach NIST SP 800-88", found);
        Assert.Contains(found, text => text.Contains("4.002.787.030.016", StringComparison.Ordinal)); // the real size
        Assert.Contains("ließ sich nicht prüfen", Read(null));
        Assert.Contains("ließ sich nicht prüfen", Read(new HiddenArea(HiddenState.Unknown)));
        Assert.Contains("GELÖSCHT", Read(new HiddenArea(HiddenState.None)));
    }

    [Fact]
    public async Task The_customer_the_computer_and_both_curves_come_with_the_job()
    {
        SettingsService.Update(settings => settings with { Performer = new Party("Wir", "Weg 1", "Ida", "123"), Operator = "Ida" });
        var customer = SettingsService.SaveCustomer(new Party(" Kunde A ", "Platz 2"));
        Assert.Equal("Kunde A", customer.Name);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => SettingsService.SaveCustomer(new Party("kunde a"))).Field);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => SettingsService.SaveCustomer(new Party("", "Platz 3"))).Field);
        await WipeService.AddAsync([_data.Connect("SN-1")], new WipePlan(WipeMethodId.Dod, Verification.Full, Customer: customer));
        await TestData.Until(() => WipeService.History.Count == 1, "done");
        var job = WipeService.History[0];
        Assert.Equal(("Wir", "Kunde A", "Kunde A"), (job.Performer.Name, job.Customer.Name, SettingsService.Get().Customer));
        Assert.Contains(job.Host, fact => fact.Part == HostPart.OperatingSystem && fact.Value.Length > 0);

        // renamed or removed later: the certificate keeps what was true
        SettingsService.SaveCustomer(customer with { Name = "Kunde B" }, "Kunde A");
        Assert.Equal(["Kunde B"], SettingsService.Get().Customers.Select(known => known.Name));
        SettingsService.RemoveCustomer("Kunde B");
        Assert.Empty(SettingsService.Get().Customers);
        Assert.Equal("Kunde A", WipeService.History[0].Customer.Name);

        // the computer only when the person wants it
        SettingsService.Update(settings => settings with { ShowsComputer = false });
        await WipeService.AddAsync([_data.Connect("SN-2")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 2, "done");
        Assert.Empty(WipeService.History.Single(other => other.Serial == "SN-2").Host);
        Assert.True(WipeService.History.Single(other => other.Serial == "SN-2").Customer.IsEmpty);
    }

    [Fact]
    public void The_computer_is_read_from_its_firmware()
    {
        byte[] Structure(byte type, byte[] body, params string[] texts) =>
            [type, (byte)(body.Length + 4), 0, 0, .. body, .. texts.SelectMany(text => System.Text.Encoding.Latin1.GetBytes(text).Append((byte)0)), .. texts.Length == 0 ? new byte[] { 0, 0 } : [0]];
        var id = new Guid("3A5B7C1D-4E2F-4A60-9B8C-7D6E5F4A3B2C");
        byte[] table =
        [
            .. Structure(0, [1, 2, 0, 0, 3], "Maker", "1.4a", "09/12/2025"), .. Structure(1, [1, 2, 0, 3, .. id.ToByteArray()], "Supermicro", "SYS-1", "To Be Filled By O.E.M."),
            .. Structure(3, [1, 0x97, 0, 0, 0], "Case"), .. Structure(4, [0, 0, 0, 1, .. new byte[8], 2, 0, 0, 0, 0, 0, 0xB8, 0x0B], "Intel", "Xeon"), .. Structure(4, [0, 0, 0, 1, .. new byte[8], 2], "Second", "Second"), .. Structure(127, []),
        ];
        var facts = HostReader.Parse(table).ToDictionary(fact => fact.Part, fact => fact.Value);
        Assert.Equal(("1.4a", "Supermicro", "SYS-1", id.ToString().ToUpperInvariant(), "23", "Xeon", "3000"),
            (facts[HostPart.BiosVersion], facts[HostPart.SystemManufacturer], facts[HostPart.SystemProduct], facts[HostPart.SystemUuid], facts[HostPart.ChassisType], facts[HostPart.ProcessorName], facts[HostPart.ProcessorSpeed]));
        Assert.DoesNotContain(HostPart.SystemSerial, facts.Keys); // what the maker never filled in is no serial number
        for (var length = 0; length < table.Length; length++)
        {
            HostReader.Parse(table.AsSpan(0, length)); // a torn table must not crash
        }

        var mac = HostReader.ParseProfiler("""{"SPHardwareDataType":[{"machine_name":"Mac mini","machine_model":"Mac16,10","chip_type":"Apple M4","serial_number":"ABC123","platform_UUID":"3A5B7C1D","boot_rom_version":"11881"}]}""");
        Assert.Contains(new HostFact(HostPart.ProcessorName, "Apple M4"), mac);
        Assert.Contains(new HostFact(HostPart.SystemSerial, "ABC123"), mac);
        Assert.Empty(HostReader.ParseProfiler("{}"));
    }

    [Fact]
    public void The_barcode_is_well_formed()
    {
        // "Wikipedia" in Code 128 B has the check symbol 88 – the well-known example
        var modules = Code128.Encode("Wikipedia");
        Assert.Equal((9 + 2) * 11 + 13, modules.Length);
        string Symbol(int at) => string.Concat(modules.Skip(at * 11).Take(11).Select(bar => bar ? '1' : '0'));
        Assert.Equal("11010010000", Symbol(0)); // start B
        Assert.Equal("11110010010", Symbol(10)); // 88
        Assert.EndsWith("1100011101011", string.Concat(modules.Select(bar => bar ? '1' : '0')), StringComparison.Ordinal);
        Assert.Equal(Code128.Encode("AB"), Code128.Encode("ÄAöB\n"));
    }

    [AvaloniaFact]
    public void The_certificate_of_the_demo_says_that_it_is_none()
    {
        var job = SampleData.Jobs().Select(sample => sample.Job).First(candidate => candidate.State == WipeState.Erased);
        using (var real = CertificateSheet.Create([job]))
        {
            Assert.DoesNotContain(real.Texts, text => text.Contains("DEMO", StringComparison.Ordinal));
        }

        using var invented = CertificateSheet.Create([job with { IsSimulated = true }]);
        Assert.Contains(invented.Texts, text => text.Contains("DEMO", StringComparison.Ordinal));
        using var picture = invented.Picture(0, 0.5f);
        Assert.Equal(298, picture.PixelSize.Width);
    }

    [Fact]
    public void An_own_logo_is_kept_as_a_copy_and_nonsense_is_refused()
    {
        var path = Path.Combine(_data.Folder, "firma.jpg");
        using (var bitmap = new SKBitmap(300, 90))
        {
            bitmap.Erase(SKColors.Teal);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(path, data.ToArray());
        }

        Assert.Null(CertificateKeeper.Look.LogoPath);
        CertificateKeeper.ChooseLogo(path);
        File.Delete(path);
        Assert.NotNull(CertificateKeeper.Look.LogoPath);
        var job = SampleData.Jobs()[^1].Job;
        Assert.True(CertificateKeeper.Draw(job).Length > 1000);
        File.WriteAllText(path, "kein Bild");
        Assert.Equal("Logo", Assert.Throws<BusinessException>(() => CertificateKeeper.ChooseLogo(path)).Field);
        CertificateKeeper.ChooseLogo(null);
        Assert.Null(CertificateKeeper.Look.LogoPath);
    }

    [Fact]
    public void The_number_of_a_certificate_never_changes()
    {
        var job = new WipeJob { Id = new Guid("1a2b3c4d-0000-0000-0000-000000000001"), State = WipeState.Erased, Started = DateTimeOffset.UnixEpoch, Finished = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero) };
        Assert.Equal("TS-20261219-1A2B3C4D", job.CertificateNumber);
        Assert.Equal(job.CertificateNumber, (job with { IsCleared = true, CertificatePath = "x", CloudFileId = 3 }).CertificateNumber);
    }

    // ---- In MatCloud --------------------------------------------------------------------------------------------------------------------

    private async Task ConnectAsync() => Assert.True(await CloudService.ConnectInBrowserAsync("matcloud.test", "Werkstatt", start => _cloud.Approve(start.Code), _ => { }, CancellationToken.None));

    [Fact]
    public async Task Connected_every_certificate_goes_into_its_folder_also_the_older_ones()
    {
        await WipeService.AddAsync([_data.Connect("ALT")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 1, "an older one");
        Assert.Empty(_cloud.Items);

        await ConnectAsync();
        Assert.Equal(("shred", "Werkstatt"), (_cloud.LastApp, SettingsService.Get().Cloud.DeviceName));
        await TestData.Until(() => WipeService.History.All(job => job.CloudFileId is not null), "the older one is there");
        await WipeService.AddAsync([_data.Connect("NEU")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 2 && WipeService.History.All(job => job.CloudFileId is not null), "the new one, too");

        var year = DateTime.Now.Year.ToString();
        Assert.Equal(["Löschzertifikate", $"Löschzertifikate/{year}"], _cloud.Paths(DriveItemKind.Folder));
        Assert.Equal(2, _cloud.Paths(DriveItemKind.File).Count(path => path.StartsWith($"Löschzertifikate/{year}/", StringComparison.Ordinal) && path.EndsWith("gelöscht.pdf", StringComparison.Ordinal)));
        Assert.All(_cloud.Contents.Values, content => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(content, 0, 4)));
        Assert.Equal("Verbunden. 2 Zertifikate liegen in MatCloud.", CloudService.Status.Message);

        // renamed there: the folder is still known; thrown away: a new one is made
        _cloud.Rename("Löschzertifikate", "Nachweise");
        await WipeService.AddAsync([_data.Connect("DREI")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 3 && WipeService.History.All(job => job.CloudFileId is not null), "into the renamed folder");
        Assert.Equal(3, _cloud.Paths(DriveItemKind.File).Count(path => path.StartsWith("Nachweise/", StringComparison.Ordinal)));
        _cloud.Trash("Nachweise");
        await WipeService.AddAsync([_data.Connect("VIER")], Zeros);
        await TestData.Until(() => WipeService.History.Count == 4 && WipeService.History.All(job => job.CloudFileId is not null), "into a new folder");
        Assert.Contains("Löschzertifikate", _cloud.Paths(DriveItemKind.Folder));
    }

    [Fact]
    public async Task What_cannot_be_uploaded_waits_and_a_removed_device_signs_out()
    {
        await ConnectAsync();
        _cloud.Answer = HttpStatusCode.InsufficientStorage;
        await WipeService.AddAsync([_data.Connect("SN-1")], Zeros);
        await TestData.Until(() => CloudService.Status.State == CloudState.Refused, "no room");
        Assert.Equal("In MatCloud ist kein Platz mehr.", CloudService.Status.Message);
        Assert.Single(CloudService.Waiting);

        _cloud.Answer = null;
        CloudService.Kick();
        await TestData.Until(() => CloudService.Waiting.Count == 0 && CloudService.Status.State == CloudState.Ready, "now it is there");

        _cloud.Answer = HttpStatusCode.Unauthorized;
        await WipeService.AddAsync([_data.Connect("SN-2")], Zeros);
        await TestData.Until(() => CloudService.Status.State == CloudState.SignedOut, "signed out");
        Assert.False(CloudService.IsConnected);
        Assert.Single(CloudService.Waiting); // and goes up after the next sign-in
        _cloud.Answer = null;
        await ConnectAsync();
        await TestData.Until(() => CloudService.Waiting.Count == 0, "all there");
        await CloudService.DisconnectAsync();
        Assert.False(CloudService.IsConnected);
        Assert.Equal(2, _cloud.Contents.Count);
    }

    [Fact]
    public async Task Certificates_of_the_demo_and_a_blocked_cloud_stay_here()
    {
        await ConnectAsync();
        SampleData.UseForDemo();
        DiskService.Refresh();
        var stick = SampleData.Disks.First(disk => disk.Bus == DiskBus.Nvme && !disk.IsSystem);
        await WipeService.AddAsync([stick], new WipePlan(WipeMethodId.Firmware, Verification.Sample));
        await TestData.Until(() => WipeService.History.Count == 1, "erased itself");
        Assert.True(WipeService.History[0].IsSimulated);
        Assert.Empty(CloudService.Waiting);
        await Task.Delay(300);
        Assert.Empty(_cloud.Contents);

        _data.Policies.Add("DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(ConnectAsync);
    }

    [Fact]
    public void The_copy_of_the_contract_is_unchanged()
    {
        // copied from MatCloud (node tools/contract-copy.js <ThixShred>/src/ThixShred.Core there) and never edited here
        var folder = Path.Combine(Repository.Root, "src", "ThixShred.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(hash == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))), file);
        }

        Assert.Contains(CloudApps.Shred, DriveContract.GuestApps);
    }

    /// <summary>MatCloud in memory, after the rules of the contract: the sign-in in the browser, folders and files of the Drive.</summary>
    private sealed class FakeCloud : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, DeviceLinkState> _links = [];
        private long _lastId;

        public Dictionary<long, DriveItem> Items { get; } = [];

        public Dictionary<long, byte[]> Contents { get; } = [];

        public string LastApp { get; private set; } = "";

        private string _device = "";

        /// <summary>Every request of the device is answered with this instead.</summary>
        public HttpStatusCode? Answer { get; set; }

        public void Approve(string code)
        {
            lock (_gate)
            {
                _links[code] = DeviceLinkState.Approved;
            }
        }

        public void Rename(string name, string newName) => Change(name, item => item with { Name = newName });

        public void Trash(string name) => Change(name, item => item with { IsTrashed = true });

        /// <summary>The live items with their folders ("Löschzertifikate/2026").</summary>
        public List<string> Paths(DriveItemKind kind)
        {
            lock (_gate)
            {
                return [.. Items.Values.Where(item => item.Kind == kind && IsLive(item)).Select(PathOf).Order(StringComparer.Ordinal)];
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            T Read<T>() => System.Text.Json.JsonSerializer.Deserialize<T>(body, CloudContract.Json)!;
            lock (_gate)
            {
                if (path == CloudContract.DeviceLink)
                {
                    var start = Read<DeviceLinkRequest>();
                    (LastApp, _device) = (start.App, start.DeviceName);
                    _links["CODE-1"] = DeviceLinkState.Pending;
                    return Json(HttpStatusCode.OK, new DeviceLinkStart("CODE-1", "https://matcloud.test/Connect?code=CODE-1", "poll", 600, 1));
                }

                if (path == CloudContract.DeviceLinkPoll)
                {
                    var account = new AccountInfo("anna", "Anna Berger", _device, LastApp, "0.1");
                    return Json(HttpStatusCode.OK, _links["CODE-1"] == DeviceLinkState.Approved
                        ? new DeviceLinkPollResponse(DeviceLinkState.Approved, new DeviceLoginResponse("token", 7, account)) : new DeviceLinkPollResponse(_links["CODE-1"], null));
                }

                if (path == CloudContract.DeviceLogout)
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                Assert.Equal("token", request.Headers.Authorization?.Parameter);
                if (Answer is { } answer)
                {
                    return Json(answer, new ApiError("Kein Platz."));
                }

                long? parent = long.TryParse(query["parentId"], out var id) ? id : null;
                if (path == DriveContract.Items)
                {
                    var items = Items.Values.Where(item => item.ParentId == parent && !item.IsTrashed).ToList();
                    return Json(HttpStatusCode.OK, new DriveListing(null, [], items, items.Count, 0, 200));
                }

                if (path == DriveContract.Folders)
                {
                    var folder = Read<DriveFolderRequest>();
                    return Json(HttpStatusCode.Created, Add(folder.ParentId, folder.Name, DriveItemKind.Folder));
                }

                if (path == DriveContract.Files)
                {
                    var file = Add(parent, query["name"]!, DriveItemKind.File);
                    Contents[file.Id] = body;
                    return Json(HttpStatusCode.Created, file);
                }

                return long.TryParse(path.Split('/')[^1], out var wanted) && Items.TryGetValue(wanted, out var found) ? Json(HttpStatusCode.OK, found) : Json(HttpStatusCode.NotFound, new ApiError("Nicht gefunden."));
            }
        }

        private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) => new(status) { Content = JsonContent.Create(value, options: CloudContract.Json) };

        private DriveItem Add(long? parent, string name, DriveItemKind kind) =>
            Items[++_lastId] = new DriveItem { Id = _lastId, ParentId = parent, Name = name, Kind = kind, CreatedAt = DateTimeOffset.UtcNow, ModifiedAt = DateTimeOffset.UtcNow };

        private void Change(string name, Func<DriveItem, DriveItem> change)
        {
            lock (_gate)
            {
                var item = Items.Values.Single(candidate => candidate.Name == name && !candidate.IsTrashed);
                Items[item.Id] = change(item);
            }
        }

        private bool IsLive(DriveItem item) => !item.IsTrashed && (item.ParentId is not { } parent || IsLive(Items[parent]));

        private string PathOf(DriveItem item) => item.ParentId is { } parent ? $"{PathOf(Items[parent])}/{item.Name}" : item.Name;
    }
}
