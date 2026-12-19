using SkiaSharp;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;

namespace ThixShred.Reports;

/// <summary>What stands on every certificate besides the disk: the logo of the person's own company (null: that of ThixShred).</summary>
internal sealed record CertificateLook(string? LogoPath = null);

/// <summary>
/// The papers of an erased disk. Page one is the certificate: framed, with the number, the disk, the method, what was reached, a seal and a line to sign. Page two is the record behind it, with the fields
/// NIST SP 800-88 Rev. 2 asks for in its sample (appendix C), every pass, and the SMART values before and after. A disk that was not erased gets no certificate: the same page says so at the top, in
/// words and without a seal. Several disks begin with a list of all.
/// </summary>
internal static class CertificateSheet
{
    private const int MaximumRanges = 12;

    // page one, in points
    private const float Center = PaperPages.Width / 2;
    private const float FrameInset = 26;

    /// <summary>The number of the page stands below the frame.</summary>
    private const float FootRoom = 26;
    private const float PartiesTop = 278;
    private const float NameWidth = 78;

    /// <summary>Below this line begins the seal.</summary>
    private const float BodyEnd = 566;

    /// <summary>How long a text on page one may be, tried one after the other.</summary>
    private static readonly int[] LongestTexts = [80, 48, 24];
    private const float FactsLeft = 74;
    private const float FactsMiddle = Center + 12;
    private const float ColumnWidth = Center - FactsLeft - 18;
    private const float SignatureTop = 668;

    private static readonly SKColor Accent = SKColor.Parse(App.Accent);
    private static readonly SKColor Grey = new(95, 95, 95);

    public static string Title => T("Löschzertifikat", "Certificate of erasure");

    public static void Save(IReadOnlyList<WipeJob> jobs, string path, CertificateLook? look = null)
    {
        // whole or not at all: nobody should find half a certificate after a crash or on a full drive
        var part = path + ".part";
        using (var stream = File.Create(part))
        {
            Write(jobs, stream, look);
        }

        File.Move(part, path, overwrite: true);
    }

    public static void Write(IReadOnlyList<WipeJob> jobs, Stream stream, CertificateLook? look = null)
    {
        using var pages = Create(jobs, look);
        pages.Write(stream, jobs is [{ } job] ? $"{TitleOf(job)} {job.CertificateNumber}" : Title);
    }

    /// <summary>A list of all when there are several, then for each disk: the certificate, the technical record, speed and temperature, the SMART values, the computer.</summary>
    public static PaperPages Create(IReadOnlyList<WipeJob> jobs, CertificateLook? look = null)
    {
        var pages = new PaperPages();
        if (jobs.Count > 1)
        {
            AddList(pages, jobs);
        }

        for (var index = 0; index < jobs.Count; index++)
        {
            if (index > 0 || jobs.Count > 1)
            {
                pages.NewPage();
            }

            AddCertificate(pages, jobs[index], look ?? new CertificateLook());
            pages.NewPage();
            AddRecord(pages, jobs[index]);
            AddCurves(pages, jobs[index]);
            AddSmart(pages, jobs[index]);
            AddHost(pages, jobs[index].Host, jobs[index].Computer);
        }

        pages.Foot(Maker);
        if (jobs.Any(job => job.IsSimulated))
        {
            pages.Watermark(T("DEMO – KEINE ECHTE PLATTE", "DEMO – NO REAL DISK"));
        }

        return pages;
    }

    /// <summary>Only the list: what the queue did, on as few pages as possible.</summary>
    public static void SaveList(IReadOnlyList<WipeJob> jobs, string path)
    {
        using var pages = new PaperPages();
        AddList(pages, jobs);
        pages.Foot(Maker);
        if (jobs.Any(job => job.IsSimulated))
        {
            pages.Watermark(T("DEMO – KEINE ECHTE PLATTE", "DEMO – NO REAL DISK"));
        }

        var part = path + ".part";
        using (var stream = File.Create(part))
        {
            pages.Write(stream, T("Übersicht der gelöschten Platten", "List of the erased disks"));
        }

        File.Move(part, path, overwrite: true);
    }

    private static string Maker => F("ThixShred {0}, erstellt am {1}", "ThixShred {0}, created on {1}", AppInfo.Version, Date(AppClock.UtcNow));

    private static string TitleOf(WipeJob job) => job.State == WipeState.Erased ? Title : T("Löschprotokoll", "Erasure record");

    // ---- The list -----------------------------------------------------------------------------------------------------------------------

    private static void AddList(PaperPages pages, IReadOnlyList<WipeJob> jobs)
    {
        var erased = jobs.Count(job => job.State == WipeState.Erased);
        pages.Text(T("Übersicht der gelöschten Platten", "List of the erased disks"), PaperStyle.Title, 6);
        pages.Text(erased == jobs.Count
            ? F("{0}, alle gelöscht, zusammen {1}.", "{0}, all erased, {1} in total.", Texts.Disks(jobs.Count), Texts.DiskSize(jobs.Sum(job => job.Size)))
            : F("{0}, davon {1} gelöscht und {2} nicht gelöscht.", "{0}, {1} of them erased and {2} not erased.", Texts.Disks(jobs.Count), erased, jobs.Count - erased), PaperStyle.Body, 8);
        var (performers, customers, operators) = (Same(jobs.Select(job => OnOneLine(job.Performer))), Same(jobs.Select(job => OnOneLine(job.Customer))), Same(jobs.Select(job => job.Operator)));
        pages.Facts([.. new[] { (T("Durchgeführt von", "Performed by"), performers), (T("Kunde", "Customer"), customers), (T("Gelöscht von", "Erased by"), operators), (T("Computer", "Computer"), Same(jobs.Select(job => job.Computer))) }.Where(fact => fact.Item2.Length > 0)]);
        pages.Space(8);
        pages.Table(
            [
                new PaperColumn(T("Zertifikat", "Certificate"), 31, PaperStyle.Mono), new PaperColumn(T("Platte und Seriennummer", "Disk and serial number"), 33), new PaperColumn(T("Größe", "Size"), 11),
                new PaperColumn(T("Ergebnis", "Result"), 21, PaperStyle.Strong), new PaperColumn(T("Verfahren", "Method"), 22), new PaperColumn(T("Fertig", "Finished"), 16),
            ],
            jobs.Select(job => (IReadOnlyList<string>)
            [
                job.State == WipeState.Erased ? job.CertificateNumber : "–", $"{Texts.Name(job.Model)}\n{Dash(job.Serial)}", Texts.DiskSize(job.Size), Texts.Result(job), Texts.Method(job.Method), job.Finished is { } finished ? Date(finished) : "–",
            ]));
        pages.Signature(T("Ort, Datum", "Place, date"), operators.Length > 0 && !operators.Contains('\n', StringComparison.Ordinal) ? F("Unterschrift ({0})", "Signature ({0})", operators) : T("Unterschrift", "Signature"));
    }

    /// <summary>What all of them say, or every version of it.</summary>
    private static string Same(IEnumerable<string> values) => string.Join("\n", values.Where(value => value.Length > 0).Distinct());

    // ---- Page one: the certificate -------------------------------------------------------------------------------------------------------

    private static void AddCertificate(PaperPages pages, WipeJob job, CertificateLook look)
    {
        var isErased = job.State == WipeState.Erased;
        var colour = isErased ? Accent : Grey;
        pages.Draw(canvas =>
        {
            using var thick = Line(colour, 2.4f);
            using var thin = Line(colour, 0.7f);
            canvas.DrawRoundRect(SKRect.Create(FrameInset, FrameInset, PaperPages.Width - 2 * FrameInset, PaperPages.Height - 2 * FrameInset - FootRoom), 10, 10, thick);
            canvas.DrawRoundRect(SKRect.Create(FrameInset + 6, FrameInset + 6, PaperPages.Width - 2 * FrameInset - 12, PaperPages.Height - 2 * FrameInset - FootRoom - 12), 6, 6, thin);
        });
        AddLogo(pages, look);
        pages.Centered(job.Performer.Name, 124, 14, isBold: true, SKColors.Black);
        pages.Centered(TitleOf(job), 164, 31, isBold: true, colour);
        if (isErased)
        {
            pages.Centered(F("Nr. {0}", "No. {0}", job.CertificateNumber), 184, 10.5f, isBold: false, Grey);
        }

        var day = (job.Finished ?? AppClock.UtcNow).ToLocalTime().ToString(IsGerman ? "d.\u00a0MMMM\u00a0yyyy" : "MMMM\u00a0d,\u00a0yyyy", Culture);
        var statement = !isErased ? T("Dieser Datenträger ist NICHT sicher gelöscht.", "This medium is NOT securely erased.") + "\n" + Texts.Outcome(job)
            : job.Method == WipeMethodId.Firmware
                ? F("Hiermit wird bestätigt, dass sich der unten genannte Datenträger am {0} vollständig selbst gelöscht hat, auch in seinen Reservebereichen.", "This is to certify that the medium named below completely erased itself on {0}, including its spare areas.", day)
                : F("Hiermit wird bestätigt, dass alle ansprechbaren Bereiche des unten genannten Datenträgers am {0} überschrieben wurden. {1}", "This is to certify that every addressable area of the medium named below was overwritten on {0}. {1}", day, Proof(job));
        if (isErased && job.HiddenBytes > 0)
        {
            statement += "\n" + F("Ausgenommen sind {0}, die die Platte verbirgt (HPA/DCO): Sie wurden NICHT gelöscht.", "Excepted are {0} that the disk hides (HPA/DCO): they were NOT erased.", Texts.DiskSize(job.HiddenBytes));
        }

        var partiesTop = Math.Max(PartiesTop, pages.Paragraph(statement.Trim(), 210, 430, 11.5f, isBold: !isErased) + 30);

        // long names and addresses are cut here before they reach the seal; the record on the next page has them whole
        var longest = LongestTexts.First(limit => limit == LongestTexts[^1] || pages.Try(() => Body(limit)) <= BodyEnd);
        Body(longest);
        if (isErased)
        {
            AddSeal(pages, job);
        }

        pages.Draw(canvas =>
        {
            using var line = Line(SKColors.DarkGray, 0.8f);
            canvas.DrawLine(FactsLeft, SignatureTop, FactsLeft + 190, SignatureTop, line);
            canvas.DrawLine(PaperPages.Width - FactsLeft - 190, SignatureTop, PaperPages.Width - FactsLeft, SignatureTop, line);
        });
        pages.At(T("Ort, Datum", "Place, date"), FactsLeft, SignatureTop + 13, 8.5f, isBold: false, Grey);
        pages.At(job.Operator.Length > 0 ? F("Unterschrift ({0})", "Signature ({0})", job.Operator) : T("Unterschrift", "Signature"), PaperPages.Width - FactsLeft - 190, SignatureTop + 13, 8.5f, isBold: false, Grey, 190);
        pages.Barcode(string.Join(':', new[] { job.Model, job.Serial }.Where(part => part.Length > 0)), 708, 26, 430);
        pages.Centered(T("Auf den nächsten Seiten: technisches Protokoll, Verlauf, SMART-Werte", "On the next pages: technical record, course, SMART values"), 764, 8, isBold: false, Grey);

        float Body(int limit)
        {
            string Short(string text) => text.Length <= limit ? text : text[..(limit - 1)].TrimEnd() + "…";
            (string Name, string Value)[] Lines(Party party) =>
                [(T("Name", "Name"), Short(party.Name)), (T("Adresse", "Address"), Short(party.Address)), (T("Kontakt", "Contact"), Short(party.Contact)), (T("Telefon", "Phone"), Short(party.Phone))];
            var parties = Math.Max(Column(pages, FactsLeft, partiesTop, T("Durchgeführt von", "Performed by"), colour, Lines(job.Performer)), Column(pages, FactsMiddle, partiesTop, T("Kunde", "Customer"), colour, Lines(job.Customer)));
            var top = Math.Max(parties + 14, partiesTop);
            return Math.Max(
                Column(pages, FactsLeft, top, T("Datenträger", "Medium"), colour,
                    (T("Modell", "Model"), Texts.Name(job.Model)), (T("Seriennummer", "Serial number"), Dash(job.Serial)), (T("Größe", "Size"), Texts.DiskSize(job.Size)), (T("Art", "Kind"), Texts.Kind(job.Bus, job.IsSolidState)),
                    (T("Notiz", "Note"), Short(job.Note))),
                Column(pages, FactsMiddle, top, T("Löschung", "Erasure"), colour,
                    (T("Ergebnis", "Result"), Texts.Result(job)), (T("Verfahren", "Technique"), Texts.Method(job.Method)), (T("Stufe", "Level"), Level(job)), (T("Prüfung", "Verification"), ShortVerification(job)),
                    (T("Beginn", "Start"), job.Started is { } started ? Date(started) : "–"), (T("Ende", "End"), job.Finished is { } finished ? Date(finished) : "–")));
        }
    }

    private static void AddLogo(PaperPages pages, CertificateLook look)
    {
        const float height = 46, widest = 190, top = 54;
        var picture = look.LogoPath is { } path && File.Exists(path) ? SKBitmap.Decode(path) : null;
        if (picture is null)
        {
            using var own = typeof(CertificateSheet).Assembly.GetManifestResourceStream("certificate-logo.png");
            picture = own is null ? null : SKBitmap.Decode(own);
        }

        if (picture is null || picture.Width < 1 || picture.Height < 1)
        {
            return;
        }

        pages.Keep(picture);
        var scale = Math.Min(height / picture.Height, widest / picture.Width);
        var (width, tall) = (picture.Width * scale, picture.Height * scale);
        pages.Draw(canvas =>
        {
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(picture, SKRect.Create(Center - width / 2, top + (height - tall) / 2, width, tall), paint);
        });
    }

    /// <summary>A heading with its facts; returns where the next block may begin. Without a single fact nothing is drawn.</summary>
    private static float Column(PaperPages pages, float left, float top, string heading, SKColor colour, params (string Name, string Value)[] facts)
    {
        var known = facts.Where(fact => fact.Value.Length > 0).ToList();
        if (known.Count == 0)
        {
            return 0;
        }

        pages.At(heading, left, top, 12, isBold: true, colour);
        pages.Draw(canvas =>
        {
            using var line = Line(colour, 0.7f);
            canvas.DrawLine(left, top + 6, left + ColumnWidth, top + 6, line);
        });
        return pages.Rows(left, top + 22, ColumnWidth, NameWidth, known);
    }

    /// <summary>A round seal with a check mark: two rings, the word, and what was reached.</summary>
    private static void AddSeal(PaperPages pages, WipeJob job)
    {
        const float radius = 42, y = 596;
        pages.Draw(canvas =>
        {
            using var outer = Line(Accent, 2.6f);
            using var inner = Line(Accent, 0.8f);
            using var mark = Line(Accent, 5.5f);
            mark.StrokeCap = SKStrokeCap.Round;
            mark.StrokeJoin = SKStrokeJoin.Round;
            canvas.DrawCircle(Center, y, radius, outer);
            canvas.DrawCircle(Center, y, radius - 5, inner);
            if (job.HiddenBytes > 0)
            {
                // something is left out: an exclamation mark, not a check mark
                canvas.DrawLine(Center, y - 27, Center, y - 13, mark);
                canvas.DrawPoint(Center, y - 3, mark);
                return;
            }

            using var check = new SKPath();
            check.MoveTo(Center - 15, y - 12);
            check.LineTo(Center - 4, y - 1);
            check.LineTo(Center + 17, y - 23);
            canvas.DrawPath(check, mark);
        });
        pages.Centered(job.HiddenBytes > 0 ? T("EINGESCHRÄNKT", "WITH LIMITS") : T("GELÖSCHT", "ERASED"), y + 16, job.HiddenBytes > 0 ? 7.2f : 9.5f, isBold: true, Accent);
        pages.Centered(job.HiddenBytes > 0 ? T("sichtbarer Teil", "visible part") : job.Method == WipeMethodId.Firmware ? "NIST Purge" : "NIST Clear", y + 27, job.HiddenBytes > 0 ? 6.6f : 7.5f, isBold: false, Accent);
    }

    private static SKPaint Line(SKColor colour, float width) => new() { Color = colour, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };

    /// <summary>What was read back – not a word more: a sample is called a sample.</summary>
    private static string Proof(WipeJob job) => job.Compared == 0 ? T("Das Ergebnis wurde nicht zurückgelesen.", "The result was not read back.")
        : job.Verification == Verification.Full ? T("Das Ergebnis wurde vollständig zurückgelesen und geprüft.", "The result was read back completely and verified.")
        : T("Das Ergebnis wurde an einer Stichprobe von 10 % geprüft.", "The result was verified with a sample of 10%.");

    private static string ShortVerification(WipeJob job) => job.Compared == 0 ? T("Keine", "None") : job.Method == WipeMethodId.Firmware ? T("Vorher und nachher verglichen", "Compared before and after") : Texts.Verify(job.Verification);

    // ---- Page two: the record -----------------------------------------------------------------------------------------------------------

    private static void AddRecord(PaperPages pages, WipeJob job)
    {
        pages.Text(T("Technisches Protokoll", "Technical record"), PaperStyle.Title, 4);
        pages.Text(string.Join(" · ", new[] { job.State == WipeState.Erased ? F("Zertifikat {0}", "Certificate {0}", job.CertificateNumber) : "", Texts.Name(job.Model), Dash(job.Serial) }.Where(part => part.Length > 0)), PaperStyle.Small, 2);
        pages.Text(job.State == WipeState.Erased ? Texts.Outcome(job) : T("Diese Platte ist NICHT sicher gelöscht.", "This disk is NOT securely erased.") + " " + Texts.Outcome(job), PaperStyle.Strong, 4);

        Facts(pages, T("Datenträger", "Medium"),
            (T("Modell", "Model"), Texts.Name(job.Model)), (T("Seriennummer", "Serial number"), Dash(job.Serial)), (T("Anschluss und Art", "Connection and kind"), Texts.Kind(job.Bus, job.IsSolidState)),
            (T("Größe, sichtbar", "Size, visible"), Bytes(job.Size)),
            (T("Größe, tatsächlich", "Size, real"), job.HealthBefore?.Hidden is { State: HiddenState.None or HiddenState.Found or HiddenState.NotApplicable } ? Bytes(job.Size + job.HiddenBytes) : T("nicht bekannt", "not known")),
            (T("Versteckte Bereiche (HPA/DCO)", "Hidden areas (HPA/DCO)"), Texts.Hidden(job.HealthBefore?.Hidden)),
            (T("Vorher darauf", "On it before"), job.Contents));

        var erased = job.Method == WipeMethodId.Firmware ? job.State == WipeState.Erased ? job.Size : 0 : Math.Max(0, Math.Min(job.Size, WrittenOnce(job)) - job.UnwrittenBytes);
        Facts(pages, T("Löschung", "Erasure"),
            (T("Ergebnis", "Result"), Texts.Result(job)), (T("Stufe", "Level"), Level(job)),
            (T("Verfahren", "Technique"), Texts.Method(job.Method)),
            (T("Durchgänge", "Passes"), F("{0} von {1} erledigt", "{0} of {1} done", job.Passes.Count(pass => pass.Phase != WipePhase.Verify), Math.Max(1, job.PassCount))),
            (T("Letzter Durchgang", "Last pass"), LastPass(job)),
            (T("Zufallsgenerator", "Random generator"), UsesRandom(job) ? T("AES-128 im Zählermodus (kryptografisch sicher), je Platte ein eigener Schlüssel", "AES-128 in counter mode (cryptographically secure), a key of its own for every disk") : T("nicht verwendet", "not used")),
            (T("Prüfung", "Verification"), Verified(job)),
            (T("Mindestens einmal gelöscht", "Erased at least once"), $"{F("{0} Byte", "{0} bytes", Ui.FormatCount(erased))} ({Percent(erased, job.Size)})"),
            (T("Beginn", "Start"), job.Started is { } started ? Date(started) : "–"), (T("Ende", "End"), job.Finished is { } finished ? Date(finished) : "–"),
            (T("Dauer", "Duration"), job.ActiveSeconds > 0 ? Texts.Duration(job.ActiveSeconds) : ""), (T("Tempo im Schnitt", "Average speed"), job.AverageSpeed > 0 ? Texts.Speed(job.AverageSpeed) : ""),
            (T("Fehler", "Errors"), F("Schreiben {0}, Cache leeren {1}, Prüfen {2}; neu versucht {3}", "writing {0}, emptying the cache {1}, verifying {2}; tried again {3}", job.Unwritten.Count, job.FlushErrors, job.Unverified.Count, job.Retries)),
            (T("Werkzeug", "Tool"), F("ThixShred {0} auf {1}", "ThixShred {0} on {1}", job.Version, job.Computer)));

        if (job.Passes.Count > 1)
        {
            pages.Heading(T("Durchgänge", "Passes"));
            pages.Table(
                [new PaperColumn(T("Schritt", "Step"), 20), new PaperColumn(T("Muster", "Pattern"), 30, PaperStyle.Mono), new PaperColumn(T("Menge", "Amount"), 16), new PaperColumn(T("Dauer", "Duration"), 20), new PaperColumn(T("Tempo", "Speed"), 14)],
                job.Passes.Select(pass => (IReadOnlyList<string>)
                [
                    pass.Phase switch { WipePhase.Verify => T("Prüfung", "Verification"), WipePhase.Firmware => T("Befehl", "Command"), _ => F("Durchgang {0}", "Pass {0}", pass.Number) },
                    pass.Phase != WipePhase.Write ? "–" : pass.Pattern == WipePass.Random.Name ? T("Zufall", "Random") : $"0x{pass.Pattern.Replace(" ", " 0x", StringComparison.Ordinal)}",
                    pass.Phase == WipePhase.Firmware ? "–" : Texts.DiskSize(pass.Bytes), Texts.Duration(pass.Seconds), pass.Phase == WipePhase.Firmware ? "–" : Texts.Speed(pass.Speed),
                ]));
        }

        AddLimits(pages, job);
        Ranges(pages, T("Nicht überschriebene Stellen", "Places that were not overwritten"), job.Unwritten);
        Ranges(pages, T("Nicht bestätigte Stellen", "Places that were not confirmed"), job.Unverified);
        Facts(pages, T("Bearbeitung", "Handling"), (T("Gelöscht von", "Erased by"), job.Operator), (T("Organisation", "Organization"), OnOneLine(job.Performer)), (T("Kunde", "Customer"), OnOneLine(job.Customer)), (T("Notiz", "Note"), job.Note));
    }

    /// <summary>How fast and how warm the disk was on its way: a drop of the speed at one place is often the first sign of a bad surface.</summary>
    private static void AddCurves(PaperPages pages, WipeJob job)
    {
        if (job.Curve.Count(point => point > 0) < 8)
        {
            return; // a disk that erases itself, or one that was done at once
        }

        pages.NewPage();
        pages.Text(T("Tempo und Temperatur", "Speed and temperature"), PaperStyle.Title, 4);
        pages.Text(Subject(job), PaperStyle.Small, 8);
        pages.Heading(T("Tempo über den Fortschritt", "Speed over the progress"));
        pages.Text(Range(job.Curve, Texts.Speed), PaperStyle.Body, 10);
        pages.Chart(job.Curve, 210, Accent, 0, Texts.Speed);
        if (job.Heat.Count(point => point > 0) >= 8)
        {
            var coolest = job.Heat.Where(point => point > 0).Min();
            pages.Heading(T("Temperatur über den Fortschritt", "Temperature over the progress"));
            pages.Text(Range(job.Heat, Degrees), PaperStyle.Body, 10);
            pages.Chart(job.Heat, 150, Accent, Math.Max(0, coolest - 5), Degrees);
        }
        else
        {
            pages.Text(T("Die Platte oder ihr Dock hat keine Temperatur gemeldet.", "The disk or its dock did not report a temperature."), PaperStyle.Small, 6);
        }

        pages.Text(T("Eine Festplatte wird in jedem Durchgang zum Ende hin langsamer, das ist normal. Ein scharfer Einbruch an einer Stelle kann auf einen Schaden hinweisen, den die SMART-Werte noch nicht zeigen. Laufen viele Platten zugleich, bremsen auch Controller und Kabel.",
            "A hard disk gets slower towards the end of every pass, that is normal. A sharp drop at one place may point to a damage that the SMART values do not show yet. When many disks run at once, controllers and cables slow them down, too."), PaperStyle.Small, 0);

        static string Degrees(double value) => F("{0} °C", "{0} °C", Math.Round(value).ToString(Culture));
        static string Range(IReadOnlyList<float> curve, Func<double, string> label)
        {
            var known = curve.Where(point => point > 0).ToList();
            return F("Kleinster Wert {0}, größter {1}", "Lowest value {0}, highest {1}", label(known.Min()), label(known.Max()));
        }
    }

    /// <summary>Everything the disk tells of its health, before and after; what changed while it was erased can be seen.</summary>
    private static void AddSmart(PaperPages pages, WipeJob job)
    {
        var (before, after) = (job.HealthBefore, job.HealthAfter);
        if ((before ?? after) is not { } known || (known.Verdict == DiskHealth.Unknown && known.Values.Count == 0))
        {
            return;
        }

        pages.NewPage();
        pages.Text(T("SMART-Werte vorher und nachher", "SMART values before and after"), PaperStyle.Title, 4);
        pages.Text(Subject(job) + (known.Source == SmartSource.None ? "" : " · " + SmartTexts.Source(known.Source)), PaperStyle.Small, 8);
        string Verdict(HealthReport? health) => health is null || health.Verdict == DiskHealth.Unknown ? "–" : Texts.Health(health.Verdict);
        string Value(HealthReport? health, int id) => health?.Values.FirstOrDefault(value => value.Id == id) is { } value ? SmartTexts.Raw(value) : "–";
        string Mark(int? mark) => mark is { } number ? number.ToString(Culture) : "–";
        var rows = new List<IReadOnlyList<string>> { new[] { "", T("Zustand", "Health"), Verdict(before), Verdict(after), "", "", "", "" } };
        foreach (var id in known.Values.Select(value => value.Id))
        {
            var last = after?.Values.FirstOrDefault(value => value.Id == id) ?? known.Values.First(value => value.Id == id);
            rows.Add([id < 256 ? id.ToString(Culture) : "", SmartTexts.Name(id), Value(before, id), Value(after, id), Mark(last.Current), Mark(last.Worst), Mark(last.Threshold), last.Verdict == DiskHealth.Unknown ? "–" : Texts.Health(last.Verdict)]);
        }

        pages.Table(
            [
                new PaperColumn(T("Nr.", "No."), 6), new PaperColumn(T("Wert", "Value"), 34), new PaperColumn(T("Vorher", "Before"), 18), new PaperColumn(T("Nachher", "After"), 18), new PaperColumn(T("Note", "Mark"), 8),
                new PaperColumn(T("Tiefste", "Worst"), 9), new PaperColumn(T("Grenze", "Limit"), 9), new PaperColumn(T("Urteil", "Verdict"), 12),
            ], rows);
    }

    /// <summary>The computer the disk was erased at.</summary>
    private static void AddHost(PaperPages pages, IReadOnlyList<HostFact> host, string name)
    {
        if (host.Count == 0)
        {
            return;
        }

        pages.NewPage();
        pages.Text(T("Computer", "Computer"), PaperStyle.Title, 4);
        pages.Text(T("An diesem Computer wurde gelöscht. Die Angaben stammen aus seiner Firmware.", "The erasure took place at this computer. The facts come from its firmware."), PaperStyle.Small, 8);
        Facts(pages, T("System", "System"), [(T("Name", "Name"), name), .. Of(HostPart.OperatingSystem, HostPart.SystemUuid)]);
        Facts(pages, "BIOS", [.. Of(HostPart.BiosVendor, HostPart.BiosDate)]);
        Facts(pages, T("Hauptplatine", "Mainboard"), [.. Of(HostPart.BoardManufacturer, HostPart.BoardAssetTag)]);
        Facts(pages, T("Gehäuse", "Chassis"), [.. Of(HostPart.ChassisManufacturer, HostPart.ChassisAssetTag)]);
        Facts(pages, T("Prozessor", "Processor"), [.. Of(HostPart.ProcessorManufacturer, HostPart.ProcessorSpeed)]);

        IEnumerable<(string Name, string Value)> Of(HostPart first, HostPart last) => host.Where(fact => fact.Part >= first && fact.Part <= last).OrderBy(fact => fact.Part).Select(fact => (Texts.Host(fact.Part), Texts.HostValue(fact)));
    }

    private static string Subject(WipeJob job) => string.Join(" · ", new[] { job.State == WipeState.Erased ? F("Zertifikat {0}", "Certificate {0}", job.CertificateNumber) : "", Texts.Name(job.Model), Dash(job.Serial) }.Where(part => part.Length > 0));

    private static string OnOneLine(Party party) => string.Join(", ", new[] { party.Name, party.Address, party.Contact, party.Phone }.Where(part => part.Length > 0));

    private static string Bytes(long size) => F("{0} ({1} Byte)", "{0} ({1} bytes)", Texts.DiskSize(size), Ui.FormatCount(size));

    /// <summary>Never rounded up to 100 %.</summary>
    private static string Percent(long part, long whole) => F("{0} %", "{0}%", part >= whole ? "100" : (Math.Floor(10_000.0 * part / Math.Max(1, whole)) / 100).ToString("0.##", Culture));

    /// <summary>How far the first pass came; a job that is done went all the way.</summary>
    private static long WrittenOnce(WipeJob job) => job.Passes.Any(pass => pass.Phase == WipePhase.Write) || job.Phase == WipePhase.Verify ? job.Size : job.Offset;

    private static bool UsesRandom(WipeJob job) => job.Method != WipeMethodId.Firmware && WipeMethods.Passes(job.Method).Any(pass => pass.Name == WipePass.Random.Name);

    private static string LastPass(WipeJob job) => job.Method == WipeMethodId.Firmware ? T("Befehl an die Platte", "a command to the disk") : Pattern(WipeMethods.Passes(job.Method)[^1].Name);

    private static string Pattern(string name) => name == WipePass.Random.Name ? T("Zufallsdaten", "random data") : name == "00" ? T("Nullen (0x00)", "zeros (0x00)") : name == "FF" ? T("Einsen (0xFF)", "ones (0xFF)") : $"0x{name.Replace(" ", " 0x", StringComparison.Ordinal)}";

    /// <summary>What overwriting cannot reach, for this very disk. Whoever reads the certificate decides whether that matters.</summary>
    private static void AddLimits(PaperPages pages, WipeJob job)
    {
        if (job.State != WipeState.Erased || job.Method == WipeMethodId.Firmware)
        {
            return;
        }

        var limits = new List<string>();
        if (job.HiddenBytes > 0)
        {
            limits.Add(F("Die Platte verbirgt {0} vor dem System (HPA/DCO). Dieser Bereich wurde NICHT gelöscht. Wer ihn löschen will, muss ihn vorher freigeben.",
                "The disk hides {0} from the system (HPA/DCO). This area was NOT erased. To erase it, it has to be released first.", Texts.DiskSize(job.HiddenBytes)));
        }
        else if (job.HealthBefore?.Hidden is null or { State: HiddenState.Unknown } && job.IsSolidState != true && job.Bus is DiskBus.Sata or DiskBus.Usb)
        {
            limits.Add(T("Ob die Platte Bereiche vor dem System verbirgt (HPA/DCO), ließ sich nicht prüfen.", "Whether the disk hides areas from the system (HPA/DCO) could not be checked."));
        }

        if ((job.HealthAfter ?? job.HealthBefore)?.ReallocatedSectors is > 0 and var moved)
        {
            limits.Add(F("Die Platte hat {0} defekte Sektoren durch Reserve ersetzt. Deren alter Inhalt ist für kein Programm erreichbar und wurde nicht überschrieben.",
                "The disk replaced {0} defective sectors by spare ones. No program can reach their old contents, and they were not overwritten.", Ui.FormatCount(moved)));
        }

        if (job.IsSolidState == true)
        {
            limits.Add(T("Eine SSD hält Reservebereiche zurück, die sich nicht überschreiben lassen.", "An SSD keeps spare areas back that cannot be overwritten."));
        }

        if (limits.Count > 0)
        {
            pages.Heading(T("Grenzen des Überschreibens", "Limits of overwriting"));
            limits.ForEach(limit => pages.Text(limit, PaperStyle.Body, 4));
        }
    }

    private static void Facts(PaperPages pages, string heading, params (string Name, string Value)[] facts)
    {
        var known = facts.Where(fact => fact.Value.Length > 0).ToList();
        if (known.Count > 0)
        {
            pages.Heading(heading);
            pages.Facts(known);
        }
    }

    private static void Ranges(PaperPages pages, string heading, IReadOnlyList<ByteRange> ranges)
    {
        if (ranges.Count == 0)
        {
            return;
        }

        pages.Heading(heading);
        pages.Table([new PaperColumn(T("Beginnt bei Byte", "Begins at byte"), 40, PaperStyle.Mono), new PaperColumn(T("Länge", "Length"), 30)],
            ranges.Take(MaximumRanges).Select(range => (IReadOnlyList<string>)[Ui.FormatCount(range.Start), Ui.FormatSize(range.Length)]));
        if (ranges.Count > MaximumRanges)
        {
            pages.Text(F("und {0} weitere Stellen", "and {0} more places", ranges.Count - MaximumRanges), PaperStyle.Small);
        }
    }

    /// <summary>The words of NIST for what was reached; nothing is claimed for a disk that is not erased.</summary>
    private static string Level(WipeJob job) => job.State != WipeState.Erased ? T("Nicht erreicht", "Not reached")
        : job.Method == WipeMethodId.Firmware ? T("Purge nach NIST SP 800-88", "Purge as of NIST SP 800-88") : job.HiddenBytes > 0 ? T("Clear nach NIST SP 800-88, nur der sichtbare Bereich", "Clear as of NIST SP 800-88, only the visible area") : T("Clear nach NIST SP 800-88", "Clear as of NIST SP 800-88");

    private static string Verified(WipeJob job)
    {
        if (job.Method == WipeMethodId.Firmware)
        {
            return job.Compared > 0 ? F("{0} Stellen vorher und nachher verglichen", "{0} places compared before and after", Ui.FormatCount(job.Compared / 4096)) : T("Keine Daten zum Vergleichen gefunden", "No data found to compare");
        }

        return job.Compared > 0 ? F("{0}, {1} zurückgelesen und verglichen", "{0}, {1} read back and compared", Texts.Verify(job.Verification), Texts.DiskSize(job.Compared)) : T("Keine", "None");
    }

    private static string Dash(string text) => text.Length > 0 ? text : T("nicht gemeldet", "not reported");

    private static string Date(DateTimeOffset time) => time.ToLocalTime().ToString(IsGerman ? "dd.MM.yyyy, HH:mm" : "yyyy-MM-dd, HH:mm", Culture);
}
