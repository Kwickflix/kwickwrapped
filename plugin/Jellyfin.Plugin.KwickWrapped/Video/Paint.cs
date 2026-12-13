using System.Globalization;
using System.Reflection;
using System.Text;
using SkiaSharp;

namespace Jellyfin.Plugin.KwickWrapped.Video;

/// <summary>Which of the three weights a piece of text is drawn in.</summary>
public enum Face
{
    /// <summary>The heaviest: headlines and big numbers.</summary>
    Black,

    /// <summary>Bold: labels and titles.</summary>
    Bold,

    /// <summary>Medium: sentences.</summary>
    Semi
}

/// <summary>
/// The look of the TV recap video, the same as the tool's make_video.py: a 1920x1080 page, the
/// KwickWrapped colours, and nothing outside the safe box (TVs cut the edges off).
/// </summary>
public static class Look
{
    public const int W = 1920;
    public const int H = 1080;
    public const int Fps = 30;
    public const float Left = 96;
    public const float Right = 1824;

    /// <summary>Seconds a change of slide takes.</summary>
    public const double TSlide = 0.6;

    /// <summary>Seconds the second half of a slide takes to fade in.</summary>
    public const double TBeat = 0.4;

    /// <summary>Seconds the change from the opening banner takes.</summary>
    public const double TOpen = 0.7;

    public static readonly SKColor Bg = new(18, 17, 19);
    public static readonly SKColor Bg2 = new(26, 24, 25);
    public static readonly SKColor Line = new(59, 57, 61);
    public static readonly SKColor Blue = new(8, 105, 252);
    public static readonly SKColor Yellow = new(254, 198, 28);
    public static readonly SKColor Text = new(251, 251, 251);
    public static readonly SKColor Soft = new(216, 213, 220);
    public static readonly SKColor Muted = new(165, 162, 170);
    public static readonly SKColor Heart = new(240, 62, 92);

    public static readonly string[] Months =
    {
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"
    };

    /// <summary>Monday first, as the data file counts weekdays.</summary>
    public static readonly string[] Days = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };
}

/// <summary>
/// The fonts the slides are drawn in. Roboto (Apache License 2.0) travels inside the plugin, so
/// the videos look the same on every server whatever fonts it has installed. Letters Roboto does
/// not have (Chinese, Japanese, Korean, emoji) are drawn in whatever font the server has for them.
/// </summary>
public sealed class Fonts : IDisposable
{
    private readonly SKTypeface[] _faces = new SKTypeface[3];
    private readonly Dictionary<(IntPtr Face, int Size), SKFont> _fonts = new();
    private readonly Dictionary<int, SKTypeface?> _others = new();

    public Fonts()
    {
        _faces[(int)Face.Black] = Load("kww.font.black");
        _faces[(int)Face.Bold] = Load("kww.font.bold");
        _faces[(int)Face.Semi] = Load("kww.font.medium");
    }

    /// <summary>One piece of a line of text: letters that one font can draw.</summary>
    public readonly record struct Run(string Text, SKFont Font, float Width);

    /// <summary>The font for a weight at a size (TV pixels), for measuring heights.</summary>
    public SKFont For(Face face, float size) => Sized(_faces[(int)face], size);

    /// <summary>The text cut into pieces by the font that can draw each letter.</summary>
    public List<Run> Runs(string text, Face face, float size)
    {
        var runs = new List<Run>(1);
        var main = _faces[(int)face];
        if (main.ContainsGlyphs(text))
        {
            var font = Sized(main, size);
            runs.Add(new Run(text, font, font.MeasureText(text)));
            return runs;
        }

        var piece = new StringBuilder();
        SKTypeface? current = null;
        foreach (var rune in text.EnumerateRunes())
        {
            var use = main.ContainsGlyph(rune.Value) ? main : Other(rune.Value) ?? main;
            if (current is not null && use.Handle != current.Handle)
            {
                Close(runs, piece, current, size);
            }

            current = use;
            piece.Append(rune.ToString());
        }

        if (current is not null)
        {
            Close(runs, piece, current, size);
        }

        return runs;
    }

    /// <summary>How wide the text is at a size, in TV pixels.</summary>
    public float Width(string text, Face face, float size)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        float total = 0;
        foreach (var run in Runs(text, face, size))
        {
            total += run.Width;
        }

        return total;
    }

    public void Dispose()
    {
        foreach (var font in _fonts.Values)
        {
            font.Dispose();
        }

        _fonts.Clear();
        foreach (var face in _faces)
        {
            face?.Dispose();
        }

        foreach (var other in _others.Values)
        {
            other?.Dispose();
        }

        _others.Clear();
    }

    private static SKTypeface Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        SKTypeface? face = null;
        if (stream is not null)
        {
            // Copied first: the typeface keeps reading from its data for as long as it lives.
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            using var data = SKData.CreateCopy(copy.ToArray());
            face = SKTypeface.FromData(data);
        }

        return face ?? SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;
    }

    private void Close(List<Run> runs, StringBuilder piece, SKTypeface face, float size)
    {
        var text = piece.ToString();
        piece.Clear();
        var font = Sized(face, size);
        runs.Add(new Run(text, font, font.MeasureText(text)));
    }

    private SKFont Sized(SKTypeface face, float size)
    {
        // Quarter-pixel steps: plenty fine, and it keeps the number of fonts held small.
        var key = (face.Handle, Math.Max(4, (int)MathF.Round(size * 4)));
        if (!_fonts.TryGetValue(key, out var font))
        {
            font = new SKFont(face, key.Item2 / 4f)
            {
                Edging = SKFontEdging.Antialias,
                Subpixel = true,
                Hinting = SKFontHinting.None,
                LinearMetrics = true
            };
            _fonts[key] = font;
        }

        return font;
    }

    private SKTypeface? Other(int letter)
    {
        // One lookup per block of 256 letters is enough: a font that has one usually has its neighbours.
        var block = letter >> 8;
        if (!_others.TryGetValue(block, out var found))
        {
            try
            {
                found = SKFontManager.Default.MatchCharacter(null, SKFontStyle.Bold, null, letter);
            }
            catch (Exception)
            {
                found = null;
            }

            _others[block] = found;
        }

        return found is not null && found.ContainsGlyph(letter) ? found : null;
    }
}

/// <summary>
/// One 1920x1080 page. The drawing calls mirror the Canvas in the tool's make_video.py, so a
/// slide written there reads the same here.
/// </summary>
public sealed class Canvas : IDisposable
{
    private readonly SKSurface _surface;
    private readonly SKCanvas _c;
    private readonly Fonts _fonts;

    public Canvas(Fonts fonts)
    {
        _fonts = fonts;
        _surface = SKSurface.Create(new SKImageInfo(Look.W, Look.H, SKColorType.Rgba8888, SKAlphaType.Opaque))
            ?? throw new InvalidOperationException("This server could not make a picture to draw on.");
        _c = _surface.Canvas;
        _c.Clear(Look.Bg);
    }

    public Fonts Fonts => _fonts;

    /// <summary>
    /// Text. The anchor is two letters: where x is (l left, m middle, r right) and where y is
    /// (s the line the letters sit on, m the middle of the letters).
    /// </summary>
    public void Text(float x, float y, string? s, Face face, float size, SKColor fill, string anchor = "ls", (float Dx, float Dy, SKColor Colour)? shadow = null, (float Width, SKColor Colour)? stroke = null)
    {
        if (string.IsNullOrEmpty(s))
        {
            return;
        }

        var runs = _fonts.Runs(s, face, size);
        float width = 0;
        foreach (var run in runs)
        {
            width += run.Width;
        }

        var left = anchor[0] switch
        {
            'r' => x - width,
            'm' => x - (width / 2),
            _ => x
        };
        var line = y;
        if (anchor.Length > 1 && anchor[1] == 'm')
        {
            var m = _fonts.For(face, size).Metrics;
            line = y - ((m.Ascent + m.Descent) / 2);
        }

        if (shadow is { } sh)
        {
            Draw(runs, left + sh.Dx, line + sh.Dy, sh.Colour, 0);
        }

        if (stroke is { } st)
        {
            Draw(runs, left, line, st.Colour, st.Width);
        }

        Draw(runs, left, line, fill, 0);
    }

    /// <summary>A filled box, an outlined one (the outline sits inside the box), or both.</summary>
    public void Rect(float x0, float y0, float x1, float y1, SKColor? fill = null, SKColor? outline = null, float width = 2)
    {
        if (fill is { } f)
        {
            using var paint = new SKPaint { Color = f, IsAntialias = true, Style = SKPaintStyle.Fill };
            _c.DrawRect(new SKRect(x0, y0, x1, y1), paint);
        }

        if (outline is { } o && width > 0)
        {
            using var paint = new SKPaint { Color = o, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };
            var half = width / 2;
            _c.DrawRect(new SKRect(x0 + half, y0 + half, x1 - half, y1 - half), paint);
        }
    }

    /// <summary>A box in the cards' look: a hard shadow down and to the right, a 2px border.</summary>
    public void Panel(float x0, float y0, float x1, float y1, SKColor? fill = null, SKColor? border = null, SKColor? shadow = null, float off = 8, float width = 2, bool noShadow = false)
    {
        if (!noShadow)
        {
            Rect(x0 + off, y0 + off, x1 + off, y1 + off, fill: shadow ?? Look.Blue);
        }

        Rect(x0, y0, x1, y1, fill: fill ?? Look.Bg2, outline: border ?? Look.Yellow, width: width);
    }

    /// <summary>The two rewind chevrons from the banner.</summary>
    public void Mark(float x, float y, float h, float fade = 1f)
    {
        var k = h / 24f;
        var shapes = new[]
        {
            (Points: new[] { (14f, 3.5f), (5f, 12f), (14f, 20.5f) }, Colour: Look.Blue),
            (Points: new[] { (28f, 3.5f), (19f, 12f), (28f, 20.5f) }, Colour: Look.Yellow)
        };
        foreach (var (points, colour) in shapes)
        {
            using var paint = new SKPaint
            {
                Color = Blend(Look.Bg, colour, fade),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1f, 5.5f * k),
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round
            };
            using var path = new SKPath();
            path.MoveTo(x + (points[0].Item1 * k), y + (points[0].Item2 * k));
            path.LineTo(x + (points[1].Item1 * k), y + (points[1].Item2 * k));
            path.LineTo(x + (points[2].Item1 * k), y + (points[2].Item2 * k));
            _c.DrawPath(path, paint);
        }
    }

    public void Heart(float cx, float cy, float size, SKColor? fill = null, SKColor? shadow = null, float off = 0)
    {
        using var path = new SKPath();
        for (var i = 0; i < 200; i++)
        {
            var t = 2 * Math.PI * i / 200;
            var hx = 16 * Math.Pow(Math.Sin(t), 3);
            var hy = (13 * Math.Cos(t)) - (5 * Math.Cos(2 * t)) - (2 * Math.Cos(3 * t)) - Math.Cos(4 * t);
            var px = (float)(hx / 32.0 * size);
            var py = (float)(-hy / 32.0 * size);
            if (i == 0)
            {
                path.MoveTo(px, py);
            }
            else
            {
                path.LineTo(px, py);
            }
        }

        path.Close();
        if (shadow is { } s)
        {
            using var paint = new SKPaint { Color = s, IsAntialias = true, Style = SKPaintStyle.Fill };
            _c.Save();
            _c.Translate(cx + off, cy + off);
            _c.DrawPath(path, paint);
            _c.Restore();
        }

        using var top = new SKPaint { Color = fill ?? Look.Heart, IsAntialias = true, Style = SKPaintStyle.Fill };
        _c.Save();
        _c.Translate(cx, cy);
        _c.DrawPath(path, top);
        _c.Restore();
    }

    /// <summary>A poster, cut to fit, with the hard shadow. No picture: a letter tile.</summary>
    public void Picture(SKImage? img, float x, float y, float w, float h, string? title, float off = 10, SKColor? border = null)
    {
        if (off > 0)
        {
            Rect(x + off, y + off, x + w + off, y + h + off, fill: Look.Blue);
        }

        if (img is null || img.Width < 1 || img.Height < 1)
        {
            Rect(x, y, x + w, y + h, fill: Look.Bg2);
            var first = (title ?? string.Empty).Trim();
            var letter = "?";
            foreach (var rune in first.EnumerateRunes())
            {
                letter = rune.ToString().ToUpperInvariant();
                break;
            }

            Text(x + (w / 2), y + (h / 2), letter, Face.Black, h * 0.42f, Look.Yellow, "mm");
        }
        else
        {
            var scale = Math.Max(w / img.Width, h / img.Height);
            var sw = w / scale;
            var sh = h / scale;
            var source = new SKRect((img.Width - sw) / 2, (img.Height - sh) / 2, (img.Width + sw) / 2, (img.Height + sh) / 2);
            using var paint = new SKPaint { IsAntialias = true };
            _c.DrawImage(img, source, new SKRect(x, y, x + w, y + h), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }

        Rect(x, y, x + w, y + h, outline: border ?? Look.Text, width: 2);
    }

    /// <summary>A whole picture stretched over the page (the opening banner).</summary>
    public void Cover(SKImage img)
    {
        var scale = Math.Max((float)Look.W / img.Width, (float)Look.H / img.Height);
        var sw = Look.W / scale;
        var sh = Look.H / scale;
        var source = new SKRect((img.Width - sw) / 2, (img.Height - sh) / 2, (img.Width + sw) / 2, (img.Height + sh) / 2);
        using var paint = new SKPaint { IsAntialias = true };
        _c.DrawImage(img, source, new SKRect(0, 0, Look.W, Look.H), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
    }

    /// <summary>
    /// A QR code on a white tile. The squares are drawn on whole pixels with hard edges, so a
    /// phone's camera reads it easily off a TV.
    /// </summary>
    public void Code(float x0, float y0, float side, bool[,] grid)
    {
        const float Pad = 26;
        Panel(x0, y0, x0 + side, y0 + side, fill: Look.Text, border: Look.Text, shadow: Look.Blue, off: 10);
        var n = grid.GetLength(0);
        var cell = (side - (2 * Pad)) / n;
        using var paint = new SKPaint { Color = Look.Bg, IsAntialias = false, Style = SKPaintStyle.Fill };
        for (var r = 0; r < n; r++)
        {
            for (var k = 0; k < n; k++)
            {
                if (grid[r, k])
                {
                    _c.DrawRect(
                        new SKRect(
                            MathF.Round(x0 + Pad + (k * cell)),
                            MathF.Round(y0 + Pad + (r * cell)),
                            MathF.Round(x0 + Pad + ((k + 1) * cell)),
                            MathF.Round(y0 + Pad + ((r + 1) * cell))),
                        paint);
                }
            }
        }
    }

    /// <summary>Save the page as a PNG (what ffmpeg is handed).</summary>
    public void SavePng(string path)
    {
        using var image = _surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    /// <summary>Save the page as a JPEG (the tile's picture).</summary>
    public void SaveJpeg(string path, int quality = 90)
    {
        using var image = _surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    public void Dispose()
    {
        _surface.Dispose();
    }

    private static SKColor Blend(SKColor from, SKColor to, float amount)
    {
        return new SKColor(
            (byte)(from.Red + ((to.Red - from.Red) * amount)),
            (byte)(from.Green + ((to.Green - from.Green) * amount)),
            (byte)(from.Blue + ((to.Blue - from.Blue) * amount)));
    }

    private void Draw(List<Fonts.Run> runs, float x, float y, SKColor colour, float strokeWidth)
    {
        using var paint = new SKPaint { Color = colour, IsAntialias = true };
        if (strokeWidth > 0)
        {
            // Half of a stroke lies outside the letters, so twice the width asked for.
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = strokeWidth * 2;
            paint.StrokeJoin = SKStrokeJoin.Round;
        }

        foreach (var run in runs)
        {
            _c.DrawText(run.Text, x, y, SKTextAlign.Left, run.Font, paint);
            x += run.Width;
        }
    }
}

/// <summary>The wording and the line-fitting rules, the same as the cards and the tool use.</summary>
public static class Words
{
    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

    /// <summary>Rounds the way JavaScript's Math.round does (halves go up).</summary>
    public static long JsRound(double x) => (long)Math.Floor(x + 0.5);

    public static string Whole(double n) => JsRound(n).ToString("N0", Plain);

    /// <summary>One decimal place, dropped when it is zero: 19 not 19.0, 14.4 stays 14.4.</summary>
    public static string OnePlace(double x) => (JsRound(x * 10) / 10.0).ToString("0.#", Plain);

    public static string Hrs(double h) => h >= 100 ? Whole(h) : OnePlace(h);

    /// <summary>The big number with one decimal place: 14.4, 5.0, and no decimals from 100 up.</summary>
    public static string Counted(double v)
    {
        var r = JsRound(v * 10) / 10.0;
        return v >= 100 ? r.ToString("0", Plain) : r.ToString("0.0", Plain);
    }

    public static string Plural(double n, string one, string many) => Whole(n) + " " + (JsRound(n) == 1 && n == 1 ? one : many);

    /// <summary>"December 5", or "Saturday, December 5". Empty when the date cannot be read.</summary>
    public static string Day(string? iso, bool longer = false)
    {
        if (!DateOnly.TryParseExact(iso ?? string.Empty, "yyyy-MM-dd", Plain, DateTimeStyles.None, out var d))
        {
            return string.Empty;
        }

        var brief = Look.Months[d.Month - 1] + " " + d.Day.ToString(Plain);
        return longer ? Look.Days[((int)d.DayOfWeek + 6) % 7] + ", " + brief : brief;
    }

    public static string Clock(int h) => (h % 12 == 0 ? 12 : h % 12).ToString(Plain) + " " + (h < 12 ? "AM" : "PM");

    /// <summary>An address as it is printed under the QR code: no https://, no slash on the end.</summary>
    public static string Shown(string? address)
    {
        var s = (address ?? string.Empty).Trim();
        foreach (var start in new[] { "https://", "http://" })
        {
            if (s.StartsWith(start, StringComparison.OrdinalIgnoreCase))
            {
                s = s[start.Length..];
                break;
            }
        }

        return s.TrimEnd('/');
    }

    /// <summary>The text, shortened with "..." on the end until it fits.</summary>
    public static string Clip(Fonts fonts, string text, Face face, float size, float maxW)
    {
        if (fonts.Width(text, face, size) <= maxW)
        {
            return text;
        }

        while (text.Length > 1 && fonts.Width(text + "…", face, size) > maxW)
        {
            var cut = text.Length - 1;
            if (cut > 0 && char.IsLowSurrogate(text[cut]) && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }

            text = text[..cut].TrimEnd();
        }

        return text + "…";
    }

    /// <summary>Lines that fit. "Cut" says words had to be dropped.</summary>
    public static (List<string> Lines, bool Cut) Wrap(Fonts fonts, string text, Face face, float size, float maxW, int maxLines)
    {
        var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = string.Empty;
        for (var i = 0; i < words.Length; i++)
        {
            var trial = (cur + " " + words[i]).Trim();
            if (cur.Length > 0 && fonts.Width(trial, face, size) > maxW)
            {
                lines.Add(cur);
                cur = words[i];
                if (lines.Count == maxLines)
                {
                    lines[^1] = Clip(fonts, lines[^1] + " " + string.Join(' ', words[i..]), face, size, maxW);
                    return (lines, true);
                }
            }
            else
            {
                cur = trial;
            }
        }

        if (cur.Length > 0)
        {
            lines.Add(cur);
        }

        var cut = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (fonts.Width(lines[i], face, size) > maxW)
            {
                lines[i] = Clip(fonts, lines[i], face, size, maxW);
                cut = true;
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(string.Empty);
        }

        return (lines, cut);
    }

    /// <summary>The biggest of the sizes at which the text fits in the lines allowed; else the smallest, cut.</summary>
    public static (float Size, List<string> Lines) Fit(Fonts fonts, string text, Face face, float[] sizes, float maxW, int maxLines)
    {
        foreach (var size in sizes)
        {
            var (lines, cut) = Wrap(fonts, text, face, size, maxW, maxLines);
            if (!cut)
            {
                return (size, lines);
            }
        }

        return (sizes[^1], Wrap(fonts, text, face, sizes[^1], maxW, maxLines).Lines);
    }
}
