using SkiaSharp;
using ThixShred.Core.Infrastructure;
using ThixShred.Core.Models;

namespace ThixShred.Reports;

/// <summary>What stands on every certificate besides the disk: the logo of the person's own company (null: that of ThixShred).</summary>
internal sealed record CertificateLook(string? LogoPath = null);

/// <summary>
/// The papers of an erased disk. Page one is the certificate: the statement with its seal, the numbers of the erasure, the disk and the method, and – only when an organization or a customer is given –
/// who erased for whom, with a line to sign. Without both it keeps to the erasure itself and shows its course instead. Then comes the record behind it, with the fields NIST SP 800-88 Rev. 2 asks for in
/// its sample (appendix C), every pass, and the SMART values before and after. A disk that was not erased gets no certificate: the same page says so at the top, in words, in grey and without a seal.
/// Several disks begin with a list of all.
/// </summary>
internal static class CertificateSheet
{
    private const int MaximumRanges = 12;

    // page one, in points
    private const float Left = PaperPages.Side;
    private const float Right = PaperPages.Width - PaperPages.Side;
    private const float HeadTop = 40;
    private const float PanelTop = 92;
    private const float PanelInside = 24;
    private const float SealRadius = 47;
    private const float ColumnGap = 26;
    private const float ColumnWidth = (PaperPages.Inner - ColumnGap) / 2;
    private const float NameWidth = 76;

    /// <summary>Above this line ends what is variable: below it somebody signs.</summary>
    private const float BodyEnd = 628;
    private const float SignatureTop = 670;
    private const float CodeTop = 716;

    /// <summary>How long a text on page one may be, tried one after the other.</summary>
    private static readonly int[] LongestTexts = [80, 48, 24];

    private static readonly SKColor Accent = PaperPages.Accent;
    private static readonly SKColor DarkAccent = new(118, 36, 12);
    private static readonly SKColor Grey = PaperPages.Muted;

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
                pages.RunningHead("");
                pages.NewPage();
            }

            AddCertificate(pages, jobs[index], look ?? new CertificateLook());
            pages.RunningHead(Subject(jobs[index]));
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
            : F("{0}, davon {1} gelöscht und {2} nicht gelöscht.", "{0}, {1} of them erased and {2} not erased.", Texts.Disks(jobs.Count), erased, jobs.Count - erased), PaperStyle.Body, 10);
        pages.Tiles([
            (T("Platten", "Disks"), Ui.FormatCount(jobs.Count)), (T("Gelöscht", "Erased"), Ui.FormatCount(erased)), (T("Nicht gelöscht", "Not erased"), Ui.FormatCount(jobs.Count - erased)),
            (T("Gelöschte Menge", "Amount erased"), Texts.DiskSize(jobs.Where(job => job.State == WipeState.Erased).Sum(job => job.Size))),
        ]);
        var (performers, customers, operators) = (Same(jobs.Select(job => OnOneLine(job.Performer))), Same(jobs.Select(job => OnOneLine(job.Customer))), Same(jobs.Select(job => job.Operator)));
        pages.Facts([.. new[] { (T("Durchgeführt von", "Performed by"), performers), (T("Kunde", "Customer"), customers), (T("Gelöscht von", "Erased by"), operators), (T("Computer", "Computer"), Same(jobs.Select(job => job.Computer))) }.Where(fact => fact.Item2.Length > 0)]);
        pages.Space(12);
        var colours = jobs.GroupBy(Texts.Result).ToDictionary(same => same.Key, same => same.First() is { State: WipeState.Erased } job ? job.HiddenBytes > 0 ? PaperPages.Watch : PaperPages.Good : PaperPages.Bad);
        pages.Table(
            [
                new PaperColumn(T("Zertifikat", "Certificate"), 31, PaperStyle.Mono), new PaperColumn(T("Platte und Seriennummer", "Disk and serial number"), 32), new PaperColumn(T("Größe", "Size"), 11),
                new PaperColumn(T("Ergebnis", "Result"), 19, PaperStyle.Strong, text => colours[text]), new PaperColumn(T("Verfahren", "Method"), 24), new PaperColumn(T("Fertig", "Finished"), 16),
            ],
            jobs.Select(job => (IReadOnlyList<string>)
            [
                job.State == WipeState.Erased ? job.CertificateNumber : "–", $"{Texts.Name(job.Model)}\n{Dash(job.Serial)}", Texts.DiskSize(job.Size), Texts.Result(job), Texts.Method(job.Method), job.Finished is { } finished ? Date(finished) : "–",
            ]));
        if (performers.Length == 0 && customers.Length == 0)
        {
            return; // nobody signs for anybody
        }

        pages.Signature(T("Ort, Datum", "Place, date"), operators.Length > 0 && !operators.Contains('\n', StringComparison.Ordinal) ? F("Unterschrift ({0})", "Signature ({0})", operators) : T("Unterschrift", "Signature"));
    }

    /// <summary>What all of them say, or every version of it.</summary>
    private static string Same(IEnumerable<string> values) => string.Join("\n", values.Where(value => value.Length > 0).Distinct());

    // ---- Page one: the certificate -------------------------------------------------------------------------------------------------------

    private static void AddCertificate(PaperPages pages, WipeJob job, CertificateLook look)
    {
        AddHead(pages, job, look);
        var top = pages.Tiles(AddPanel(pages, job) + 12, Numbers(job)) + 28;
        var isBetweenParties = !job.Performer.IsEmpty || !job.Customer.IsEmpty;

        // long names and addresses are cut here before they reach the signature; the record on the next page has them whole
        var longest = LongestTexts.First(limit => limit == LongestTexts[^1] || pages.Try(() => Body(limit)) <= BodyEnd);
        var end = Body(longest);
        if (isBetweenParties)
        {
            AddSignature(pages, job);
        }
        else if (HasCurve(job) && CodeTop - end > 160)
        {
            // the certificate keeps to the erasure: its course stands where others sign
            Section(pages, Left, end, PaperPages.Inner, T("Verlauf", "Course"), Colour(job));
            pages.MoveTo(end + 18);
            pages.Chart(job.Curve, Math.Min(180, CodeTop - end - 62), Colour(job), 0, Texts.Speed, job.AverageSpeed);
        }

        pages.Barcode(string.Join(':', new[] { job.Model, job.Serial }.Where(part => part.Length > 0)), CodeTop, 26, 220);
        pages.Until(T("Auf den nächsten Seiten: technisches Protokoll, Verlauf, SMART-Werte", "On the next pages: technical record, course, SMART values"), Right, CodeTop + 37, 7.5f, isBold: false, Grey);

        float Body(int limit)
        {
            string Short(string text) => text.Length <= limit ? text : text[..(limit - 1)].TrimEnd() + "…";
            const float second = Left + ColumnWidth + ColumnGap;
            var facts = Math.Max(
                Column(pages, Left, top, T("Datenträger", "Medium"), Colour(job),
                    (T("Modell", "Model"), Texts.Name(job.Model)), (T("Seriennummer", "Serial number"), Dash(job.Serial)), (T("Größe", "Size"), Texts.DiskSize(job.Size)), (T("Art", "Kind"), Texts.Kind(job.Bus, job.IsSolidState)),
                    (T("Notiz", "Note"), Short(job.Note))),
                Column(pages, second, top, T("Löschung", "Erasure"), Colour(job),
                    (T("Ergebnis", "Result"), Texts.Result(job)), (T("Verfahren", "Technique"), Texts.Method(job.Method)), (T("Stufe", "Level"), Level(job)), (T("Prüfung", "Verification"), ShortVerification(job)),
                    (T("Beginn", "Start"), job.Started is { } started ? Date(started) : "–"), (T("Ende", "End"), job.Finished is { } finished ? Date(finished) : "–"),
                    (T("Gelöscht von", "Erased by"), isBetweenParties ? "" : Short(job.Operator)))) + 14;
            if (!isBetweenParties)
            {
                return facts;
            }

            // a single one stands at the left
            var performer = AddParty(pages, Left, facts, T("Durchgeführt von", "Performed by"), job.Performer, Short, Colour(job));
            var customer = AddParty(pages, job.Performer.IsEmpty ? Left : second, facts, T("Kunde", "Customer"), job.Customer, Short, Colour(job));
            return Math.Max(performer, customer);
        }
    }

    private static SKColor Colour(WipeJob job) => job.State == WipeState.Erased ? Accent : Grey;

    /// <summary>The numbers of the erasure; what nobody measured is left out.</summary>
    private static List<(string Name, string Value)> Numbers(WipeJob job) =>
    [
        .. new[]
        {
            (T("Durchgänge", "Passes"), job.Method == WipeMethodId.Firmware ? "" : F("{0} von {1}", "{0} of {1}", job.Passes.Count(pass => pass.Phase != WipePhase.Verify), Math.Max(1, job.PassCount))),
            (T("Zurückgelesen", "Read back"), job.Compared == 0 ? "" : job.Method == WipeMethodId.Firmware ? F("{0} Stellen", "{0} places", Ui.FormatCount(job.Compared / 4096)) : Texts.DiskSize(job.Compared)),
            (T("Dauer", "Duration"), job.ActiveSeconds > 0 ? Texts.Duration(job.ActiveSeconds) : ""),
            (T("Tempo im Schnitt", "Average speed"), job.AverageSpeed > 0 ? Texts.Speed(job.AverageSpeed) : ""),
        }.Where(number => number.Item2.Length > 0),
    ];

    /// <summary>The logo, beside it who erases (nobody given: ThixShred), at the right the number.</summary>
    private static void AddHead(PaperPages pages, WipeJob job, CertificateLook look)
    {
        var logo = AddLogo(pages, look);
        var number = job.State == WipeState.Erased ? F("Nr. {0}", "No. {0}", job.CertificateNumber) : "";
        pages.Until(number, Right, HeadTop + 22, 9.5f, isBold: false, Grey);
        var name = job.Performer.Name.Length > 0 ? job.Performer.Name : look.LogoPath is null ? "ThixShred" : "";
        var (left, room) = (Left + logo + 11, PaperPages.Inner - logo - 11 - (number.Length > 0 ? pages.WidthOf(number, 9.5f, isBold: false) + 20 : 0));
        if (pages.WidthOf(name, 14, isBold: true) <= room)
        {
            pages.At(name, left, HeadTop + 23, 14, isBold: true, PaperPages.Black);
        }
        else
        {
            pages.Block(name, left, HeadTop + 15, room, 10.5f, isBold: true);
        }
    }

    /// <summary>Draws the logo and returns how wide it is.</summary>
    private static float AddLogo(PaperPages pages, CertificateLook look)
    {
        const float height = 36, widest = 170;
        var picture = look.LogoPath is { } path && File.Exists(path) ? SKBitmap.Decode(path) : null;
        if (picture is null)
        {
            using var own = typeof(CertificateSheet).Assembly.GetManifestResourceStream("certificate-logo.png");
            picture = own is null ? null : SKBitmap.Decode(own);
        }

        if (picture is null || picture.Width < 1 || picture.Height < 1)
        {
            return 0;
        }

        pages.Keep(picture);
        var scale = Math.Min(height / picture.Height, widest / picture.Width);
        var (width, tall) = (picture.Width * scale, picture.Height * scale);
        pages.Draw(canvas =>
        {
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(picture, SKRect.Create(Left, HeadTop + (height - tall) / 2, width, tall), paint);
        });
        return width;
    }

    /// <summary>The title and the statement on a ground of their own, with the seal; grey and without a seal for a disk that is not erased. Returns where it ends.</summary>
    private static float AddPanel(PaperPages pages, WipeJob job)
    {
        var isErased = job.State == WipeState.Erased;
        var day = (job.Finished ?? AppClock.UtcNow).ToLocalTime().ToString(IsGerman ? "d.\u00a0MMMM\u00a0yyyy" : "MMMM\u00a0d,\u00a0yyyy", Culture);
        var statement = !isErased ? T("Dieser Datenträger ist NICHT sicher gelöscht.", "This medium is NOT securely erased.") + "\n" + Texts.OutcomeAndWayOut(job)
            : job.Method == WipeMethodId.Firmware
                ? F("Hiermit wird bestätigt, dass sich der unten genannte Datenträger am {0} vollständig selbst gelöscht hat, auch in seinen Reservebereichen.", "This is to certify that the medium named below completely erased itself on {0}, including its spare areas.", day)
                : F("Hiermit wird bestätigt, dass alle ansprechbaren Bereiche des unten genannten Datenträgers am {0} überschrieben wurden. {1}", "This is to certify that every addressable area of the medium named below was overwritten on {0}. {1}", day, Proof(job));
        var exception = isErased && job.HiddenBytes > 0
            ? F("Ausgenommen sind {0}, die die Platte verbirgt (HPA/DCO): Sie wurden NICHT gelöscht.", "Excepted are {0} that the disk hides (HPA/DCO): they were NOT erased.", Texts.DiskSize(job.HiddenBytes))
            : "";
        var width = PaperPages.Inner - 2 * PanelInside - (isErased ? 2 * SealRadius + 26 : 0);
        var height = Math.Max(isErased ? 2 * SealRadius + 44 : 0, pages.Try(Words) + 24 - PanelTop);
        var seal = new SKPoint(Right - PanelInside - SealRadius, PanelTop + height / 2);
        pages.Draw(canvas =>
        {
            var area = SKRect.Create(Left, PanelTop, PaperPages.Inner, height);
            using var shade = SKShader.CreateLinearGradient(new SKPoint(area.Left, area.Top), new SKPoint(area.Right, area.Bottom), isErased ? [Accent, DarkAccent] : [new SKColor(96, 94, 92), new SKColor(62, 60, 58)], SKShaderTileMode.Clamp);
            using var ground = new SKPaint { Shader = shade, IsAntialias = true, Style = SKPaintStyle.Fill };
            using var shape = new SKRoundRect(area, 12, 12);
            canvas.DrawRoundRect(shape, ground);
            if (!isErased)
            {
                return;
            }

            // fine lines around the seal, as on a share or a banknote
            using var fine = Line(SKColors.White.WithAlpha(30), 0.5f);
            canvas.Save();
            canvas.ClipRoundRect(shape, antialias: true);
            canvas.Translate(seal.X, seal.Y);
            for (var turn = 0; turn < 30; turn++)
            {
                canvas.RotateDegrees(6);
                canvas.DrawOval(0, 0, 168, 74, fine);
            }

            canvas.Restore();
        });
        Words();
        if (isErased)
        {
            AddSeal(pages, job, seal);
        }

        return PanelTop + height;

        float Words()
        {
            pages.At(TitleOf(job), Left + PanelInside, PanelTop + 48, 29, isBold: true, SKColors.White, width);
            var end = pages.Block(statement, Left + PanelInside, PanelTop + 74, width, 10.5f, isBold: !isErased, SKColors.White, 1.45f);
            return exception.Length == 0 ? end : pages.Block(exception, Left + PanelInside, end + 19, width, 10.5f, isBold: true, SKColors.White, 1.45f);
        }
    }

    /// <summary>A heading with a line below it.</summary>
    private static void Section(PaperPages pages, float left, float top, float width, string heading, SKColor colour)
    {
        pages.At(heading, left, top, 11.5f, isBold: true, colour);
        pages.Draw(canvas =>
        {
            using var line = Line(colour, 0.9f);
            canvas.DrawLine(left, top + 7, left + width, top + 7, line);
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

        Section(pages, left, top, ColumnWidth, heading, colour);
        return pages.Rows(left, top + 22, ColumnWidth, NameWidth, known);
    }

    /// <summary>One side as in a letter: the name, then address, contact and phone. Nobody given: nothing.</summary>
    private static float AddParty(PaperPages pages, float left, float top, string heading, Party party, Func<string, string> shorten, SKColor colour)
    {
        if (party.IsEmpty)
        {
            return 0;
        }

        Section(pages, left, top, ColumnWidth, heading, colour);
        var y = top + 8;
        foreach (var (text, isName) in new[] { (party.Name, true), (party.Address, false), (party.Contact, false), (party.Phone, false) }.Where(line => line.Item1.Length > 0))
        {
            y = pages.Block(shorten(text), left, y + 14.5f, ColumnWidth, isName ? 10.5f : 9.5f, isName);
        }

        return y;
    }

    private static void AddSignature(PaperPages pages, WipeJob job)
    {
        const float second = Left + ColumnWidth + ColumnGap;
        pages.Draw(canvas =>
        {
            using var line = Line(Grey, 0.7f);
            canvas.DrawLine(Left, SignatureTop, Left + ColumnWidth, SignatureTop, line);
            canvas.DrawLine(second, SignatureTop, Right, SignatureTop, line);
        });
        pages.At(T("Ort, Datum", "Place, date"), Left, SignatureTop + 13, 8.5f, isBold: false, Grey);
        pages.At(job.Operator.Length > 0 ? F("Unterschrift ({0})", "Signature ({0})", job.Operator) : T("Unterschrift", "Signature"), second, SignatureTop + 13, 8.5f, isBold: false, Grey, ColumnWidth);
    }

    /// <summary>A round seal with a check mark: two rings, the word, and what was reached.</summary>
    private static void AddSeal(PaperPages pages, WipeJob job, SKPoint place)
    {
        var (x, y) = (place.X, place.Y);
        pages.Draw(canvas =>
        {
            using var ground = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Fill };
            using var inner = Line(Accent, 0.9f);
            using var mark = Line(Accent, 6);
            mark.StrokeCap = SKStrokeCap.Round;
            mark.StrokeJoin = SKStrokeJoin.Round;
            canvas.DrawCircle(x, y, SealRadius, ground);
            canvas.DrawCircle(x, y, SealRadius - 5, inner);
            if (job.HiddenBytes > 0)
            {
                // something is left out: an exclamation mark, not a check mark
                canvas.DrawLine(x, y - 27, x, y - 13, mark);
                canvas.DrawPoint(x, y - 3, mark);
                return;
            }

            using var check = new SKPath();
            check.MoveTo(x - 16, y - 12);
            check.LineTo(x - 4, y);
            check.LineTo(x + 18, y - 24);
            canvas.DrawPath(check, mark);
        });
        pages.Around(job.HiddenBytes > 0 ? T("EINGESCHRÄNKT", "WITH LIMITS") : T("GELÖSCHT", "ERASED"), x, y + 18, job.HiddenBytes > 0 ? 8 : 11, isBold: true, Accent);
        pages.Around(job.HiddenBytes > 0 ? T("sichtbarer Teil", "visible part") : job.Method == WipeMethodId.Firmware ? "NIST Purge" : "NIST Clear", x, y + 29, job.HiddenBytes > 0 ? 7 : 8, isBold: false, Accent);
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
        pages.Text(T("Technisches Protokoll", "Technical record"), PaperStyle.Title, 8);
        pages.Callout(job.State == WipeState.Erased ? Texts.Outcome(job) : T("Diese Platte ist NICHT sicher gelöscht.", "This disk is NOT securely erased.") + " " + Texts.OutcomeAndWayOut(job), isGood: job.State == WipeState.Erased && job.HiddenBytes == 0);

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
        Ranges(pages, T("Nicht bestätigte Stellen", "Places that were not confirmed"), job.Unverified, job.Unreadable is { } unreadable ? range => Why(range, unreadable) : null);
        Facts(pages, T("Bearbeitung", "Handling"), (T("Gelöscht von", "Erased by"), job.Operator), (T("Organisation", "Organization"), OnOneLine(job.Performer)), (T("Kunde", "Customer"), OnOneLine(job.Customer)), (T("Notiz", "Note"), job.Note));
    }

    /// <summary>Not a disk that erases itself, nor one that was done at once.</summary>
    private static bool HasCurve(WipeJob job) => job.Curve.Count(point => point > 0) >= 8;

    /// <summary>How fast and how warm the disk was on its way: a drop of the speed at one place is often the first sign of a bad surface.</summary>
    private static void AddCurves(PaperPages pages, WipeJob job)
    {
        if (!HasCurve(job))
        {
            return;
        }

        pages.NewPage();
        pages.Text(T("Tempo und Temperatur", "Speed and temperature"), PaperStyle.Title, 4);
        pages.Heading(T("Tempo über den Fortschritt", "Speed over the progress"));
        pages.Text(Range(job.Curve, Texts.Speed), PaperStyle.Body, 10);
        pages.Chart(job.Curve, 210, Accent, 0, Texts.Speed, job.AverageSpeed);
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
        pages.Text(known.Source == SmartSource.None ? "" : SmartTexts.Source(known.Source), PaperStyle.Small, 8);
        string Verdict(HealthReport? health) => health is null || health.Verdict == DiskHealth.Unknown ? "–" : Texts.Health(health.Verdict);
        string Value(HealthReport? health, int id) => health?.Values.FirstOrDefault(value => value.Id == id) is { } value ? SmartTexts.Raw(value) : "–";
        string Mark(int? mark) => mark is { } number ? number.ToString(Culture) : "–";
        SKColor? Ink(string word) => word == Texts.Health(DiskHealth.Good) ? PaperPages.Good : word == Texts.Health(DiskHealth.Watch) ? PaperPages.Watch : word == Texts.Health(DiskHealth.Bad) ? PaperPages.Bad : null;
        var rows = new List<IReadOnlyList<string>> { new[] { "", T("Zustand", "Health"), Verdict(before), Verdict(after), "", "", "", "" } };
        foreach (var id in known.Values.Select(value => value.Id))
        {
            var last = after?.Values.FirstOrDefault(value => value.Id == id) ?? known.Values.First(value => value.Id == id);
            rows.Add([id < 256 ? id.ToString(Culture) : "", SmartTexts.Name(id), Value(before, id), Value(after, id), Mark(last.Current), Mark(last.Worst), Mark(last.Threshold), last.Verdict == DiskHealth.Unknown ? "–" : Texts.Health(last.Verdict)]);
        }

        // SAS and NVMe disks know neither numbers nor marks: what is empty from top to bottom is left out
        PaperColumn[] columns =
        [
            new(T("Nr.", "No."), 6), new(T("Wert", "Value"), 34), new(T("Vorher", "Before"), 18, Colour: Ink), new(T("Nachher", "After"), 18, Colour: Ink), new(T("Note", "Mark"), 8),
            new(T("Tiefste", "Worst"), 9), new(T("Grenze", "Limit"), 9), new(T("Urteil", "Verdict"), 12, Colour: Ink),
        ];
        var used = Enumerable.Range(0, columns.Length).Where(column => column is >= 1 and <= 3 || rows.Any(row => row[column] is not ("" or "–"))).ToList();
        pages.Table([.. used.Select(column => columns[column])], rows.Select(row => (IReadOnlyList<string>)[.. used.Select(column => row[column])]));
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
        pages.Text(T("An diesem Computer wurde gelöscht. Die Angaben stammen aus seiner Firmware.", "The erasure took place at this computer. The facts come from its firmware."), PaperStyle.Small, 4);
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

    private static string Why(ByteRange range, IReadOnlyList<ByteRange> unreadable) => range.SharedWith(unreadable) switch
    {
        0 => T("anderer Inhalt", "other contents"),
        var bytes when bytes == range.Length => T("nicht lesbar", "not readable"),
        _ => T("teils nicht lesbar", "partly not readable"),
    };

    /// <param name="why">The reason for each of them; null: there is only one, or nobody wrote it down.</param>
    private static void Ranges(PaperPages pages, string heading, IReadOnlyList<ByteRange> ranges, Func<ByteRange, string>? why = null)
    {
        if (ranges.Count == 0)
        {
            return;
        }

        pages.Heading(heading);
        var columns = new List<PaperColumn> { new(T("Beginnt bei Byte", "Begins at byte"), 40, PaperStyle.Mono), new(T("Länge", "Length"), 30) };
        if (why is not null)
        {
            columns.Add(new PaperColumn(T("Grund", "Reason"), 30));
        }

        pages.Table(columns, ranges.Take(MaximumRanges).Select(range => (IReadOnlyList<string>)[Ui.FormatCount(range.Start), Ui.FormatSize(range.Length), .. why is null ? Array.Empty<string>() : [why(range)]]));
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
