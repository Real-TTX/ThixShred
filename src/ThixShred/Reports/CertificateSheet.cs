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
    private const float FactsTop = 322;
    private const float FactsLeft = 74;
    private const float FactsMiddle = Center + 12;
    private const float ColumnWidth = Center - FactsLeft - 18;
    private const float SignatureTop = 690;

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

    /// <summary>A list of all when there are several, then two pages for each disk.</summary>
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
            : F("{0}, davon {1} gelöscht und {2} nicht gelöscht.", "{0}, {1} of them erased and {2} not erased.", Texts.Disks(jobs.Count), erased, jobs.Count - erased), PaperStyle.Body, 12);
        pages.Table(
            [
                new PaperColumn(T("Zertifikat", "Certificate"), 23, PaperStyle.Mono), new PaperColumn(T("Modell", "Model"), 22), new PaperColumn(T("Seriennummer", "Serial number"), 20, PaperStyle.Mono),
                new PaperColumn(T("Größe", "Size"), 8), new PaperColumn(T("Ergebnis", "Result"), 14, PaperStyle.Strong), new PaperColumn(T("Verfahren", "Method"), 18), new PaperColumn(T("Fertig", "Finished"), 13),
            ],
            jobs.Select(job => (IReadOnlyList<string>)
            [
                job.State == WipeState.Erased ? job.CertificateNumber : "–", Texts.Name(job.Model), Dash(job.Serial), Texts.DiskSize(job.Size), Texts.State(job.State), Texts.Method(job.Method), job.Finished is { } finished ? Date(finished) : "–",
            ]));
    }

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
        pages.Centered(job.Organization, 127, 14, isBold: true, SKColors.Black);
        pages.Centered(TitleOf(job), 172, 33, isBold: true, colour);
        if (isErased)
        {
            pages.Centered(F("Nr. {0}", "No. {0}", job.CertificateNumber), 194, 10.5f, isBold: false, Grey);
        }

        var day = (job.Finished ?? AppClock.UtcNow).ToLocalTime().ToString(IsGerman ? "d.\u00a0MMMM\u00a0yyyy" : "MMMM\u00a0d,\u00a0yyyy", Culture);
        var statement = !isErased ? T("Dieser Datenträger ist NICHT sicher gelöscht.", "This medium is NOT securely erased.") + "\n" + Texts.Outcome(job)
            : job.Method == WipeMethodId.Firmware
                ? F("Hiermit wird bestätigt, dass sich der unten genannte Datenträger am {0} vollständig selbst gelöscht hat, auch in seinen Reservebereichen.", "This is to certify that the medium named below completely erased itself on {0}, including its spare areas.", day)
                : F("Hiermit wird bestätigt, dass alle ansprechbaren Bereiche des unten genannten Datenträgers am {0} überschrieben wurden. {1}", "This is to certify that every addressable area of the medium named below was overwritten on {0}. {1}", day, Proof(job));
        pages.Paragraph(statement.Trim(), 226, 400, 12.5f, isBold: !isErased);

        Column(pages, FactsLeft, T("Datenträger", "Medium"), colour,
            (T("Modell", "Model"), Texts.Name(job.Model)), (T("Seriennummer", "Serial number"), Dash(job.Serial)), (T("Größe", "Size"), Texts.DiskSize(job.Size)), (T("Art", "Kind"), Texts.Kind(job.Bus, job.IsSolidState)),
            (T("Notiz", "Note"), job.Note));
        Column(pages, FactsMiddle, T("Löschung", "Erasure"), colour,
            (T("Verfahren", "Technique"), Texts.Method(job.Method)), (T("Stufe", "Level"), Level(job)), (T("Prüfung", "Verification"), ShortVerification(job)),
            (T("Fertig", "Finished"), job.Finished is { } finished ? Date(finished) : "–"), (T("Werkzeug", "Tool"), $"ThixShred {job.Version}"));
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
        pages.At(T("Datum, Ort", "Date, place"), FactsLeft, SignatureTop + 13, 8.5f, isBold: false, Grey);
        pages.At(job.Operator.Length > 0 ? F("Unterschrift ({0})", "Signature ({0})", job.Operator) : T("Unterschrift", "Signature"), PaperPages.Width - FactsLeft - 190, SignatureTop + 13, 8.5f, isBold: false, Grey, 190);
        pages.Centered(T("Durchgänge, Prüfung und SMART-Werte stehen auf der nächsten Seite.", "The passes, the verification and the SMART values stand on the next page."), 752, 8.5f, isBold: false, Grey);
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

    private static void Column(PaperPages pages, float left, string heading, SKColor colour, params (string Name, string Value)[] facts)
    {
        pages.At(heading, left, FactsTop, 12.5f, isBold: true, colour);
        pages.Draw(canvas =>
        {
            using var line = Line(colour, 0.7f);
            canvas.DrawLine(left, FactsTop + 7, left + ColumnWidth, FactsTop + 7, line);
        });
        var y = FactsTop + 26;
        foreach (var (name, value) in facts.Where(fact => fact.Value.Length > 0))
        {
            pages.At(name, left, y, 8.5f, isBold: false, Grey);
            y = pages.Block(value, left, y + 14, ColumnWidth, 11.5f, isBold: true) + 19;
        }
    }

    /// <summary>A round seal with a check mark: two rings, the word, and what was reached.</summary>
    private static void AddSeal(PaperPages pages, WipeJob job)
    {
        const float radius = 46, y = 618;
        pages.Draw(canvas =>
        {
            using var outer = Line(Accent, 2.6f);
            using var inner = Line(Accent, 0.8f);
            using var mark = Line(Accent, 5.5f);
            mark.StrokeCap = SKStrokeCap.Round;
            mark.StrokeJoin = SKStrokeJoin.Round;
            canvas.DrawCircle(Center, y, radius, outer);
            canvas.DrawCircle(Center, y, radius - 5, inner);
            using var check = new SKPath();
            check.MoveTo(Center - 15, y - 12);
            check.LineTo(Center - 4, y - 1);
            check.LineTo(Center + 17, y - 23);
            canvas.DrawPath(check, mark);
        });
        pages.Centered(T("GELÖSCHT", "ERASED"), y + 16, 9.5f, isBold: true, Accent);
        pages.Centered(job.Method == WipeMethodId.Firmware ? "NIST Purge" : "NIST Clear", y + 28, 7.5f, isBold: false, Accent);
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
            (T("Größe", "Size"), F("{0} ({1} Byte)", "{0} ({1} bytes)", Texts.DiskSize(job.Size), Ui.FormatCount(job.Size))),
            (T("Art", "Kind"), Texts.Kind(job.Bus, job.IsSolidState)),
            (T("Vorher darauf", "On it before"), job.Contents));

        Facts(pages, T("Löschung", "Erasure"),
            (T("Stufe", "Level"), Level(job)),
            (T("Verfahren", "Technique"), $"{Texts.Method(job.Method)}, {Texts.Passes(job.Method)}"),
            (T("Prüfung", "Verification"), Verified(job)),
            (T("Zeit", "Time"), F("{0} bis {1}", "{0} to {1}", job.Started is { } started ? Date(started) : "–", job.Finished is { } finished ? Date(finished) : "–")),
            (T("Dauer und Tempo", "Duration and speed"), job.ActiveSeconds > 0 ? job.AverageSpeed > 0 ? F("{0}, im Schnitt {1}", "{0}, {1} on average", Texts.Duration(job.ActiveSeconds), Texts.Speed(job.AverageSpeed)) : Texts.Duration(job.ActiveSeconds) : ""),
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

        AddSmart(pages, job);
        AddLimits(pages, job);
        Ranges(pages, T("Nicht überschriebene Stellen", "Places that were not overwritten"), job.Unwritten);
        Ranges(pages, T("Nicht bestätigte Stellen", "Places that were not confirmed"), job.Unverified);
        Facts(pages, T("Durchgeführt von", "Performed by"), (T("Name", "Name"), job.Operator), (T("Organisation", "Organization"), job.Organization), (T("Notiz", "Note"), job.Note));
    }

    /// <summary>The health of the disk before and after; what changed while it was erased can be seen.</summary>
    private static void AddSmart(PaperPages pages, WipeJob job)
    {
        var (before, after) = (job.HealthBefore, job.HealthAfter);
        if ((before ?? after) is not { } known || known.Verdict == DiskHealth.Unknown)
        {
            return;
        }

        pages.Heading(T("SMART-Werte vorher und nachher", "SMART values before and after"));
        string Verdict(HealthReport? health) => health is null || health.Verdict == DiskHealth.Unknown ? "–" : Texts.Health(health.Verdict);
        string Value(HealthReport? health, int id) => health?.Values.FirstOrDefault(value => value.Id == id) is { } value ? SmartTexts.Raw(value) : "–";
        var rows = new List<IReadOnlyList<string>> { new[] { T("Zustand", "Health"), Verdict(before), Verdict(after) } };
        rows.AddRange(SmartTexts.Compared.Where(id => known.Values.Any(value => value.Id == id)).Select(id => (IReadOnlyList<string>)[SmartTexts.Name(id), Value(before, id), Value(after, id)]));
        pages.Table([new PaperColumn(T("Wert", "Value"), 44), new PaperColumn(T("Vorher", "Before"), 28), new PaperColumn(T("Nachher", "After"), 28)], rows);
    }

    /// <summary>What overwriting cannot reach, for this very disk. Whoever reads the certificate decides whether that matters.</summary>
    private static void AddLimits(PaperPages pages, WipeJob job)
    {
        if (job.State != WipeState.Erased || job.Method == WipeMethodId.Firmware)
        {
            return;
        }

        var limits = new List<string>();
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
        : job.Method == WipeMethodId.Firmware ? T("Purge nach NIST SP 800-88", "Purge as of NIST SP 800-88") : T("Clear nach NIST SP 800-88", "Clear as of NIST SP 800-88");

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
