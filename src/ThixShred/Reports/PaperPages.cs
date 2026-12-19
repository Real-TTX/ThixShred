using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ThixShred.Reports;

/// <summary>How a text stands on paper.</summary>
public enum PaperStyle
{
    Title = 0,
    Heading = 1,
    Strong = 2,
    Body = 3,
    Small = 4,
    Mono = 5,
}

/// <param name="Share">The part of the width.</param>
public sealed record PaperColumn(string Header, float Share, PaperStyle Style = PaperStyle.Body);

/// <summary>
/// A4 pages that fill up from the top: texts, tables, the number of the page at the foot. The same drawing goes into a PDF and onto the screen, so the preview is what comes out of the printer. Black
/// on white: it is paper.
/// </summary>
public sealed class PaperPages : IDisposable
{
    internal const float Width = 595.28f;
    internal const float Height = 841.89f;
    private const float Side = 48;
    private const float Top = 48;
    private const float Bottom = 58;
    private const float Gap = 10;
    private const float Inner = Width - 2 * Side;

    private readonly List<List<Action<SKCanvas>>> _pages = [[]];
    private readonly Dictionary<PaperStyle, SKPaint> _paints;
    private readonly Dictionary<int, SKTypeface?> _others = [];
    private readonly List<SKPaint> _more = [];
    private readonly List<IDisposable> _kept = [];
    private readonly SKPaint _line = new() { Color = SKColors.LightGray, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f };
    private float _y = Top;

    public PaperPages()
    {
        var (sans, mono) = OperatingSystem.IsMacOS() ? ("Helvetica", "Menlo") : ("Segoe UI", "Consolas");
        SKPaint Paint(string family, float size, bool isBold = false, bool isMuted = false) =>
            new() { Color = isMuted ? SKColors.DimGray : SKColors.Black, IsAntialias = true, TextSize = size, Typeface = SKTypeface.FromFamilyName(family, isBold ? SKFontStyle.Bold : SKFontStyle.Normal) };
        _paints = new Dictionary<PaperStyle, SKPaint>
        {
            [PaperStyle.Title] = Paint(sans, 21, isBold: true),
            [PaperStyle.Heading] = Paint(sans, 13, isBold: true),
            [PaperStyle.Strong] = Paint(sans, 9.5f, isBold: true),
            [PaperStyle.Body] = Paint(sans, 9.5f),
            [PaperStyle.Small] = Paint(sans, 8.5f, isMuted: true),
            [PaperStyle.Mono] = Paint(mono, 8.8f),
        };
    }

    public int Count => _pages.Count;

    /// <summary>Every text that was set, in its order (tests).</summary>
    public List<string> Texts { get; } = [];

    public void Dispose()
    {
        foreach (var paint in _paints.Values.Concat(_more))
        {
            paint.Dispose();
        }

        _line.Dispose();
        _kept.ForEach(thing => thing.Dispose());
    }

    // ---- Filling ------------------------------------------------------------------------------------------------------------------------

    public void Space(float height) => _y += height;

    /// <summary>The next lines begin on a new page when there is less room than this: a heading never stands alone at the foot.</summary>
    public void Need(float height)
    {
        if (_y + height > Height - Bottom && _y > Top)
        {
            _pages.Add([]);
            _y = Top;
        }
    }

    public void Text(string text, PaperStyle style, float after = 4)
    {
        Texts.Add(text);
        foreach (var line in Wrap(text, style, Inner))
        {
            Need(LineOf(style));
            Draw(line, Side, _y, style);
            _y += LineOf(style);
        }

        _y += after;
    }

    // ---- Free drawing (the certificate) -------------------------------------------------------------------------------------------------

    /// <summary>Draws on the current page whatever it wants.</summary>
    internal void Draw(Action<SKCanvas> draw) => _pages[^1].Add(draw);

    /// <summary>Draws on the current page only to see how far it reaches; nothing of it stays.</summary>
    internal float Try(Func<float> draw)
    {
        var (page, drawings, texts) = (_pages[^1], _pages[^1].Count, Texts.Count);
        var reached = draw();
        page.RemoveRange(drawings, page.Count - drawings);
        Texts.RemoveRange(texts, Texts.Count - texts);
        return reached;
    }

    /// <summary>Something a drawing needs until the pages are written (a picture).</summary>
    internal void Keep(IDisposable thing) => _kept.Add(thing);

    /// <summary>One line at a place; <paramref name="y"/> is its base line. It is made smaller when it is wider than <paramref name="width"/>.</summary>
    internal void At(string text, float x, float y, float size, bool isBold, SKColor colour, float width = float.MaxValue)
    {
        if (text.Length == 0)
        {
            return;
        }

        Texts.Add(text);
        var paint = Ink(size, isBold, colour);
        while (paint.TextSize > 5 && Parts(text, paint).Sum(part => part.Paint.MeasureText(part.Text)) > width)
        {
            paint = Ink(paint.TextSize - 0.5f, isBold, colour);
        }

        Put(text, x, y, paint);
    }

    /// <summary>One line in the middle of the page.</summary>
    internal void Centered(string text, float y, float size, bool isBold, SKColor colour)
    {
        if (text.Length == 0)
        {
            return;
        }

        Texts.Add(text);
        var paint = Ink(size, isBold, colour);
        while (paint.TextSize > 6 && Parts(text, paint).Sum(part => part.Paint.MeasureText(part.Text)) > Inner)
        {
            paint = Ink(paint.TextSize - 0.5f, isBold, colour);
        }

        Put(text, (Width - Parts(text, paint).Sum(part => part.Paint.MeasureText(part.Text))) / 2, y, paint);
    }

    /// <summary>Lines in the middle of the page, as many as the text needs; returns the base line of the last one.</summary>
    internal float Paragraph(string text, float y, float width, float size, bool isBold)
    {
        Texts.Add(text);
        var paint = Ink(size, isBold, SKColors.Black);
        foreach (var line in Wrap(text, paint, width))
        {
            Put(line, (Width - Parts(line, paint).Sum(part => part.Paint.MeasureText(part.Text))) / 2, y, paint);
            y += size * 1.45f;
        }

        return y - size * 1.45f;
    }

    /// <summary>A text in a column, as many lines as it needs; returns the base line of the last one.</summary>
    internal float Block(string text, float x, float y, float width, float size, bool isBold)
    {
        Texts.Add(text);
        var paint = Ink(size, isBold, SKColors.Black);
        var last = y;
        foreach (var line in Wrap(text, paint, width))
        {
            Put(line, x, y, paint);
            last = y;
            y += size * 1.3f;
        }

        return last;
    }

    private void Put(string text, float x, float y, SKPaint paint)
    {
        var parts = Parts(text, paint).ToList();
        Draw(canvas =>
        {
            var at = x;
            foreach (var (piece, ink) in parts)
            {
                canvas.DrawText(piece, at, y, ink);
                at += ink.MeasureText(piece);
            }
        });
    }

    private SKPaint Ink(float size, bool isBold, SKColor colour)
    {
        var face = _paints[isBold ? PaperStyle.Strong : PaperStyle.Body].Typeface;
        if (_more.Find(paint => paint.Typeface == face && Math.Abs(paint.TextSize - size) < 0.01f && paint.Color == colour) is { } known)
        {
            return known;
        }

        var made = new SKPaint { Color = colour, IsAntialias = true, TextSize = size, Typeface = face };
        _more.Add(made);
        return made;
    }

    /// <summary>Names and values on one line each, in a column; returns the base line of the next one.</summary>
    internal float Rows(float left, float y, float width, float nameWidth, IEnumerable<(string Name, string Value)> rows)
    {
        foreach (var (name, value) in rows)
        {
            At(name, left, y, 8.5f, isBold: false, SKColors.DimGray, nameWidth - 6);
            y = Block(value, left + nameWidth, y, width - nameWidth, 9.5f, isBold: true) + 16;
        }

        return y;
    }

    /// <summary>A barcode over the middle of the page, with what it says below it.</summary>
    internal void Barcode(string text, float y, float height, float widest)
    {
        const float module = 1.05f;
        var modules = Code128.Encode(text);
        var width = Math.Min(widest, modules.Length * module);
        var left = (Width - width) / 2;
        Draw(canvas =>
        {
            // not smoothed: the edges have to be sharp
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
            var step = width / modules.Length;
            for (var at = 0; at < modules.Length;)
            {
                var end = at;
                while (end < modules.Length && modules[end] == modules[at])
                {
                    end++;
                }

                if (modules[at])
                {
                    canvas.DrawRect(left + at * step, y, (end - at) * step, height, ink);
                }

                at = end;
            }
        });
        Centered(text, y + height + 10, 7.5f, isBold: false, SKColors.DimGray);
    }

    /// <summary>One curve over the progress of a job (0 to 100 %): what is not known is a gap. The average is a dashed line with its name.</summary>
    internal void Chart(IReadOnlyList<float> points, float height, SKColor colour, float bottom, Func<double, string> label)
    {
        const float axis = 62;
        var known = points.Where(point => point > 0).ToList();
        if (known.Count < 2)
        {
            return;
        }

        Need(height + 34);
        var (left, right, top) = (Side + axis, Width - Side - 4, _y);
        var foot = top + height;
        var ticks = Ticks(bottom, known.Max());
        var (low, high) = (ticks[0], ticks[^1]);
        float Y(double value) => foot - (float)((value - low) / (high - low)) * height;
        float X(double place) => left + (float)place * (right - left);
        var muted = Ink(7.5f, isBold: false, SKColors.DimGray);
        var strong = Ink(8, isBold: true, SKColors.Black);
        var average = known.Average();
        string Tick(double value) => value == 0 ? "0" : label(value);
        foreach (var text in ticks.Select(Tick))
        {
            Texts.Add(text);
        }

        Texts.Add(F("Schnitt {0}", "Average {0}", label(average)));
        var averageText = Texts[^1];
        Draw(canvas =>
        {
            using var grid = new SKPaint { Color = new SKColor(225, 225, 225), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f };
            using var line = new SKPaint { Color = colour, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            using var wash = new SKPaint { Color = colour.WithAlpha(24), IsAntialias = true, Style = SKPaintStyle.Fill };
            using var dash = SKPathEffect.CreateDash([5, 3.5f], 0);
            using var reference = new SKPaint { Color = SKColors.DimGray, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, PathEffect = dash };
            foreach (var tick in ticks)
            {
                canvas.DrawLine(left, Y(tick), right, Y(tick), grid);
                var text = Tick(tick);
                canvas.DrawText(text, left - 7 - muted.MeasureText(text), Y(tick) + 2.6f, muted);
            }

            for (var part = 0; part <= 4; part++)
            {
                var text = F("{0} %", "{0}%", part * 25);
                canvas.DrawText(text, X(part / 4.0) - muted.MeasureText(text) * (part == 4 ? 1 : part == 0 ? 0 : 0.5f), foot + 12, muted);
            }

            canvas.DrawLine(left, Y(average), right, Y(average), reference);
            using var path = new SKPath();
            for (var index = 0; index < points.Count;)
            {
                if (points[index] <= 0)
                {
                    index++;
                    continue;
                }

                using var area = new SKPath();
                var first = X((index + 0.5) / points.Count);
                area.MoveTo(first, foot);
                path.MoveTo(first, Y(points[index]));
                var last = first;
                for (; index < points.Count && points[index] > 0; index++)
                {
                    last = X((index + 0.5) / points.Count);
                    path.LineTo(last, Y(points[index]));
                    area.LineTo(last, Y(points[index]));
                }

                area.LineTo(last, foot);
                area.Close();
                canvas.DrawPath(area, wash);
            }

            canvas.DrawPath(path, line);

            // the name of the dashed line, on a white ground so that the curve does not cross it
            var (width, at) = (strong.MeasureText(averageText), Y(average) < top + 16 ? Y(average) + 12 : Y(average) - 5);
            using var ground = new SKPaint { Color = SKColors.White.WithAlpha(225), Style = SKPaintStyle.Fill };
            canvas.DrawRect(right - width - 6, at - 8.5f, width + 6, 11.5f, ground);
            canvas.DrawText(averageText, right - width - 3, at, strong);
        });
        _y = foot + 34;
    }

    /// <summary>Round numbers from the bottom to above the highest value: four to six of them.</summary>
    private static List<double> Ticks(double bottom, double highest)
    {
        var raw = Math.Max(1e-6, highest - bottom) / 4;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(factor => factor * power).First(candidate => candidate >= raw);
        var low = Math.Floor(bottom / step) * step;
        var ticks = new List<double> { low };
        while (ticks[^1] < highest)
        {
            ticks.Add(ticks[^1] + step);
        }

        return ticks;
    }

    /// <summary>What follows begins on a page of its own.</summary>
    public void NewPage()
    {
        _pages.Add([]);
        _y = Top;
    }

    /// <summary>Names and values in two columns, without lines.</summary>
    public void Facts(IReadOnlyList<(string Name, string Value)> facts)
    {
        const float nameWidth = 130;
        foreach (var (name, value) in facts)
        {
            Texts.AddRange([name, value]);
            var lines = Wrap(value, PaperStyle.Body, Inner - nameWidth).ToList();
            Need(lines.Count * LineOf(PaperStyle.Body));
            Draw(name, Side, _y, PaperStyle.Small);
            foreach (var line in lines)
            {
                Draw(line, Side + nameWidth, _y, PaperStyle.Body);
                _y += LineOf(PaperStyle.Body);
            }

            _y += 2;
        }
    }

    /// <summary>Two lines to write on, below what stands on the page.</summary>
    public void Signature(string left, string right)
    {
        const float width = 190;
        Need(70);
        var y = _y + 50;
        Draw(canvas =>
        {
            canvas.DrawLine(Side, y, Side + width, y, _line);
            canvas.DrawLine(Width - Side - width, y, Width - Side, y, _line);
        });
        At(left, Side, y + 13, 8.5f, isBold: false, SKColors.DimGray, width);
        At(right, Width - Side - width, y + 13, 8.5f, isBold: false, SKColors.DimGray, width);
        _y = y + 20;
    }

    public void Heading(string text)
    {
        _y += _y > Top ? 14 : 0;
        Need(90);
        Text(text, PaperStyle.Heading, 5);
    }

    /// <summary>A table; its head stands again on every page, and no row is torn apart.</summary>
    public void Table(IReadOnlyList<PaperColumn> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var room = Inner - Gap * (columns.Count - 1);
        var total = columns.Sum(column => column.Share);
        var widths = columns.Select(column => room * column.Share / total).ToList();
        Need(LineOf(PaperStyle.Small) + 3 * LineOf(PaperStyle.Body));
        Head();
        foreach (var row in rows)
        {
            Texts.AddRange(row);
            var cells = row.Select((cell, index) => Wrap(cell, columns[index].Style, widths[index]).ToList()).ToList();
            var height = cells.Select((lines, index) => lines.Count * LineOf(columns[index].Style)).DefaultIfEmpty().Max() + 7;
            if (_y + height > Height - Bottom && _y > Top)
            {
                _pages.Add([]);
                _y = Top;
                Head();
            }

            var x = Side;
            for (var index = 0; index < cells.Count; index++)
            {
                for (var line = 0; line < cells[index].Count; line++)
                {
                    Draw(cells[index][line], x, _y + 3 + line * LineOf(columns[index].Style), columns[index].Style);
                }

                x += widths[index] + Gap;
            }

            _y += height;
            Rule();
        }

        _y += 6;

        void Head()
        {
            var x = Side;
            for (var index = 0; index < columns.Count; index++)
            {
                Draw(columns[index].Header, x, _y, PaperStyle.Small);
                x += widths[index] + Gap;
            }

            _y += LineOf(PaperStyle.Small) + 2;
            Rule();
        }
    }

    /// <summary>Large words across every page.</summary>
    internal void Watermark(string text)
    {
        Texts.Add(text);
        var ink = Ink(38, isBold: true, new SKColor(200, 60, 60, 110));
        foreach (var page in _pages)
        {
            page.Add(canvas =>
            {
                canvas.Save();
                canvas.RotateDegrees(-52, Width / 2, Height / 2);
                canvas.DrawText(text, (Width - ink.MeasureText(text)) / 2, Height / 2, ink);
                canvas.Restore();
            });
        }
    }

    /// <summary>What stands at the foot of every page, with its number.</summary>
    public void Foot(string text)
    {
        for (var page = 0; page < _pages.Count; page++)
        {
            var number = F("Seite {0} von {1}", "Page {0} of {1}", page + 1, _pages.Count);
            _pages[page].Add(canvas =>
            {
                var paint = _paints[PaperStyle.Small];
                canvas.DrawText(text, Side, Height - 32, paint);
                canvas.DrawText(number, Width - Side - paint.MeasureText(number), Height - 32, paint);
            });
        }
    }

    private void Rule()
    {
        var y = _y;
        _pages[^1].Add(canvas => canvas.DrawLine(Side, y, Width - Side, y, _line));
    }

    private void Draw(string line, float x, float y, PaperStyle style)
    {
        var paint = _paints[style];
        var parts = Parts(line, paint).ToList();
        _pages[^1].Add(canvas =>
        {
            var at = x;
            foreach (var (text, ink) in parts)
            {
                canvas.DrawText(text, at, y + paint.TextSize * 1.05f, ink);
                at += ink.MeasureText(text);
            }
        });
    }

    // ---- Measuring ----------------------------------------------------------------------------------------------------------------------

    private float LineOf(PaperStyle style) => _paints[style].TextSize * 1.4f;

    /// <summary>The text in lines that fit; a word that is too long (a path) is cut where the line ends.</summary>
    private IEnumerable<string> Wrap(string text, PaperStyle style, float width) => Wrap(text, _paints[style], width);

    private float Measure(string text, SKPaint paint) => Parts(text, paint).Sum(part => part.Paint.MeasureText(part.Text));

    private IEnumerable<string> Wrap(string text, SKPaint style, float width)
    {
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var longer = line.Length == 0 ? word : $"{line} {word}";
                if (Measure(longer, style) <= width)
                {
                    line = longer;
                    continue;
                }

                if (line.Length > 0)
                {
                    yield return line;
                }

                line = word;
                while (line.Length > 1 && Measure(line, style) > width)
                {
                    var length = line.Length - 1;
                    while (length > 1 && Measure(line[..length], style) > width)
                    {
                        length--;
                    }

                    length -= length > 1 && char.IsHighSurrogate(line[length - 1]) ? 1 : 0;
                    yield return line[..length];
                    line = line[length..];
                }
            }

            yield return line;
        }
    }

    /// <summary>A text in pieces, each with a font that knows its characters.</summary>
    private IEnumerable<(string Text, SKPaint Paint)> Parts(string text, SKPaint paint)
    {
        if (text.Length == 0)
        {
            yield break;
        }

        var start = 0;
        SKTypeface? current = null;
        for (var at = 0; at < text.Length;)
        {
            var rune = System.Text.Rune.TryGetRuneAt(text, at, out var found) ? found : System.Text.Rune.ReplacementChar;
            var face = paint.Typeface.ContainsGlyph(rune.Value) ? null : Other(rune.Value);
            if (face != current && at > start)
            {
                yield return (text[start..at], With(paint, current));
                start = at;
            }

            current = face;
            at += char.IsHighSurrogate(text[at]) && at + 1 < text.Length ? 2 : 1;
        }

        yield return (text[start..], With(paint, current));
    }

    private SKTypeface? Other(int character)
    {
        if (!_others.TryGetValue(character, out var face))
        {
            face = _others[character] = SKFontManager.Default.MatchCharacter(character);
        }

        return face;
    }

    private SKPaint With(SKPaint paint, SKTypeface? face)
    {
        if (face is null)
        {
            return paint;
        }

        if (_more.Find(other => other.Typeface == face && other.TextSize == paint.TextSize && other.Color == paint.Color) is { } known)
        {
            return known;
        }

        var made = paint.Clone();
        made.Typeface = face;
        _more.Add(made);
        return made;
    }

    // ---- Giving out ---------------------------------------------------------------------------------------------------------------------

    public void Write(Stream stream, string title)
    {
        using var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Title = title, Creator = "ThixShred" });
        foreach (var page in _pages)
        {
            var canvas = document.BeginPage(Width, Height);
            page.ForEach(draw => draw(canvas));
            document.EndPage();
        }

        document.Close();
    }

    /// <summary>A page as a picture for the screen.</summary>
    public Bitmap Picture(int page, float scale)
    {
        var size = new PixelSize((int)Math.Round(Width * scale), (int)Math.Round(Height * scale));
        var picture = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = picture.Lock();
        using var surface = SKSurface.Create(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul), buffer.Address, buffer.RowBytes);
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(scale);
        _pages[page].ForEach(draw => draw(surface.Canvas));
        surface.Canvas.Flush();
        return picture;
    }
}
