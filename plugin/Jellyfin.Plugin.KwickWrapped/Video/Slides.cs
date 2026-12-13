using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace Jellyfin.Plugin.KwickWrapped.Video;

/// <summary>Everything a slide needs to know: whose year, the whole server's year, the name on it.</summary>
public sealed class SlideContext
{
    /// <summary>The year the video is for.</summary>
    public int Year { get; init; }

    /// <summary>One member's part of the data file, or null for the video shown to everybody else.</summary>
    public JsonElement? Me { get; init; }

    /// <summary>The whole server's part of the data file ("community").</summary>
    public JsonElement? Community { get; init; }

    /// <summary>The last day the numbers cover ("2026-12-11").</summary>
    public string Through { get; init; } = string.Empty;

    /// <summary>What the slides call the service.</summary>
    public string Brand { get; init; } = "Jellyfin";

    /// <summary>The address on the last slide's badge, or none.</summary>
    public string Site { get; init; } = string.Empty;

    /// <summary>The address behind the QR code (the page with the cards), or none.</summary>
    public string Page { get; init; } = string.Empty;

    /// <summary>Whole hours ahead of world time, for the "when you watch" slide.</summary>
    public int Shift { get; init; }

    /// <summary>Finds a poster by the address the data file gives it; null means a letter tile.</summary>
    public Func<string?, SKImage?> Poster { get; init; } = _ => null;

    /// <summary>How many slides the video has (the progress line under every slide).</summary>
    public int Total { get; set; } = 1;
}

/// <summary>One slide: its name, the faint word behind it, who draws it, and how long each half shows.</summary>
public sealed record Slide(string Id, string Word, Action<SlideContext, Canvas, bool> Draw, double[] Beats);

/// <summary>
/// The slides of the TV recap video, the same ones in the same order and under the same rules
/// as the tool's make_video.py (which follows the cards):
///   * never a member total, a per-title member count, or two numbers a total could be worked
///     out from;
///   * a member sees a place (the ten biggest watchers) OR a percentage (the rest of the top
///     half), never both, and the lower half get no rank slide;
///   * a quiet year gets the short version.
/// </summary>
public static class Slides
{
    private const float L = Look.Left;
    private const float R = Look.Right;
    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------ reading the data file
    public static JsonElement? Obj(JsonElement? parent, string name)
    {
        return parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
    }

    public static List<JsonElement> Arr(JsonElement? parent, string name)
    {
        var list = new List<JsonElement>();
        if (parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                list.Add(item);
            }
        }

        return list;
    }

    public static double Num(JsonElement? parent, string name)
    {
        return parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;
    }

    public static string Str(JsonElement? parent, string name)
    {
        if (parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v))
        {
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? string.Empty,
                JsonValueKind.Number => v.GetRawText(),
                _ => string.Empty
            };
        }

        return string.Empty;
    }

    public static bool Yes(JsonElement? parent, string name)
    {
        return parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }

    private static double Value(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) ? d : 0;

    /// <summary>A place among the ten biggest watchers, or a percentage for the rest of the top half; never both.</summary>
    public static (int Rank, int Pct) Standing(JsonElement? me)
    {
        var rank = (int)Num(me, "rank");
        rank = rank is > 0 and <= 10 ? rank : 0;
        var pct = (int)Num(me, "top_pct");
        pct = rank == 0 && pct is > 0 and <= 50 ? pct : 0;
        return (rank, pct);
    }

    // ------------------------------------------------------------ pieces the slides share
    private static float Rich(Canvas c, float x, float y, string text, float size, float maxW, float lineH, bool tailHeart = false, int maxLines = 4)
    {
        // A sentence with **bold** parts, wrapped. y is the first line's baseline. Returns the last baseline.
        var fonts = c.Fonts;
        var toks = new List<(string Word, bool Bold, bool Gap)>();
        var pending = false;
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            var words = parts[i].Split(' ');
            for (var j = 0; j < words.Length; j++)
            {
                if (j > 0)
                {
                    pending = true;
                }

                if (words[j].Length > 0)
                {
                    toks.Add((words[j], i % 2 == 1, pending));
                    pending = false;
                }
            }
        }

        var space = fonts.Width(" ", Face.Semi, size);
        var lines = new List<List<(string Word, bool Bold, float Lead, float W)>>();
        var cur = new List<(string Word, bool Bold, float Lead, float W)>();
        float curW = 0;
        foreach (var (word, bold, gap) in toks)
        {
            var w = fonts.Width(word, bold ? Face.Bold : Face.Semi, size);
            var lead = gap && cur.Count > 0 ? space : 0f;
            if (cur.Count > 0 && gap && curW + lead + w > maxW && lines.Count < maxLines - 1)
            {
                lines.Add(cur);
                cur = new List<(string, bool, float, float)>();
                curW = 0;
                lead = 0;
            }

            cur.Add((word, bold, lead, w));
            curW += lead + w;
        }

        if (cur.Count > 0)
        {
            lines.Add(cur);
        }

        var endX = x;
        for (var n = 0; n < lines.Count; n++)
        {
            var px = x;
            foreach (var (word, bold, lead, w) in lines[n])
            {
                px += lead;
                c.Text(px, y + (n * lineH), word, bold ? Face.Bold : Face.Semi, size, bold ? Look.Yellow : Look.Soft);
                px += w;
            }

            endX = px;
        }

        var last = y + (Math.Max(0, lines.Count - 1) * lineH);
        if (tailHeart)
        {
            c.Heart(endX + (size * 0.62f), last - (size * 0.30f), size * 0.92f);
        }

        return last;
    }

    private static void Kicker(Canvas c, string text, float y = 210, float x = L)
    {
        c.Rect(x, y - 34, x + 10, y + 4, fill: Look.Blue);
        c.Text(x + 28, y, text, Face.Bold, 44, Look.Yellow);
    }

    private static float BigNumber(Canvas c, float x, float baseline, string s, float size, float maxW)
    {
        while (size > 110 && c.Fonts.Width(s, Face.Black, size) > maxW)
        {
            size -= 10;
        }

        var off = Math.Max(5f, size * 0.03f);
        c.Text(x, baseline, s, Face.Black, size, Look.Yellow, shadow: (off, off, Look.Blue));
        return size;
    }

    /// <summary>
    /// A big headline that holds the server's name, which can be any length. A name that nearly
    /// fits is shrunk a little and stays on one line. A longer one goes onto two lines, as big as
    /// will fit; only a name too long even for that is cut. Returns how far down the rest of the
    /// slide has to move to make room for a second line.
    /// </summary>
    private static float NameLine(Canvas c, float baseline, string text, SKColor fill, float size, float maxW, float shadow = 7, float floor = 0.5f, float room = 60, bool draw = true)
    {
        var fonts = c.Fonts;
        var one = size;
        while (one > size * floor && fonts.Width(text, Face.Black, one) > maxW)
        {
            one -= 4;
        }

        if (fonts.Width(text, Face.Black, one) <= maxW)
        {
            if (draw)
            {
                c.Text(L - 6, baseline, text, Face.Black, one, fill, shadow: (shadow, shadow, Look.Blue));
            }

            return 0;
        }

        float Drop(float s) => (s * 1.08f) - ((size - s) * 0.72f);
        var sizes = new List<float>();
        foreach (var f in new[] { 0.74f, 0.68f, 0.62f, 0.56f, 0.5f, 0.44f, 0.38f })
        {
            var s = MathF.Round(size * f);
            if (Drop(s) <= room)
            {
                sizes.Add(s);
            }
        }

        if (sizes.Count == 0)
        {
            sizes.Add(MathF.Round(size * 0.38f));
        }

        var (two, lines) = Words.Fit(fonts, text, Face.Black, sizes.ToArray(), maxW, 2);
        var first = baseline - ((size - two) * 0.72f);
        var off = Math.Max(4f, MathF.Round(shadow * two / size));
        if (draw)
        {
            for (var n = 0; n < lines.Count; n++)
            {
                c.Text(L - 6, first + (n * two * 1.08f), lines[n], Face.Black, two, fill, shadow: (off, off, Look.Blue));
            }
        }

        return lines.Count > 1 ? Math.Max(0f, MathF.Round(Drop(two))) : 0;
    }

    /// <summary>An outlined label (never filled with the accent colour).</summary>
    private static float Badge(Canvas c, float x, float y, string text, float size = 40)
    {
        var w = c.Fonts.Width(text, Face.Bold, size) + 56;
        var h = size * 1.9f;
        c.Panel(x, y, x + w, y + h, fill: Look.Bg, border: Look.Yellow, shadow: Look.Blue, off: 6);
        c.Text(x + (w / 2), y + (h / 2) - (size * 0.04f), text, Face.Bold, size, Look.Text, "mm");
        return w;
    }

    /// <summary>A fresh page with the things every slide has: faint word, the mark, the progress line.</summary>
    public static Canvas Page(SlideContext ctx, Fonts fonts, int idx, string word)
    {
        var c = new Canvas(fonts);
        if (!string.IsNullOrEmpty(word))
        {
            float size = 380;
            while (size > 140 && fonts.Width(word, Face.Black, size) > 1180)
            {
                size -= 10;
            }

            c.Text(1876, 992, word, Face.Black, size, new SKColor(21, 20, 23), "rs", stroke: (2, new SKColor(42, 40, 46)));
        }

        c.Mark(L, 56, 36);
        var lx = L + (36f * 33 / 24) + 16;
        c.Text(lx, 86, "KwickWrapped", Face.Bold, 30, Look.Text);
        c.Text(lx + fonts.Width("KwickWrapped ", Face.Bold, 30), 86, ctx.Year.ToString(Plain), Face.Bold, 30, Look.Yellow);
        var n = Math.Max(1, ctx.Total);
        const float Gap = 8;
        var seg = (R - L - (Gap * (n - 1))) / n;
        for (var i = 0; i < n; i++)
        {
            var x0 = L + (i * (seg + Gap));
            c.Rect(x0, 1002, x0 + seg, 1008, fill: i <= idx ? Look.Yellow : new SKColor(52, 50, 56));
        }

        return c;
    }

    // ------------------------------------------------------------ a member's own slides
    private static void Intro(SlideContext ctx, Canvas c, bool full)
    {
        c.Mark(1120, 250, 580, 0.22f);
        Kicker(c, "KwickWrapped", 330);
        c.Text(L - 6, 500, "Your " + ctx.Year.ToString(Plain), Face.Black, 160, Look.Text, shadow: (7, 7, Look.Blue));
        var down = NameLine(c, 660, "On " + ctx.Brand, Look.Yellow, 160, R - L, 7);
        var last = Rich(c, L, 770 + down, "Every show, every movie, every late night. Here is your year in review.", 46, 1100, 62);
        var through = Str(ctx.Me, "through");
        if (through.Length == 0)
        {
            through = ctx.Through;
        }

        if (through.Length > 0 && string.CompareOrdinal(through, ctx.Year.ToString(Plain) + "-12-31") < 0)
        {
            c.Text(L, last + 84, "Covers January 1 to " + Words.Day(through) + ".", Face.Semi, 36, Look.Muted);
        }
    }

    private static void Quiet(SlideContext ctx, Canvas c, bool full)
    {
        var hours = Num(ctx.Me, "hours");
        Kicker(c, "A Quiet Year");
        BigNumber(c, L - 8, 530, Words.Counted(hours), 340, 900);
        c.Text(L, 644, hours == 1 ? "Hour Watched" : "Hours Watched", Face.Black, 70, Look.Text);
        if (full)
        {
            Rich(c, L, 754, "Not much on the screen this year, so there is not enough to build your full Wrapped. Watch a little more and next year's is yours.", 46, 1300, 62);
        }
    }

    private static void Hours(SlideContext ctx, Canvas c, bool full)
    {
        var me = ctx.Me;
        var counts = Obj(me, "counts");
        var hours = Num(me, "hours");
        Kicker(c, "Time Watched");
        BigNumber(c, L - 8, 530, Words.Whole(hours), 340, 880);
        c.Text(L, 644, "Hours Watched", Face.Black, 70, Look.Text);     // low enough to clear a comma in the number
        if (!full)
        {
            return;
        }

        var days = hours / 24;
        Rich(c, L, 754, days >= 2 ? "That is **" + Words.OnePlace(days) + " days** of non-stop watching." : "Every minute of it on " + ctx.Brand + ".", 48, 860, 64);
        var tiles = new[]
        {
            (Words.Whole(Num(me, "plays")), "Plays"),
            (Words.Whole(Num(me, "days_active")), "Days Watched"),
            (Words.Whole(Num(counts, "shows") + Num(counts, "movies")), "Titles")
        };
        for (var i = 0; i < tiles.Length; i++)
        {
            var (value, label) = tiles[i];
            float y0 = 215 + (i * 232);
            c.Panel(1040, y0, 1812, y0 + 190);
            float size = 104;
            while (size > 60 && c.Fonts.Width(value, Face.Black, size) > 380)
            {
                size -= 6;
            }

            c.Text(1086, y0 + 132, value, Face.Black, size, Look.Yellow);
            c.Text(1766, y0 + 122, label, Face.Bold, 44, Look.Soft, "rs");
        }
    }

    /// <summary>Up to five posters side by side: place number, title, two short lines.</summary>
    private static void PosterRow(SlideContext ctx, Canvas c, List<(string Title, string? Img, string Line1, string Line2)> items)
    {
        var n = items.Count;
        if (n == 0)
        {
            return;
        }

        const float Pw = 300, Ph = 450, Gap = 51, Y = 332;
        var x = L + ((R - L - ((n * Pw) + ((n - 1) * Gap))) / 2);
        for (var i = 0; i < n; i++)
        {
            var (title, img, line1, line2) = items[i];
            var x0 = x + (i * (Pw + Gap));
            using (var picture = ctx.Poster(img))
            {
                c.Picture(picture, x0, Y, Pw, Ph, title);
            }

            c.Rect(x0 - 4, Y - 14 + 6, x0 + 60 + 2, Y + 50 + 6, fill: Look.Blue);
            c.Rect(x0 - 10, Y - 14, x0 + 56, Y + 50, fill: Look.Yellow, outline: Look.Bg, width: 2);
            c.Text(x0 + 23, Y + 17, (i + 1).ToString(Plain), Face.Black, 44, Look.Bg, "mm");
            var (size, lines) = Words.Fit(c.Fonts, title, Face.Bold, new float[] { 34, 30, 27 }, Pw, 2);
            var by = Y + Ph + 54;
            foreach (var ln in lines)
            {
                c.Text(x0, by, ln, Face.Bold, size, Look.Text);
                by += 42;
            }

            c.Text(x0, by + 2, line1, Face.Bold, 29, Look.Yellow);
            if (line2.Length > 0)
            {
                c.Text(x0, by + 40, line2, Face.Semi, 29, Look.Muted);
            }
        }
    }

    private static void Shows(SlideContext ctx, Canvas c, bool full)
    {
        var shows = Arr(ctx.Me, "top_shows").Take(5).ToList();
        Kicker(c, "Top Shows", 190);
        c.Text(L, 282, "Your Top " + (shows.Count > 1 ? shows.Count.ToString(Plain) + " Shows" : "Show"), Face.Black, 80, Look.Text);
        PosterRow(ctx, c, shows.Select(s => (Str(s, "title"), (string?)Str(s, "img"), Words.Hrs(Num(s, "hours")) + " Hours", Words.Plural(Num(s, "episodes"), "Episode", "Episodes"))).ToList());
    }

    private static void Show1(SlideContext ctx, Canvas c, bool full)
    {
        var s1 = Arr(ctx.Me, "top_shows")[0];
        var title = Str(s1, "title");
        using (var picture = ctx.Poster(Str(s1, "img")))
        {
            c.Picture(picture, 150, 196, 440, 660, title, 14);
        }

        const float X = 700;
        var maxW = R - 700;
        var (size, lines) = Words.Fit(c.Fonts, title, Face.Black, new float[] { 124, 108, 92, 80, 68 }, maxW, 3);
        float top = 300 + ((3 - lines.Count) * 48);
        Kicker(c, "Your #1 Show", top, X);
        var by = top + 40 + (size * 0.86f);
        foreach (var ln in lines)
        {
            var off = Math.Max(4f, size * 0.045f);
            c.Text(X - 4, by, ln, Face.Black, size, Look.Text, shadow: (off, off, Look.Blue));
            by += size * 1.12f;
        }

        if (!full)
        {
            return;
        }

        by = by - (size * 1.12f) + 96;
        by = Rich(c, X, by, "**" + Words.Hrs(Num(s1, "hours")) + " hours** across " + Words.Plural(Num(s1, "episodes"), "episode", "episodes") + ".", 50, maxW, 66);
        string? label = null;
        if (s1.TryGetProperty("fan", out var fan))
        {
            if (fan.ValueKind == JsonValueKind.Number && fan.TryGetInt32(out var place) && place is 1 or 2 or 3)
            {
                label = "You Are Its #" + place.ToString(Plain) + " Fan";
            }
            else if (fan.ValueKind == JsonValueKind.String && fan.GetString() == "top10")
            {
                label = "Top 10% Of Its Fans";
            }
        }

        if (label is not null)
        {
            Badge(c, X, by + 48, label, 42);
        }
    }

    private static void Movies(SlideContext ctx, Canvas c, bool full)
    {
        var movies = Arr(ctx.Me, "top_movies").Take(5).ToList();
        Kicker(c, "Top Movies", 190);
        c.Text(L, 282, "Your Top " + (movies.Count > 1 ? movies.Count.ToString(Plain) + " Movies" : "Movie"), Face.Black, 80, Look.Text);
        var rows = new List<(string, string?, string, string)>();
        foreach (var m in movies)
        {
            var year = (int)Num(m, "year");
            var title = Str(m, "title") + (year > 0 ? " (" + year.ToString(Plain) + ")" : string.Empty);
            var times = (int)Num(m, "times");
            var hours = Words.Hrs(Num(m, "hours")) + " Hours";
            rows.Add((title, Str(m, "img"), times > 1 ? "Watched " + times.ToString(Plain) + " Times" : hours, times > 1 ? hours : string.Empty));
        }

        PosterRow(ctx, c, rows);
    }

    private static void Binge(SlideContext ctx, Canvas c, bool full)
    {
        var b = Obj(ctx.Me, "binge");
        Kicker(c, "Biggest Binge");
        BigNumber(c, L - 8, 510, Words.Counted(Num(b, "hours")), 310, 900);
        c.Text(L, 604, "Hours In One Day", Face.Black, 70, Look.Text);
        if (!full)
        {
            return;
        }

        c.Text(L, 730, Words.Day(Str(b, "date"), true), Face.Black, 76, Look.Yellow);
        var title = Words.Clip(c.Fonts, Str(b, "title"), Face.Bold, 48, 900);
        var eps = (int)Num(b, "episodes");
        Rich(c, L, 820, eps > 1 ? "Mostly **" + title + "**, " + eps.ToString(Plain) + " episodes of it." : "Mostly **" + title + "**.", 48, 1500, 64);
    }

    private static void BarChart(Canvas c, IReadOnlyList<double> values, IReadOnlyList<string> labels, int top, float barW, float yTop = 388, float yBase = 800, float labelSize = 36)
    {
        var n = values.Count;
        if (n < 2)
        {
            return;
        }

        var peak = Math.Max(values.Max(), 0.0001);
        var gap = (R - L - (n * barW)) / (n - 1);
        c.Rect(L, yBase, R, yBase + 3, fill: Look.Line);
        for (var i = 0; i < n; i++)
        {
            var x0 = L + (i * (barW + gap));
            var h = Math.Max(8f, (yBase - yTop) * (float)(values[i] / peak));
            c.Rect(x0, yBase - h, x0 + barW, yBase, fill: i == top ? Look.Yellow : Look.Blue);
            if (labels[i].Length > 0)
            {
                var half = c.Fonts.Width(labels[i], Face.Bold, labelSize) / 2;
                var mid = Math.Min(Math.Max(x0 + (barW / 2), L + half), R - half);
                c.Text(mid, yBase + 58, labels[i], Face.Bold, labelSize, i == top ? Look.Yellow : Look.Muted, "ms");
            }
        }
    }

    private static void MonthsSlide(SlideContext ctx, Canvas c, bool full)
    {
        var me = ctx.Me;
        var months = Arr(me, "months").Select(Value).ToList();
        var top = Math.Clamp((int)Num(me, "top_month") - 1, 0, 11);
        if (Num(me, "top_month") < 1)
        {
            top = 0;
        }

        Kicker(c, "Your Year", 190);
        var (size, lines) = Words.Fit(c.Fonts, Look.Months[top] + " Was Your Biggest Month", Face.Black, new float[] { 84, 76, 68 }, R - L, 1);
        c.Text(L, 288, lines[0], Face.Black, size, Look.Text);
        if (!full || months.Count < 12)
        {
            return;
        }

        BarChart(c, months, Look.Months.Select(m => m[..1]).ToList(), top, 96);
        Rich(c, L, 950, "**" + Words.Hrs(months[top]) + " hours** watched that month.", 48, 1600, 64);
    }

    private static void ClockSlide(SlideContext ctx, Canvas c, bool full)
    {
        var me = ctx.Me;
        var utc = Arr(me, "hours_utc").Select(Value).ToList();
        while (utc.Count < 24)
        {
            utc.Add(0);
        }

        var local = new double[24];
        for (var h = 0; h < 24; h++)
        {
            local[h] = utc[(((h - ctx.Shift) % 24) + 24) % 24];
        }

        var peak = Array.IndexOf(local, local.Max());
        double Six(int start)
        {
            double sum = 0;
            for (var i = 0; i < 6; i++)
            {
                sum += local[(start + i) % 24];
            }

            return sum;
        }

        var kinds = new[] { ("Night Owl", Six(22)), ("Early Bird", Six(4)), ("Daytime Watcher", Six(10)), ("Prime Time Regular", Six(16)) }
            .OrderByDescending(k => k.Item2).ToList();
        var wd = Arr(me, "weekdays").Select(Value).ToList();
        var best = wd.Count > 0 ? wd.IndexOf(wd.Max()) : -1;
        Kicker(c, "When You Watch", 190);
        c.Text(L, 288, "You Are A " + kinds[0].Item1, Face.Black, 84, Look.Text);
        if (!full)
        {
            return;
        }

        var labels = Enumerable.Range(0, 24).Select(i => i switch { 0 => "12AM", 6 => "6AM", 12 => "12PM", 18 => "6PM", _ => string.Empty }).ToList();
        BarChart(c, local, labels, peak, 52, labelSize: 32);
        Rich(c, L, 950, "Your peak hour is **" + Words.Clock(peak) + "**" + (best is >= 0 and < 7 ? ", and **" + Look.Days[best] + "** is your biggest day." : "."), 48, 1700, 64);
    }

    private static void Devices(SlideContext ctx, Canvas c, bool full)
    {
        var dev = Arr(ctx.Me, "devices").Take(5).ToList();
        Kicker(c, "Where You Watch");
        var (size, lines) = Words.Fit(c.Fonts, "Mostly On " + Str(dev[0], "name"), Face.Black, new float[] { 96, 84, 72, 60, 50 }, R - L, 1);
        c.Text(L, 312, lines[0], Face.Black, size, Look.Text);
        var pitch = Math.Min(190f, (960f - 380f) / dev.Count);
        float nameSize = pitch >= 150 ? 50 : 40;
        for (var i = 0; i < dev.Count; i++)
        {
            var y0 = 380 + (i * pitch);
            var pct = Num(dev[i], "pct");
            c.Text(L, y0 + nameSize, Words.Clip(c.Fonts, Str(dev[i], "name"), Face.Bold, nameSize, 1300), Face.Bold, nameSize, Look.Text);
            c.Text(R, y0 + nameSize, Words.JsRound(pct) == pct ? ((long)pct).ToString(Plain) + "%" : pct.ToString("0.#", Plain) + "%", Face.Black, nameSize, Look.Yellow, "rs");
            var ty = y0 + nameSize + 22;
            float th = pitch >= 150 ? 40 : 28;
            c.Rect(L + 6, ty + 6, R + 6, ty + th + 6, fill: new SKColor(12, 11, 13));
            c.Rect(L, ty, R, ty + th, fill: Look.Bg2, outline: Look.Line, width: 2);
            c.Rect(L, ty, L + ((R - L) * (float)Math.Max(2, Math.Min(100, pct)) / 100f), ty + th, fill: i == 0 ? Look.Yellow : Look.Blue);
        }
    }

    private static void Streak(SlideContext ctx, Canvas c, bool full)
    {
        var st = Obj(ctx.Me, "streak");
        Kicker(c, "Longest Streak");
        BigNumber(c, L - 8, 530, Words.Whole(Num(st, "days")), 340, 900);
        c.Text(L, 644, "Days In A Row", Face.Black, 70, Look.Text);
        if (full)
        {
            Rich(c, L, 754, "From **" + Words.Day(Str(st, "from")) + "** to **" + Words.Day(Str(st, "to")) + "** you did not miss a day.", 48, 1500, 64);
        }
    }

    private static void Rank(SlideContext ctx, Canvas c, bool full)
    {
        var (rank, pct) = Standing(ctx.Me);
        Kicker(c, "Among Members");
        if (rank > 0)
        {
            BigNumber(c, L - 8, 520, "#" + rank.ToString(Plain), 320, 900);
            c.Text(L, 622, "By Hours Watched", Face.Black, 70, Look.Text);
            if (full)
            {
                Rich(c, L, 732, rank == 1 ? "**Nobody** watched more than you in " + ctx.Year.ToString(Plain) + "." : "One of the **ten biggest watchers** of " + ctx.Year.ToString(Plain) + ".", 48, 1500, 64);
            }
        }
        else
        {
            BigNumber(c, L - 8, 480, "Top " + pct.ToString(Plain) + "%", 240, 1500);
            c.Text(L, 640, "Of All Members", Face.Black, 70, Look.Text);
            if (full)
            {
                Rich(c, L, 750, "You watched more than **" + (100 - pct).ToString(Plain) + "%** of members this year.", 48, 1500, 64);
            }
        }
    }

    private static void All(SlideContext ctx, Canvas c, bool full)
    {
        var com = ctx.Community;
        var rows = new List<(JsonElement Item, string Label)>();
        var shows = Arr(com, "top_shows");
        var movies = Arr(com, "top_movies");
        if (shows.Count > 0 && shows[0].ValueKind == JsonValueKind.Object)
        {
            rows.Add((shows[0], "Most-Watched Show"));
        }

        if (movies.Count > 0 && movies[0].ValueKind == JsonValueKind.Object)
        {
            rows.Add((movies[0], "Most-Watched Movie"));
        }

        Kicker(c, "All Of Us");
        BigNumber(c, L - 6, 470, Words.Whole(Num(com, "hours")), 230, rows.Count > 0 ? 880 : 1600);
        c.Text(L, 584, "Hours Watched Together", Face.Black, 62, Look.Text);
        if (!full)
        {
            return;
        }

        Rich(c, L, 686, "Everyone's **" + ctx.Year.ToString(Plain) + "**, added up.", 48, 860, 64);
        for (var i = 0; i < rows.Count; i++)
        {
            var (item, label) = rows[i];
            float y0 = 200 + (i * 340);
            var title = Str(item, "title");
            c.Panel(1040, y0, 1812, y0 + 290, border: Look.Line, off: 8);
            using (var picture = ctx.Poster(Str(item, "img")))
            {
                c.Picture(picture, 1068, y0 + 28, 156, 234, title, 0, Look.Line);
            }

            var (size, lines) = Words.Fit(c.Fonts, title, Face.Bold, new float[] { 50, 44, 38 }, 520, 3);
            c.Text(1258, y0 + 70, label, Face.Bold, 32, Look.Yellow);
            var by = y0 + 70 + 24 + size;
            foreach (var ln in lines)
            {
                c.Text(1258, by, ln, Face.Bold, size, Look.Text);
                by += size * 1.2f;
            }
        }
    }

    /// <summary>The QR code to the page with the cards, with two lines under it; the mark when there is no page.</summary>
    private static void CodeOrMark(SlideContext ctx, Canvas c, string line1, string line2)
    {
        const float Side = 330, Qx = 1392;
        var mid = Qx + (Side / 2);
        var grid = ctx.Page.Length > 0 ? Qr.Make(ctx.Page) : null;
        if (grid is not null)
        {
            // The TV has no Save Picture button: send them to the page with the cards, on their phone.
            c.Code(Qx, 300, Side, grid);
            c.Text(mid, 708, line1, Face.Bold, 36, Look.Text, "ms");
            c.Text(mid, 754, line2, Face.Bold, 36, Look.Text, "ms");
            var (size, lines) = Words.Fit(c.Fonts, Words.Shown(ctx.Page), Face.Bold, new float[] { 32, 28, 24, 20 }, 500, 1);
            c.Text(mid, 812, lines[0], Face.Bold, size, Look.Yellow, "ms");
        }
        else
        {
            c.Mark(Qx + 10, 330, 270, 0.55f);
        }

        c.Text(mid, 912, "See you in " + (ctx.Year + 1).ToString(Plain) + ".", Face.Semi, 40, Look.Soft, "ms");
    }

    /// <summary>Does this video carry a QR code? (No page, or one too long for a code, means the mark instead.)</summary>
    public static bool HasCode(SlideContext ctx) => ctx.Page.Length > 0 && Qr.Make(ctx.Page) is not null;

    private static void End(SlideContext ctx, Canvas c, bool full)
    {
        var me = ctx.Me;
        var (rank, pct) = Standing(me);
        Kicker(c, "Your " + ctx.Year.ToString(Plain));
        c.Text(L - 6, 340, "That's A Wrap", Face.Black, 128, Look.Text, shadow: (6, 6, Look.Blue));
        var tiles = new List<(string Value, string Label, bool Wordy)> { (Words.Hrs(Num(me, "hours")), "Hours", false) };
        var stood = rank > 0 || pct > 0;
        var streak = Obj(me, "streak");
        var streakDays = Words.Whole(Num(streak, "days"));
        if (rank > 0)
        {
            tiles.Add(("#" + rank.ToString(Plain), "Among Members", false));
        }
        else if (pct > 0)
        {
            tiles.Add(("Top " + pct.ToString(Plain) + "%", "Of Members", false));
        }
        else if (streak is not null)
        {
            tiles.Add((streakDays, "Day Streak", false));
        }

        var shows = Arr(me, "top_shows");
        var movies = Arr(me, "top_movies");
        if (shows.Count > 0)
        {
            tiles.Add((Str(shows[0], "title"), "Top Show", true));
        }

        if (movies.Count > 0)
        {
            tiles.Add((Str(movies[0], "title"), "Top Movie", true));
        }

        var binge = Obj(me, "binge");
        if (binge is not null)
        {
            tiles.Add((Words.Hrs(Num(binge, "hours")) + "h", "Biggest Binge", false));
        }

        if (streak is not null && stood && tiles.Count < 6)
        {
            tiles.Add((streakDays, "Day Streak", false));
        }

        const float Tw = 540, Th = 158, Gx = 36, Gy = 30;
        for (var i = 0; i < Math.Min(6, tiles.Count); i++)
        {
            var (value, label, wordy) = tiles[i];
            var x0 = L + ((i % 2) * (Tw + Gx));
            var y0 = 410 + ((i / 2) * (Th + Gy));
            c.Panel(x0, y0, x0 + Tw, y0 + Th, off: 7);
            if (wordy)
            {
                var (size, lines) = Words.Fit(c.Fonts, value, Face.Bold, new float[] { 46, 40, 34 }, Tw - 60, 1);
                c.Text(x0 + 30, y0 + 76, lines[0], Face.Bold, size, Look.Text);
            }
            else
            {
                c.Text(x0 + 30, y0 + 84, value, Face.Black, 70, Look.Yellow);
            }

            c.Text(x0 + 30, y0 + 128, label, Face.Semi, 30, Look.Muted);
        }

        CodeOrMark(ctx, c, "See It Again And Save", "Your Picture On Your Phone");
    }

    private static void EndQuiet(SlideContext ctx, Canvas c, bool full)
    {
        c.Mark(1120, 250, 580, 0.22f);
        Kicker(c, "Your " + ctx.Year.ToString(Plain), 380);
        c.Text(L - 6, 550, "See You In " + (ctx.Year + 1).ToString(Plain), Face.Black, 132, Look.Text, shadow: (6, 6, Look.Blue));
        Rich(c, L, 670, "Thanks for being part of " + ctx.Brand + ".", 50, 1300, 66);
    }

    private static void ShareSlide(SlideContext ctx, Canvas c, bool full)
    {
        // The headline stops short of the heart on the right, however long the name is. A name
        // that needs a second line pushes the rest down; the whole block is lifted by half of
        // that, so it stays in the middle and the site badge keeps clear of the bottom.
        var words = "Share " + ctx.Brand;
        var down = NameLine(c, 410, words, Look.Text, 136, 1160, 6, 0.7f, 70, false);
        var up = MathF.Floor(down / 2);
        Kicker(c, "One Last Thing", 250 - up);
        NameLine(c, 410 - up, words, Look.Text, 136, 1160, 6, 0.7f, 70);
        c.Text(L - 6, 556 + down - up, "With A Friend", Face.Black, 136, Look.Yellow, shadow: (6, 6, Look.Blue));
        Rich(c, L, 668 + down - up, "Know someone who would love it? Send them our way. Members telling their friends is **what keeps our servers alive**", 46, 1080, 62, true);
        if (ctx.Site.Length > 0)
        {
            Badge(c, L, 836 + down - up, Words.Clip(c.Fonts, ctx.Site, Face.Bold, 44, 1000), 44);
        }

        c.Heart(1520, 500, 420, shadow: Look.Blue, off: 14);
    }

    // ------------------------------------------------------------ the video for everybody else
    private static void IntroAll(SlideContext ctx, Canvas c, bool full)
    {
        c.Mark(1120, 250, 580, 0.22f);
        Kicker(c, "KwickWrapped", 330);
        c.Text(L - 6, 500, ctx.Year.ToString(Plain), Face.Black, 160, Look.Text, shadow: (7, 7, Look.Blue));
        var down = NameLine(c, 660, "On " + ctx.Brand, Look.Yellow, 160, R - L, 7);
        var last = Rich(c, L, 770 + down, "Every show, every movie, every late night. Here is the year we all had.", 46, 1100, 62);
        if (ctx.Through.Length > 0 && string.CompareOrdinal(ctx.Through, ctx.Year.ToString(Plain) + "-12-31") < 0)
        {
            c.Text(L, last + 84, "Covers January 1 to " + Words.Day(ctx.Through) + ".", Face.Semi, 36, Look.Muted);
        }
    }

    private static void AllShows(SlideContext ctx, Canvas c, bool full)
    {
        var shows = Arr(ctx.Community, "top_shows").Take(5).ToList();
        Kicker(c, "All Of Us", 190);
        c.Text(L, 282, "Our Top " + (shows.Count > 1 ? shows.Count.ToString(Plain) + " Shows" : "Show"), Face.Black, 80, Look.Text);
        // Titles only: the order is "watched by the most of us", which the hours would seem to argue with.
        PosterRow(ctx, c, shows.Select(s => (Str(s, "title"), (string?)Str(s, "img"), string.Empty, string.Empty)).ToList());
    }

    private static void AllMovies(SlideContext ctx, Canvas c, bool full)
    {
        var movies = Arr(ctx.Community, "top_movies").Take(5).ToList();
        Kicker(c, "All Of Us", 190);
        c.Text(L, 282, "Our Top " + (movies.Count > 1 ? movies.Count.ToString(Plain) + " Movies" : "Movie"), Face.Black, 80, Look.Text);
        PosterRow(ctx, c, movies.Select(m => (Str(m, "title"), (string?)Str(m, "img"), Num(m, "year") > 0 ? ((int)Num(m, "year")).ToString(Plain) : string.Empty, string.Empty)).ToList());
    }

    private static void AllDay(SlideContext ctx, Canvas c, bool full)
    {
        var b = Obj(ctx.Community, "busiest_day");
        Kicker(c, "Our Biggest Day");
        BigNumber(c, L - 8, 500, Words.Whole(Num(b, "hours")), 310, 1500);
        c.Text(L, 630, "Hours In One Day", Face.Black, 70, Look.Text);      // low enough to clear a comma in the number
        if (full)
        {
            c.Text(L, 752, Words.Day(Str(b, "date"), true), Face.Black, 76, Look.Yellow);
            Rich(c, L, 840, "The day we watched the most, all of us together.", 48, 1500, 64);
        }
    }

    private static void EndAll(SlideContext ctx, Canvas c, bool full)
    {
        Kicker(c, ctx.Year.ToString(Plain) + " On " + Words.Clip(c.Fonts, ctx.Brand, Face.Bold, 44, 900), 300);
        c.Text(L - 6, 470, "Your Own Year", Face.Black, 128, Look.Text, shadow: (6, 6, Look.Blue));
        c.Text(L - 6, 610, "Is Waiting", Face.Black, 128, Look.Yellow, shadow: (6, 6, Look.Blue));
        if (HasCode(ctx))
        {
            Rich(c, L, 720, "Your hours, your top shows and movies, your biggest binge. Point your phone's camera at the code to see **your own year**.", 46, 1100, 62);
        }
        else
        {
            Rich(c, L, 720, "Your hours, your top shows and movies, your biggest binge. Open " + ctx.Brand + " in a web browser to see **your own year**.", 46, 1100, 62);
        }

        CodeOrMark(ctx, c, "See Your Own Year", "On Your Phone");
    }

    // ------------------------------------------------------------ which slides, in which order
    /// <summary>The slides of the video for everybody else: totals and titles only, nobody's own numbers.</summary>
    public static List<Slide> PlanAll(SlideContext ctx)
    {
        var com = ctx.Community;
        var slides = new List<Slide> { new("intro", string.Empty, IntroAll, new[] { 6.0 }) };
        if (Num(com, "hours") > 0)
        {
            slides.Add(new Slide("all", "US", All, new[] { 1.4, 6.0 }));
        }

        if (Arr(com, "top_shows").Count > 0)
        {
            slides.Add(new Slide("shows", string.Empty, AllShows, new[] { 7.5 }));
        }

        if (Arr(com, "top_movies").Count > 0)
        {
            slides.Add(new Slide("movies", string.Empty, AllMovies, new[] { 7.5 }));
        }

        if (Num(Obj(com, "busiest_day"), "hours") > 0)
        {
            slides.Add(new Slide("day", "DAY", AllDay, new[] { 1.4, 5.4 }));
        }

        slides.Add(new Slide("end", string.Empty, EndAll, new[] { 9.0 }));
        slides.Add(new Slide("share", "SHARE", ShareSlide, new[] { 8.0 }));
        return slides;
    }

    /// <summary>
    /// The slides for this member, in the cards' order. The faint word is left off where a chart,
    /// posters or a QR code already fill the page.
    /// </summary>
    public static List<Slide> Plan(SlideContext ctx)
    {
        var me = ctx.Me;
        var com = ctx.Community;
        var slides = new List<Slide> { new("intro", string.Empty, Intro, new[] { 6.0 }) };
        var enough = Yes(me, "enough");
        if (!enough)
        {
            slides.Add(new Slide("quiet", "QUIET", Quiet, new[] { 1.5, 7.5 }));
        }
        else
        {
            slides.Add(new Slide("hours", "HOURS", Hours, new[] { 1.5, 6.0 }));
            if (Arr(me, "top_shows").Count > 0)
            {
                slides.Add(new Slide("shows", string.Empty, Shows, new[] { 7.5 }));
                slides.Add(new Slide("show1", "#1", Show1, new[] { 1.4, 5.6 }));
            }

            if (Arr(me, "top_movies").Count > 0)
            {
                slides.Add(new Slide("movies", string.Empty, Movies, new[] { 7.5 }));
            }

            if (Obj(me, "binge") is not null)
            {
                slides.Add(new Slide("binge", "BINGE", Binge, new[] { 1.4, 5.4 }));
            }

            if (Arr(me, "months").Count > 0)
            {
                slides.Add(new Slide("months", string.Empty, MonthsSlide, new[] { 1.4, 5.6 }));
            }

            if (Arr(me, "hours_utc").Count > 0)
            {
                slides.Add(new Slide("clock", string.Empty, ClockSlide, new[] { 1.4, 5.8 }));
            }

            if (Arr(me, "devices").Count > 0)
            {
                slides.Add(new Slide("devices", string.Empty, Devices, new[] { 6.0 }));
            }

            if (Num(Obj(me, "streak"), "days") >= 3)
            {
                slides.Add(new Slide("streak", "STREAK", Streak, new[] { 1.4, 5.0 }));
            }

            var (rank, pct) = Standing(me);
            if (rank > 0 || pct > 0)
            {
                slides.Add(new Slide("rank", "RANK", Rank, new[] { 1.4, 5.0 }));
            }
        }

        if (Num(com, "hours") > 0)
        {
            slides.Add(new Slide("all", "US", All, new[] { 1.4, 6.0 }));
        }

        slides.Add(enough ? new Slide("end", string.Empty, End, new[] { 8.5 }) : new Slide("end", string.Empty, EndQuiet, new[] { 6.0 }));
        slides.Add(new Slide("share", "SHARE", ShareSlide, new[] { 8.0 }));
        return slides;
    }
}
