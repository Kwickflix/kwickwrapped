using System.Globalization;
using System.Text;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Where the plays the plugin counts are kept (added in 1.2.0.0): plain text files in Jellyfin's
/// data folder, data/kwickwrapped/plays/, one line per play.
///   plays-2026-12.jsonl   what this plugin wrote down itself, a file per month
///   past-2026.jsonl       plays from before the plugin was installed, brought in once from
///                         somewhere else on this server (see PastPlays)
///   since.txt             the moment this plugin began counting
/// These files hold what each member watched. They never leave the server: members are only ever
/// sent their own finished numbers.
/// </summary>
public sealed class PlayStore
{
    private readonly string _dir;
    private readonly ILogger<PlayStore> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Length, DateTime Stamp, long Lines)> _counted = new(StringComparer.OrdinalIgnoreCase);

    public PlayStore(IApplicationPaths paths, ILogger<PlayStore> log)
    {
        _dir = Path.Combine(paths.DataPath, "kwickwrapped", "plays");
        _log = log;
    }

    /// <summary>
    /// The moment this plugin began counting on this server. Set the first time it is asked for
    /// and never changed, so plays brought in from elsewhere are only used for the time before it.
    /// </summary>
    public DateTime Since()
    {
        lock (_gate)
        {
            var file = Path.Combine(_dir, "since.txt");
            try
            {
                if (File.Exists(file)
                    && DateTime.TryParse(File.ReadAllText(file).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var known))
                {
                    return DateTime.SpecifyKind(known, DateTimeKind.Utc);
                }

                var now = DateTime.UtcNow;
                Directory.CreateDirectory(_dir);
                File.WriteAllText(file, now.ToString("o", CultureInfo.InvariantCulture));
                return now;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "KwickWrapped: the plays folder could not be written to");
                return DateTime.UtcNow;
            }
        }
    }

    /// <summary>Writes one play down.</summary>
    public void Append(Play play)
    {
        var file = Path.Combine(_dir, "plays-" + play.Start.ToUniversalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".jsonl");
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                File.AppendAllText(file, play.ToLine() + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "KwickWrapped: a play could not be written down");
            }
        }
    }

    /// <summary>
    /// Every play this plugin wrote down that could belong to <paramref name="year"/>: the year's
    /// own months plus the month either side, because the year is counted in local time.
    /// </summary>
    public List<Play> Read(int year)
    {
        var plays = new List<Play>();
        var months = new List<string> { (year - 1) + "-12" };
        for (var m = 1; m <= 12; m++)
        {
            months.Add(year + "-" + m.ToString("00", CultureInfo.InvariantCulture));
        }

        months.Add((year + 1) + "-01");
        foreach (var month in months)
        {
            ReadInto(Path.Combine(_dir, "plays-" + month + ".jsonl"), plays);
        }

        return plays;
    }

    /// <summary>The plays brought in from before the plugin was installed, for one year.</summary>
    public List<Play> ReadPast(int year)
    {
        var plays = new List<Play>();
        ReadInto(Path.Combine(_dir, "past-" + year + ".jsonl"), plays);
        return plays;
    }

    /// <summary>Where a year's brought-in plays came from, how many and when; null when none have been brought in.</summary>
    public (string Source, int Plays, string When, string Note)? Past(int year)
    {
        var file = Path.Combine(_dir, "past-" + year + ".json");
        lock (_gate)
        {
            try
            {
                if (!File.Exists(file))
                {
                    return null;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                var o = doc.RootElement;
                return (o.GetProperty("source").GetString() ?? string.Empty, o.GetProperty("plays").GetInt32(),
                    o.GetProperty("when").GetString() ?? string.Empty, o.TryGetProperty("note", out var n) ? n.GetString() ?? string.Empty : string.Empty);
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Replaces a year's brought-in plays (they are swapped as a whole, never added to).</summary>
    public void SavePast(int year, string source, string note, IReadOnlyCollection<Play> plays)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_dir);
            var file = Path.Combine(_dir, "past-" + year + ".jsonl");
            var temp = file + ".new";
            using (var w = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                foreach (var play in plays)
                {
                    w.Write(play.ToLine());
                    w.Write('\n');
                }
            }

            File.Move(temp, file, true);
            File.WriteAllText(
                Path.Combine(_dir, "past-" + year + ".json"),
                JsonSerializer.Serialize(new { source, plays = plays.Count, when = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), note }),
                new UTF8Encoding(false));
        }
    }

    /// <summary>How many plays this plugin has written down for a year's months (a quick line count).</summary>
    public long Counted(int year)
    {
        long lines = 0;
        lock (_gate)
        {
            try
            {
                if (!Directory.Exists(_dir))
                {
                    return 0;
                }

                foreach (var file in Directory.EnumerateFiles(_dir, "plays-" + year + "-*.jsonl"))
                {
                    var info = new FileInfo(file);
                    if (!_counted.TryGetValue(file, out var known) || known.Length != info.Length || known.Stamp != info.LastWriteTimeUtc)
                    {
                        long n = 0;
                        foreach (var line in File.ReadLines(file))
                        {
                            if (line.Length > 0)
                            {
                                n++;
                            }
                        }

                        known = (info.Length, info.LastWriteTimeUtc, n);
                        _counted[file] = known;
                    }

                    lines += known.Lines;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogDebug(ex, "KwickWrapped: the plays could not be counted");
            }
        }

        return lines;
    }

    /// <summary>How much room each year's play records take: how many files and how many bytes.</summary>
    public Dictionary<int, (int Files, long Bytes)> Sizes()
    {
        var sizes = new Dictionary<int, (int Files, long Bytes)>();
        lock (_gate)
        {
            try
            {
                if (!Directory.Exists(_dir))
                {
                    return sizes;
                }

                foreach (var file in new DirectoryInfo(_dir).EnumerateFiles())
                {
                    if (YearOfFile(file.Name) is { } year)
                    {
                        sizes.TryGetValue(year, out var had);
                        sizes[year] = (had.Files + 1, had.Bytes + file.Length);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogDebug(ex, "KwickWrapped: the play records could not be sized");
            }
        }

        return sizes;
    }

    /// <summary>
    /// Deletes a year's play records: the months written down here and what was brought in from
    /// before the plugin was installed. Where the server's clock runs ahead of world time, the
    /// first hours of the NEXT year sit in this year's December file, so those lines are kept.
    /// </summary>
    public void Clear(int year, TimeZoneInfo zone)
    {
        lock (_gate)
        {
            try
            {
                if (!Directory.Exists(_dir))
                {
                    return;
                }

                foreach (var file in new DirectoryInfo(_dir).EnumerateFiles())
                {
                    if (YearOfFile(file.Name) != year)
                    {
                        continue;
                    }

                    if (file.Name == "plays-" + year + "-12.jsonl")
                    {
                        var keep = new List<string>();
                        foreach (var line in File.ReadLines(file.FullName, Encoding.UTF8))
                        {
                            if (Play.FromLine(line) is { } play && TimeZoneInfo.ConvertTimeFromUtc(play.Start.ToUniversalTime(), zone).Year > year)
                            {
                                keep.Add(line);
                            }
                        }

                        if (keep.Count > 0)
                        {
                            File.WriteAllLines(file.FullName, keep, new UTF8Encoding(false));
                            continue;
                        }
                    }

                    file.Delete();
                }

                _counted.Clear();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "KwickWrapped: a year's play records could not be removed");
            }
        }
    }

    /// <summary>The year a file in the plays folder belongs to: plays-YYYY-MM.jsonl, past-YYYY.jsonl, past-YYYY.json. Null for anything else.</summary>
    private static int? YearOfFile(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(?:plays-(\d{4})-\d{2}\.jsonl|past-(\d{4})\.jsonl?)$");
        if (!m.Success)
        {
            return null;
        }

        return int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, CultureInfo.InvariantCulture);
    }

    private void ReadInto(string file, List<Play> plays)
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(file))
                {
                    return;
                }

                foreach (var line in File.ReadLines(file, Encoding.UTF8))
                {
                    if (Play.FromLine(line) is { } play)
                    {
                        plays.Add(play);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "KwickWrapped: a plays file could not be read");
            }
        }
    }
}
