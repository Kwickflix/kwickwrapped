using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Counts who has looked at their Wrapped inside Jellyfin:
/// that the cards were opened and how often, the furthest card reached, whether they got to the
/// wrap-up, and whether they saved or shared the picture. Never anything a member watched.
/// Kept as one small file per year in Jellyfin's data folder (data/kwickwrapped/stats-YEAR.json),
/// and handed to a companion site, on request and with the Stats Key, so its page can show it.
/// </summary>
public sealed class StatsStore : IDisposable
{
    /// <summary>The most one account may report in an hour; anything past it is dropped.</summary>
    public const int MaxPerHour = 300;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _dir;
    private readonly ILogger<StatsStore> _log;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Dictionary<string, (DateTime Start, int Count)> _bursts = new(StringComparer.Ordinal);
    private Dictionary<string, Account> _accounts = new(StringComparer.Ordinal);
    private int _year;
    private bool _dirty;

    public StatsStore(IApplicationPaths paths, ILogger<StatsStore> log)
    {
        _dir = Path.Combine(paths.DataPath, "kwickwrapped");
        _log = log;
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Count one thing a member did. <paramref name="place"/> is "web" (the cards) or "tv" (the TV
    /// video); <paramref name="what"/> is open, card, replay, save or shared.
    /// </summary>
    /// <returns>True when it was counted.</returns>
    public bool Record(int year, Guid userId, string? username, string place, string what, int card = 0, int cards = 0, string? cardId = null, string? to = null)
    {
        if (userId == Guid.Empty || year < 2020 || year > 2100 || (place != "web" && place != "tv")
            || what is not ("open" or "card" or "replay" or "save" or "shared"))
        {
            return false;
        }

        var key = userId.ToString("N");
        var now = DateTime.UtcNow;
        var stamp = now.ToString("yyyy-MM-ddTHH:mm:ssZ");
        lock (_gate)
        {
            Use(year);
            _bursts.TryGetValue(key, out var burst);
            if (now - burst.Start > TimeSpan.FromHours(1))
            {
                burst = (now, 0);
            }

            burst.Count++;
            _bursts[key] = burst;
            if (burst.Count > MaxPerHour)
            {
                return false;
            }

            if (!_accounts.TryGetValue(key, out var account))
            {
                account = new Account { Uid = key };
                _accounts[key] = account;
            }

            if (!string.IsNullOrWhiteSpace(username))
            {
                account.Name = username.Trim().ToLowerInvariant();
            }

            var part = place == "tv" ? (account.Tv ??= new Part()) : (account.Web ??= new Part());
            part.First ??= stamp;
            part.Last = stamp;
            if (what == "open")
            {
                part.Opens++;
            }
            else if (part.Opens < 1)
            {
                // Anything they did means it was open, even if that first message got lost.
                part.Opens = 1;
            }

            if (cards is >= 1 and <= 60)
            {
                part.Of = cards;
            }

            switch (what)
            {
                case "card":
                    if (card is >= 1 and <= 60 && card > part.Far)
                    {
                        part.Far = card;
                    }

                    // The wrap-up card ("end") is the end of the story; the share card comes after it.
                    if (cardId is "end" or "share")
                    {
                        part.Done ??= stamp;
                    }

                    break;
                case "replay":
                    part.Replays++;
                    break;
                case "save":
                    part.Saves++;
                    part.LastSave = stamp;
                    break;
                case "shared":
                    part.Shares++;
                    part.LastSave = stamp;
                    // Which Share button it was, when the cards say: {"discord":2,"link":1}.
                    if (to is not null && Array.IndexOf(Share.Places, to) >= 0)
                    {
                        part.To ??= new Dictionary<string, int>(StringComparer.Ordinal);
                        part.To[to] = part.To.GetValueOrDefault(to) + 1;
                    }

                    break;
            }

            _dirty = true;
            // Written a few seconds later, so a member tapping through the cards is one write, not fifteen.
            _timer.Change(4000, Timeout.Infinite);
        }

        return true;
    }

    /// <summary>Everything counted for the year, as the JSON a companion site reads. No watch data is in it.</summary>
    public string Feed(int year)
    {
        lock (_gate)
        {
            Use(year);
            var file = new StatsFile { V = 1, Year = year, Made = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), Accounts = _accounts.Values.ToList() };
            return JsonSerializer.Serialize(file, Json);
        }
    }

    /// <summary>The few totals the dashboard page shows: how many ACCOUNTS did each thing.</summary>
    public (int Viewers, int Finished, int Saved, int Shared, int Tv) Totals(int year)
    {
        lock (_gate)
        {
            Use(year);
            int viewers = 0, finished = 0, saved = 0, shared = 0, tv = 0;
            foreach (var a in _accounts.Values)
            {
                if (a.Web?.First is null && a.Tv?.First is null)
                {
                    continue;
                }

                viewers++;
                if (a.Web?.Done is not null || a.Tv?.Done is not null)
                {
                    finished++;
                }

                if ((a.Web?.Saves ?? 0) + (a.Web?.Shares ?? 0) > 0)
                {
                    saved++;
                }

                if ((a.Web?.Shares ?? 0) > 0)
                {
                    shared++;
                }

                if (a.Tv?.First is not null)
                {
                    tv++;
                }
            }

            return (viewers, finished, saved, shared, tv);
        }
    }

    /// <summary>Write what is in memory to disk now (also done a few seconds after any change, and on shutdown).</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (!_dirty || _year == 0)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_dir);
                var file = new StatsFile { V = 1, Year = _year, Made = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), Accounts = _accounts.Values.ToList() };
                var path = FileFor(_year);
                var temp = path + ".new";
                File.WriteAllText(temp, JsonSerializer.Serialize(file, Json), new UTF8Encoding(false));
                File.Move(temp, path, true);
                _dirty = false;
            }
            catch (Exception ex)
            {
                // Counting must never take a Jellyfin page down; it is tried again on the next change.
                _log.LogWarning(ex, "KwickWrapped: the view counts could not be saved");
            }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Flush();
    }

    /// <summary>How much room each year's "who has looked" counts take, in bytes.</summary>
    public Dictionary<int, long> Sizes()
    {
        var sizes = new Dictionary<int, long>();
        lock (_gate)
        {
            try
            {
                if (Directory.Exists(_dir))
                {
                    foreach (var file in new DirectoryInfo(_dir).EnumerateFiles("stats-*.json"))
                    {
                        if (file.Name.Length == 15 && int.TryParse(file.Name.AsSpan(6, 4), out var year))
                        {
                            sizes[year] = file.Length;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogDebug(ex, "KwickWrapped: the view counts could not be sized");
            }
        }

        return sizes;
    }

    /// <summary>Deletes a year's "who has looked" counts.</summary>
    public void Clear(int year)
    {
        lock (_gate)
        {
            if (_year == year)
            {
                _accounts = new Dictionary<string, Account>(StringComparer.Ordinal);
                _bursts.Clear();
                _dirty = false;
                _year = 0;
            }

            try
            {
                File.Delete(FileFor(year));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "KwickWrapped: a year's view counts could not be removed");
            }
        }
    }

    private string FileFor(int year) => Path.Combine(_dir, "stats-" + year + ".json");

    /// <summary>Make the year in memory the one asked for, reading its file the first time. Call with the lock held.</summary>
    private void Use(int year)
    {
        if (_year == year)
        {
            return;
        }

        Flush();
        _accounts = new Dictionary<string, Account>(StringComparer.Ordinal);
        _bursts.Clear();
        _year = year;
        try
        {
            var path = FileFor(year);
            if (File.Exists(path))
            {
                var file = JsonSerializer.Deserialize<StatsFile>(File.ReadAllText(path, Encoding.UTF8), Json);
                foreach (var a in file?.Accounts ?? new List<Account>())
                {
                    if (!string.IsNullOrEmpty(a.Uid))
                    {
                        _accounts[a.Uid] = a;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A damaged counts file is not worth stopping for: start counting afresh.
            _log.LogWarning(ex, "KwickWrapped: the view counts file could not be read");
        }
    }

    private sealed class StatsFile
    {
        public int V { get; set; }

        public int Year { get; set; }

        public string? Made { get; set; }

        public List<Account> Accounts { get; set; } = new();
    }

    private sealed class Account
    {
        public string Uid { get; set; } = string.Empty;

        public string? Name { get; set; }

        public Part? Web { get; set; }

        public Part? Tv { get; set; }
    }

    private sealed class Part
    {
        public int Opens { get; set; }

        public string? First { get; set; }

        public string? Last { get; set; }

        public int Far { get; set; }

        public int Of { get; set; }

        public string? Done { get; set; }

        public int Replays { get; set; }

        public int Saves { get; set; }

        public int Shares { get; set; }

        public string? LastSave { get; set; }

        public Dictionary<string, int>? To { get; set; }
    }
}
