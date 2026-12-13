using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>What <see cref="WrappedBuilder"/> is told.</summary>
public sealed class BuildOptions
{
    public int Year { get; set; }

    public string Server { get; set; } = "Jellyfin";

    /// <summary>The time zone the year (and each day) is counted in.</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <summary>A play shorter than this is "started the wrong thing" and is not counted.</summary>
    public int MinPlaySeconds { get; set; } = 120;

    /// <summary>An account under this many hours gets the short "not much this year" card.</summary>
    public int MinHours { get; set; } = 5;

    public int MinPlays { get; set; } = 10;

    public int TopShows { get; set; } = 5;

    public int TopMovies { get; set; } = 5;

    /// <summary>Watched at least this much of a show to count as one of its fans.</summary>
    public int FanMinutes { get; set; } = 30;

    /// <summary>Titles left out of everyone's year, any case.</summary>
    public IReadOnlyCollection<string> ExcludeTitles { get; set; } = Array.Empty<string>();

    /// <summary>The "built" stamp; null = now.</summary>
    public string? Built { get; set; }

    /// <summary>The name an account goes by today, from its Jellyfin id (so a rename is followed).</summary>
    public Func<string, string?>? NameOf { get; set; }

    /// <summary>The name, site and community links to carry in the file, if any.</summary>
    public IReadOnlyDictionary<string, string>? Host { get; set; }
}

/// <summary>What <see cref="WrappedBuilder"/> hands back. Counts only; no names.</summary>
public sealed class BuildResult
{
    public string Json { get; init; } = string.Empty;

    public int Accounts { get; init; }

    public int Full { get; init; }

    public int Read { get; init; }

    public int Kept { get; init; }

    public string Through { get; init; } = string.Empty;
}

/// <summary>
/// Turns a year of plays into the data file the cards read: each account's finished numbers and
/// titles, plus one block that is the same for everybody and names no one. (Added in 1.2.0.0.)
///
/// This is the tool's compute.py, written again so it can run inside Jellyfin. The two are kept
/// the same on purpose, down to which of two equal things comes first and how a half is rounded;
/// the test bench gives both the same plays and checks they give the same file.
///
/// NO MEMBER COUNTS. A rule of this project: never show how many members a server has. The
/// file is sent to members' browsers, so it never holds how many members there are, how many
/// watched a title, or any pair of numbers the total could be worked out from. NoCounts()
/// refuses to hand back a file that breaks this.
/// </summary>
public static class WrappedBuilder
{
    private const long HourMs = 3_600_000;

    // The plugin's own TV recap video is a play like any other. It is not something a member
    // "watched this year", so it never counts.
    private static readonly Regex RecapVideo = new(@"^your kwickwrapped \d{4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static BuildResult Build(IEnumerable<Play> plays, BuildOptions o)
    {
        // ------------------------------------------------------------ reading and cleaning
        var order = new List<string>();
        var byUser = new Dictionary<string, List<P>>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long floor = o.MinPlaySeconds * 1000L;
        var skip = new HashSet<string>(o.ExcludeTitles.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0), StringComparer.Ordinal);
        int read = 0, kept = 0;
        foreach (var r in plays)
        {
            read++;
            if (!string.IsNullOrEmpty(r.Id) && !seen.Add(r.Id))
            {
                continue;
            }

            if (r.Who.Length == 0)
            {
                continue;
            }

            var start = DateTime.SpecifyKind(r.Start, DateTimeKind.Utc);
            var local = TimeZoneInfo.ConvertTimeFromUtc(start, o.Zone);
            if (local.Year != o.Year)
            {
                continue;
            }

            var watched = r.Ms;
            if (r.Runtime > 0)
            {
                watched = Math.Min(watched, (long)(r.Runtime * 1.1));      // a play cannot be longer than the thing
            }

            watched = Math.Min(watched, 8 * HourMs);
            if (watched < floor || string.IsNullOrEmpty(r.Title))
            {
                continue;
            }

            var title = r.Title.Trim();
            if (skip.Contains(title.ToLowerInvariant()) || RecapVideo.IsMatch(title))
            {
                continue;
            }

            kept++;
            if (!byUser.TryGetValue(r.Who, out var list))
            {
                list = new List<P>();
                byUser[r.Who] = list;
                order.Add(r.Who);
            }

            list.Add(new P
            {
                Who = r.Who,
                Name = r.Name,
                Uid = r.UserId,
                Kind = r.Kind,
                Title = title,
                Episode = r.Kind == 'e' ? r.Episode : null,
                Year = r.Year,
                Start = start,
                Day = DateOnly.FromDateTime(local),
                Ms = watched,
                Device = r.DeviceKind ?? Devices.Kind(r.Client, r.Device),
                Img = r.Img,
                Runtime = r.Runtime,
                Season = r.Season,
                Number = r.Number
            });
        }

        // ------------------------------------------------------------ who watched how much of each show and movie
        // (for "you are the #3 fan" and the card everybody gets)
        var showFans = new Dictionary<string, Tally<string>>(StringComparer.Ordinal);
        var showOrder = new List<string>();
        var movieFans = new Dictionary<(string, int?), Tally<string>>();
        var movieOrder = new List<(string, int?)>();
        var imgFor = new Dictionary<(char, string), string>();
        var imgWhen = new Dictionary<(char, string), DateTime>();
        foreach (var who in order)
        {
            foreach (var p in byUser[who])
            {
                if (p.Kind == 'e')
                {
                    if (!showFans.TryGetValue(p.Title, out var fans))
                    {
                        fans = new Tally<string>();
                        showFans[p.Title] = fans;
                        showOrder.Add(p.Title);
                    }

                    fans.Add(who, p.Ms);
                }
                else if (p.Kind == 'm')
                {
                    var key = (p.Title, p.Year);
                    if (!movieFans.TryGetValue(key, out var fans))
                    {
                        fans = new Tally<string>();
                        movieFans[key] = fans;
                        movieOrder.Add(key);
                    }

                    fans.Add(who, p.Ms);
                }

                var pic = (p.Kind, p.Title);
                if (!string.IsNullOrEmpty(p.Img) && (!imgWhen.TryGetValue(pic, out var when) || p.Start > when))
                {
                    imgWhen[pic] = p.Start;
                    imgFor[pic] = p.Img;
                }
            }
        }

        long fanFloor = o.FanMinutes * 60000L;
        var showRank = new Dictionary<string, (Dictionary<string, int> Ranks, int Fans)>(StringComparer.Ordinal);
        foreach (var title in showOrder)
        {
            var real = showFans[title].Items().Where(x => x.Value >= fanFloor).OrderByDescending(x => x.Value).ToList();
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < real.Count; i++)
            {
                ranks[real[i].Key] = i + 1;
            }

            showRank[title] = (ranks, real.Count);
        }

        // ------------------------------------------------------------ totals, and who gets a full Wrapped
        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        var lastDay = new DateOnly(o.Year, 1, 1);
        foreach (var who in order)
        {
            long sum = 0;
            foreach (var p in byUser[who])
            {
                if (p.IsVideo)
                {
                    sum += p.Ms;
                    if (p.Day > lastDay)
                    {
                        lastDay = p.Day;
                    }
                }
            }

            totals[who] = sum;
        }

        var enough = new HashSet<string>(
            order.Where(u => totals[u] >= o.MinHours * HourMs && byUser[u].Count(p => p.IsVideo) >= o.MinPlays),
            StringComparer.Ordinal);
        var ranked = order.Where(enough.Contains).OrderByDescending(u => totals[u]).ToList();
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ranked.Count; i++)
        {
            place[ranked[i]] = i + 1;
        }

        // ------------------------------------------------------------ each account
        var users = new Dictionary<string, string>(StringComparer.Ordinal);
        var userOrder = new List<string>();
        var through = Iso(lastDay);
        foreach (var who in order)
        {
            var plays0 = byUser[who];
            var vids = plays0.Where(p => p.IsVideo).OrderBy(p => p.Start).ToList();
            var uid = plays0[^1].Uid;
            var name = (uid.Length > 0 ? o.NameOf?.Invoke(uid) : null) ?? plays0[^1].Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                // An account that has since been deleted, known only by its id. It still counts
                // towards the totals; nobody can sign in as it.
                name = "former-" + (uid.Length >= 8 ? uid[..8] : uid);
            }

            using var buffer = new MemoryStream();
            using (var w = Writer(buffer))
            {
                w.WriteStartObject();
                w.WriteNumber("v", 1);
                w.WriteNumber("year", o.Year);
                w.WriteString("server", o.Server);
                w.WriteBoolean("enough", enough.Contains(who));
                w.WriteNumber("hours", Hours(totals[who]));
                w.WriteNumber("plays", vids.Count);
                if (uid.Length > 0)
                {
                    w.WriteString("uid", uid);
                }

                if (enough.Contains(who))
                {
                    Full(w, o, who, plays0, vids, through, showRank, imgFor, place[who], ranked.Count);
                }

                w.WriteEndObject();
            }

            var key = name.Trim().ToLowerInvariant();
            if (!users.ContainsKey(key))
            {
                userOrder.Add(key);
            }

            users[key] = Encoding.UTF8.GetString(buffer.ToArray());
        }

        // ------------------------------------------------------------ the card everybody gets
        // Totals for the whole server, titles only. No names, and no member counts.
        var allDays = new Tally<DateOnly>();
        long everyone = 0;
        var everyonePlays = 0;
        foreach (var who in order.Where(enough.Contains))
        {
            everyone += totals[who];
            foreach (var p in byUser[who].Where(p => p.IsVideo))
            {
                everyonePlays++;
                allDays.Add(p.Day, p.Ms);
            }
        }

        var topShow = showOrder.OrderByDescending(t => showRank[t].Fans).ThenByDescending(t => showFans[t].Total).Take(5).ToList();
        var topMovie = movieOrder.OrderByDescending(k => movieFans[k].Items().Count(x => x.Value >= fanFloor)).ThenByDescending(k => movieFans[k].Total).Take(5).ToList();

        using var whole = new MemoryStream();
        using (var w = Writer(whole))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteNumber("year", o.Year);
            w.WriteString("server", o.Server);
            w.WriteString("through", through);
            w.WriteString("built", o.Built ?? DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
            w.WriteStartObject("settings");
            w.WriteNumber("min_play_seconds", o.MinPlaySeconds);
            w.WriteNumber("min_hours", o.MinHours);
            w.WriteNumber("min_plays", o.MinPlays);
            w.WriteEndObject();

            w.WriteStartObject("community");
            w.WriteNumber("hours", Whole((double)everyone / HourMs));
            w.WriteNumber("plays", everyonePlays);
            w.WriteStartArray("top_shows");
            foreach (var t in topShow)
            {
                w.WriteStartObject();
                w.WriteString("title", t);
                w.WriteNumber("hours", Whole((double)showFans[t].Total / HourMs));
                Picture(w, imgFor, 'e', t);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("top_movies");
            foreach (var (t, y) in topMovie)
            {
                w.WriteStartObject();
                w.WriteString("title", t);
                Maybe(w, "year", y);
                Picture(w, imgFor, 'm', t);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            if (allDays.Count > 0)
            {
                var busiest = allDays.First();
                w.WriteStartObject("busiest_day");
                w.WriteString("date", Iso(busiest.Key));
                w.WriteNumber("hours", Whole((double)busiest.Value / HourMs));
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("busiest_day");
            }

            w.WriteEndObject();

            w.WriteStartObject("users");
            foreach (var key in userOrder)
            {
                w.WritePropertyName(key);
                w.WriteRawValue(users[key], true);
            }

            w.WriteEndObject();

            if (o.Host is { Count: > 0 })
            {
                w.WriteStartObject("host");
                foreach (var pair in o.Host)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Value))
                    {
                        w.WriteString(pair.Key, pair.Value.Trim());
                    }
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(whole.ToArray());
        NoCounts(json);
        return new BuildResult { Json = json, Accounts = users.Count, Full = enough.Count, Read = read, Kept = kept, Through = through };
    }

    /// <summary>
    /// Stops a file that would give the number of members away: the words "of", "members" or
    /// "fans" as a name anywhere in the everybody card or an account, a place together with a
    /// percentage, or a place below the top ten.
    /// </summary>
    public static void NoCounts(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("community", out var community))
        {
            Walk(community, "the everybody card");
        }

        foreach (var user in root.GetProperty("users").EnumerateObject())
        {
            Walk(user.Value, "an account");
            var hasRank = user.Value.TryGetProperty("rank", out var rank);
            if (hasRank && user.Value.TryGetProperty("top_pct", out _))
            {
                throw new InvalidDataException("an account holds both a place and a percentage, which gives the total away.");
            }

            if (hasRank && rank.ValueKind == JsonValueKind.Number && rank.GetInt32() > 10)
            {
                throw new InvalidDataException("an account holds a place below the top ten.");
            }
        }

        static void Walk(JsonElement node, string where)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in node.EnumerateObject())
                {
                    if (pair.Name is "of" or "members" or "fans")
                    {
                        throw new InvalidDataException("the file would hold a member count ('" + pair.Name + "' in " + where + ").");
                    }

                    Walk(pair.Value, where);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray())
                {
                    Walk(item, where);
                }
            }
        }
    }

    /// <summary>
    /// A number rounded to so many decimals the way the tool (Python) does it: from the exact
    /// value the computer holds, halves to the even side. .NET's own rounding differs on a few
    /// values, and the two must agree for the bench to compare them.
    /// </summary>
    public static decimal Round(double value, int digits)
    {
        if (value == 0 || double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0m;
        }

        var bits = BitConverter.DoubleToInt64Bits(value);
        var negative = bits < 0;
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
        {
            exponent++;
        }
        else
        {
            mantissa |= 1L << 52;
        }

        exponent -= 1075;                                   // the value is mantissa * 2^exponent, exactly
        var top = new BigInteger(mantissa) * BigInteger.Pow(10, digits);
        BigInteger whole;
        if (exponent >= 0)
        {
            whole = top << exponent;
        }
        else
        {
            var bottom = BigInteger.One << -exponent;
            whole = BigInteger.DivRem(top, bottom, out var rest);
            var half = (rest << 1).CompareTo(bottom);
            if (half > 0 || (half == 0 && !whole.IsEven))
            {
                whole += 1;
            }
        }

        var result = (decimal)whole;
        for (var i = 0; i < digits; i++)
        {
            result /= 10m;
        }

        return negative ? -result : result;
    }

    /// <summary>Where a member stands among one show's fans: 1, 2, 3, "top10" or nothing. Never the size of the crowd.</summary>
    internal static string? FanPlace(int rank, int fans)
    {
        if (rank <= 0)
        {
            return null;
        }

        if (rank == 1 && fans >= 3)
        {
            return "1";
        }

        if (rank <= 3 && fans >= 10)
        {
            return rank.ToString(CultureInfo.InvariantCulture);
        }

        return fans >= 20 && rank <= Math.Ceiling(fans * 0.1) ? "top10" : null;
    }

    private static void Full(
        Utf8JsonWriter w,
        BuildOptions o,
        string who,
        List<P> all,
        List<P> vids,
        string through,
        Dictionary<string, (Dictionary<string, int> Ranks, int Fans)> showRank,
        Dictionary<(char, string), string> imgFor,
        int place,
        int ranked)
    {
        var shows = new Tally<string>();
        var showEps = new Dictionary<string, HashSet<(int?, int?, string?)>>(StringComparer.Ordinal);
        var movies = new Tally<(string, int?)>();
        var movieRuntime = new Dictionary<(string, int?), long>();
        var perDay = new Tally<DateOnly>();
        var dayTitles = new Dictionary<DateOnly, Tally<string>>();
        var dayEps = new Dictionary<(DateOnly, string), int>();
        var months = new long[12];
        var weekdays = new long[7];
        var byHour = new long[24];
        var devices = new Tally<string>();
        foreach (var p in vids)
        {
            var d = p.Day;
            perDay.Add(d, p.Ms);
            if (!dayTitles.TryGetValue(d, out var titles))
            {
                titles = new Tally<string>();
                dayTitles[d] = titles;
            }

            titles.Add(p.Title, p.Ms);
            months[d.Month - 1] += p.Ms;
            weekdays[((int)d.DayOfWeek + 6) % 7] += p.Ms;                 // Monday first
            SpreadOverHours(p.Start, p.Ms, byHour);
            if (p.Device is not null)
            {
                devices.Add(p.Device, p.Ms);
            }

            if (p.Kind == 'e')
            {
                shows.Add(p.Title, p.Ms);
                if (!showEps.TryGetValue(p.Title, out var eps))
                {
                    eps = new HashSet<(int?, int?, string?)>();
                    showEps[p.Title] = eps;
                }

                eps.Add((p.Season, p.Number, p.Episode));
                dayEps[(d, p.Title)] = dayEps.GetValueOrDefault((d, p.Title)) + 1;
            }
            else
            {
                var key = (p.Title, p.Year);
                movies.Add(key, p.Ms);
                movieRuntime[key] = Math.Max(movieRuntime.GetValueOrDefault(key), p.Runtime);
            }
        }

        w.WriteString("through", through);
        w.WriteNumber("days_active", perDay.Count);
        w.WriteStartObject("counts");
        w.WriteNumber("shows", shows.Count);
        w.WriteNumber("movies", movies.Count);
        w.WriteNumber("episodes", showEps.Values.Sum(v => v.Count));
        w.WriteEndObject();

        w.WriteStartArray("top_shows");
        foreach (var (title, ms) in shows.MostCommon(o.TopShows))
        {
            w.WriteStartObject();
            w.WriteString("title", title);
            w.WriteNumber("hours", Hours(ms));
            w.WriteNumber("episodes", showEps[title].Count);
            Picture(w, imgFor, 'e', title);
            if (showRank.TryGetValue(title, out var rank) && rank.Ranks.TryGetValue(who, out var mine) && FanPlace(mine, rank.Fans) is { } fan)
            {
                if (fan == "top10")
                {
                    w.WriteString("fan", fan);
                }
                else
                {
                    w.WriteNumber("fan", int.Parse(fan, CultureInfo.InvariantCulture));
                }
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();

        // "times" = how many full viewings the watched time adds up to. A movie paused and picked
        // up again later is several plays but one viewing.
        w.WriteStartArray("top_movies");
        foreach (var (key, ms) in movies.MostCommon(o.TopMovies))
        {
            var runtime = movieRuntime.GetValueOrDefault(key);
            w.WriteStartObject();
            w.WriteString("title", key.Item1);
            Maybe(w, "year", key.Item2);
            w.WriteNumber("hours", Hours(ms));
            w.WriteNumber("times", runtime > 0 ? Math.Max(1, Whole((double)ms / runtime)) : 1);
            Picture(w, imgFor, 'm', key.Item1);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        var binge = perDay.First();
        var bingeTitle = dayTitles[binge.Key].First();
        w.WriteStartObject("binge");
        w.WriteString("date", Iso(binge.Key));
        w.WriteNumber("hours", Math.Min(Hours(binge.Value), 24.0m));
        w.WriteString("title", bingeTitle.Key);
        w.WriteNumber("title_hours", Math.Min(Hours(bingeTitle.Value), 24.0m));
        w.WriteNumber("episodes", dayEps.GetValueOrDefault((binge.Key, bingeTitle.Key)));
        w.WriteEndObject();

        w.WriteStartArray("months");
        foreach (var m in months)
        {
            w.WriteNumberValue(Hours(m));
        }

        w.WriteEndArray();
        var topMonth = 0;
        for (var i = 1; i < 12; i++)
        {
            if (months[i] > months[topMonth])
            {
                topMonth = i;
            }
        }

        w.WriteNumber("top_month", topMonth + 1);
        w.WriteStartArray("weekdays");
        foreach (var d in weekdays)
        {
            w.WriteNumberValue(Hours(d));
        }

        w.WriteEndArray();
        // The page shifts these to the viewer's own clock.
        w.WriteStartArray("hours_utc");
        foreach (var h in byHour)
        {
            w.WriteNumberValue(Round((double)h / HourMs, 2));
        }

        w.WriteEndArray();

        Streak(w, perDay.Items().Select(x => x.Key));

        var first = vids[0];
        w.WriteStartObject("first");
        w.WriteString("title", first.Title);
        w.WriteString("date", Iso(first.Day));
        w.WriteString("kind", first.Kind == 'e' ? "episode" : "movie");
        w.WriteEndObject();

        var totalDevice = devices.Total > 0 ? devices.Total : 1;
        w.WriteStartArray("devices");
        foreach (var (name, ms) in devices.MostCommon(3))
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteNumber("pct", Whole((double)(ms * 100) / totalDevice));
            w.WriteEndObject();
        }

        w.WriteEndArray();

        // Where a member stands by hours watched, as ONE thing: their place for the ten biggest
        // watchers, a percentage for the rest of the top half, nothing for the lower half. Never
        // both (place / percentage = the total) and never a place far down the list.
        if (place <= 10)
        {
            w.WriteNumber("rank", place);
        }
        else
        {
            var pct = Math.Max(1, (long)Math.Ceiling(place * 100 / (double)ranked));
            if (pct <= 50)
            {
                w.WriteNumber("top_pct", pct);
            }
        }

        var artists = new Tally<string>();
        foreach (var p in all.Where(p => p.Kind == 't'))
        {
            artists.Add(p.Title, p.Ms);
        }

        if (artists.Total >= HourMs)
        {
            w.WriteStartObject("music");
            w.WriteNumber("hours", Hours(artists.Total));
            w.WriteStartArray("top_artists");
            foreach (var (artist, ms) in artists.MostCommon(3))
            {
                w.WriteStartObject();
                w.WriteString("name", artist);
                w.WriteNumber("hours", Hours(ms));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }
    }

    /// <summary>Adds a play's time to the 24 hour-of-day buckets (UTC) it ran through.</summary>
    private static void SpreadOverHours(DateTime start, long ms, long[] buckets)
    {
        var left = ms;
        var t = start.Ticks;
        while (left > 0)
        {
            var next = ((t / TimeSpan.TicksPerHour) + 1) * TimeSpan.TicksPerHour;
            var micros = (next - t) / 10;
            var part = Math.Min(left, (long)((micros / 1e6) * 1000.0));
            buckets[(int)((t / TimeSpan.TicksPerHour) % 24)] += part;
            left -= part;
            t = next;
        }
    }

    private static void Streak(Utf8JsonWriter w, IEnumerable<DateOnly> days)
    {
        int best = 0, run = 0;
        DateOnly? bestEnd = null, previous = null;
        foreach (var d in days.OrderBy(d => d))
        {
            run = previous is not null && d.DayNumber - previous.Value.DayNumber == 1 ? run + 1 : 1;
            if (run > best)
            {
                best = run;
                bestEnd = d;
            }

            previous = d;
        }

        if (best == 0 || bestEnd is null)
        {
            w.WriteNull("streak");
            return;
        }

        w.WriteStartObject("streak");
        w.WriteNumber("days", best);
        w.WriteString("from", Iso(bestEnd.Value.AddDays(-(best - 1))));
        w.WriteString("to", Iso(bestEnd.Value));
        w.WriteEndObject();
    }

    private static Utf8JsonWriter Writer(Stream to)
    {
        return new Utf8JsonWriter(to, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static void Picture(Utf8JsonWriter w, Dictionary<(char, string), string> imgFor, char kind, string title)
    {
        if (imgFor.TryGetValue((kind, title), out var img))
        {
            w.WriteString("img", img);
        }
        else
        {
            w.WriteNull("img");
        }
    }

    private static void Maybe(Utf8JsonWriter w, string name, int? value)
    {
        if (value is null)
        {
            w.WriteNull(name);
        }
        else
        {
            w.WriteNumber(name, value.Value);
        }
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static decimal Hours(long ms) => Round((double)ms / HourMs, 1);

    /// <summary>The nearest whole number, a half going to the even side (as the tool does).</summary>
    private static long Whole(double value) => (long)Math.Round(value, MidpointRounding.ToEven);

    /// <summary>One cleaned play.</summary>
    private sealed class P
    {
        public string Who { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string Uid { get; init; } = string.Empty;

        public char Kind { get; init; }

        public string Title { get; init; } = string.Empty;

        public string? Episode { get; init; }

        public int? Year { get; init; }

        public DateTime Start { get; init; }

        /// <summary>The day it started on, in the time zone the year is counted in.</summary>
        public DateOnly Day { get; init; }

        public long Ms { get; init; }

        public string? Device { get; init; }

        public string? Img { get; init; }

        public long Runtime { get; init; }

        public int? Season { get; init; }

        public int? Number { get; init; }

        public bool IsVideo => Kind is 'e' or 'm';
    }

    /// <summary>
    /// Adds things up by name and remembers the order the names first came in, so that of two
    /// equal amounts the one met first comes first (the same as the tool).
    /// </summary>
    private sealed class Tally<TKey>
        where TKey : notnull
    {
        private readonly List<TKey> _order = new();
        private readonly Dictionary<TKey, long> _sum = new();

        public int Count => _order.Count;

        public long Total { get; private set; }

        public void Add(TKey key, long amount)
        {
            if (_sum.TryGetValue(key, out var now))
            {
                _sum[key] = now + amount;
            }
            else
            {
                _sum[key] = amount;
                _order.Add(key);
            }

            Total += amount;
        }

        public IEnumerable<KeyValuePair<TKey, long>> Items() => _order.Select(k => new KeyValuePair<TKey, long>(k, _sum[k]));

        public IEnumerable<(TKey Key, long Value)> MostCommon(int n) => Items().OrderByDescending(x => x.Value).Take(n).Select(x => (x.Key, x.Value));

        /// <summary>The biggest; of equals, the one met first.</summary>
        public KeyValuePair<TKey, long> First()
        {
            var best = new KeyValuePair<TKey, long>(_order[0], _sum[_order[0]]);
            foreach (var key in _order)
            {
                if (_sum[key] > best.Value)
                {
                    best = new KeyValuePair<TKey, long>(key, _sum[key]);
                }
            }

            return best;
        }
    }
}
