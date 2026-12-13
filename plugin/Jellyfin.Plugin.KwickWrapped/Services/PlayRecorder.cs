using System.Globalization;
using Jellyfin.Plugin.KwickWrapped.Data;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// Counts plays as they happen (added in 1.2.0.0), so the year in review can be worked out on this
/// server with nothing else installed. Jellyfin tells the plugin when something starts playing,
/// as it goes along, and when it stops; from those this adds up how long was really watched
/// (time paused does not count, nor does a jump forward) and writes one line per play.
/// Only movies, episodes and music are written down.
/// </summary>
public sealed class PlayRecorder : IHostedService, IDisposable
{
    /// <summary>A play shorter than this is not written down at all (the cut-off for counting is applied later).</summary>
    private const long FloorMs = 10_000;

    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(30);

    private readonly ISessionManager _sessions;
    private readonly PlayStore _plays;
    private readonly ILogger<PlayRecorder> _log;
    private readonly Dictionary<string, Live> _live = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private Timer? _sweep;
    private bool _listening;

    public PlayRecorder(ISessionManager sessions, PlayStore plays, ILogger<PlayRecorder> log)
    {
        _sessions = sessions;
        _plays = plays;
        _log = log;
    }

    /// <summary>How many things are being watched (and counted) right now.</summary>
    public int Watching
    {
        get
        {
            lock (_gate)
            {
                return _live.Count;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _plays.Since();
            _sessions.PlaybackStart += OnStart;
            _sessions.PlaybackProgress += OnProgress;
            _sessions.PlaybackStopped += OnStopped;
            _listening = true;
            _sweep = new Timer(_ => Sweep(false), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KwickWrapped: counting plays could not start; nothing is being counted");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_listening)
        {
            _listening = false;
            _sessions.PlaybackStart -= OnStart;
            _sessions.PlaybackProgress -= OnProgress;
            _sessions.PlaybackStopped -= OnStopped;
        }

        _sweep?.Dispose();
        _sweep = null;
        // Jellyfin is closing: write down what is playing right now with what has been watched so far.
        Sweep(true);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _sweep?.Dispose();
    }

    /// <summary>
    /// What one library item looks like as a play: the kind, the title it is counted under and the
    /// rest. False for anything that is not a movie, an episode or a music track.
    /// </summary>
    public static bool Describe(BaseItem? item, Play into)
    {
        switch (item)
        {
            case Episode episode:
                into.Kind = 'e';
                // The show's name is on the episode itself; only when it is not is the show looked up.
                into.Title = FirstText(episode.SeriesName);
                if (into.Title.Length == 0)
                {
                    into.Title = FirstText(episode.Series?.Name, episode.Name);
                }

                into.Episode = episode.Name;
                into.Season = episode.ParentIndexNumber;
                into.Number = episode.IndexNumber;
                into.Year = episode.ProductionYear;
                // A list of top shows wants the show's poster, not a still from one episode.
                into.Img = Picture(episode.SeriesId != Guid.Empty ? episode.SeriesId : episode.Id);
                break;
            case Movie movie:
                into.Kind = 'm';
                into.Title = movie.Name ?? string.Empty;
                into.Year = movie.ProductionYear;
                into.Img = Picture(movie.Id);
                break;
            case Audio track:
                into.Kind = 't';
                into.Title = FirstText(track.AlbumArtists?.FirstOrDefault(), track.Artists?.FirstOrDefault(), track.Name);
                break;
            default:
                return false;
        }

        into.Runtime = (item.RunTimeTicks ?? 0) / TimeSpan.TicksPerMillisecond;
        return into.Title.Length > 0;
    }

    private static string Picture(Guid id) => "/Items/" + id.ToString("N", CultureInfo.InvariantCulture) + "/Images/Primary";

    private static string FirstText(params string?[] choices)
    {
        foreach (var choice in choices)
        {
            if (!string.IsNullOrWhiteSpace(choice))
            {
                return choice;
            }
        }

        return string.Empty;
    }

    private void OnStart(object? sender, PlaybackProgressEventArgs e) => Heard(e, false);

    private void OnProgress(object? sender, PlaybackProgressEventArgs e) => Heard(e, false);

    private void OnStopped(object? sender, PlaybackStopEventArgs e) => Heard(e, true);

    private void Heard(PlaybackProgressEventArgs e, bool stopped)
    {
        try
        {
            if (Plugin.Instance?.Configuration.CountPlays == false || e.Item is null || e.Users is null || e.Users.Count == 0)
            {
                return;
            }

            var key = (e.Session?.Id ?? e.DeviceId ?? string.Empty) + "|" + e.Item.Id.ToString("N", CultureInfo.InvariantCulture);
            var now = DateTime.UtcNow;
            Live? done = null;
            lock (_gate)
            {
                if (!_live.TryGetValue(key, out var live))
                {
                    if (stopped)
                    {
                        // The end of something whose start was never heard (the plugin was installed mid-play).
                        return;
                    }

                    var shape = new Play();
                    if (!Describe(e.Item, shape))
                    {
                        return;
                    }

                    shape.Start = now;
                    shape.Client = Short(e.ClientName ?? e.Session?.Client);
                    shape.Device = Short(e.DeviceName ?? e.Session?.DeviceName);
                    live = new Live(
                        shape,
                        e.Users.Select(u => (u.Id.ToString("N", CultureInfo.InvariantCulture), u.Username ?? string.Empty)).ToArray(),
                        new PlayClock(now, e.PlaybackPositionTicks, e.IsPaused))
                    {
                        Seen = now
                    };
                    _live[key] = live;
                }
                else
                {
                    live.Seen = now;
                    // Jellyfin itself sends "still playing" guesses for an app that has gone quiet. Those
                    // keep the play open, but only what the app itself reported is added up.
                    if (!e.IsAutomated || stopped)
                    {
                        live.Clock.Heard(now, e.PlaybackPositionTicks, e.IsPaused);
                    }
                }

                if (stopped)
                {
                    _live.Remove(key);
                    done = live;
                }
            }

            if (done is not null)
            {
                Write(done);
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KwickWrapped: a play could not be counted");
        }
    }

    /// <summary>Closes plays nothing has been heard from in a long while (an app that was just switched off).</summary>
    private void Sweep(bool all)
    {
        var done = new List<Live>();
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            foreach (var key in _live.Keys.ToArray())
            {
                if (all || now - _live[key].Seen > Quiet)
                {
                    done.Add(_live[key]);
                    _live.Remove(key);
                }
            }
        }

        foreach (var live in done)
        {
            try
            {
                Write(live);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "KwickWrapped: a play could not be written down");
            }
        }
    }

    private void Write(Live live)
    {
        if (live.Clock.Ms < FloorMs)
        {
            return;
        }

        foreach (var (id, name) in live.Users)
        {
            _plays.Append(new Play
            {
                Start = live.Shape.Start,
                UserId = id,
                Name = name,
                Kind = live.Shape.Kind,
                Title = live.Shape.Title,
                Episode = live.Shape.Episode,
                Year = live.Shape.Year,
                Ms = live.Clock.Ms,
                Runtime = live.Shape.Runtime,
                Season = live.Shape.Season,
                Number = live.Shape.Number,
                Client = live.Shape.Client,
                Device = live.Shape.Device,
                Img = live.Shape.Img
            });
        }
    }

    private static string? Short(string? text)
    {
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > 80 ? text[..80] : text;
    }

    /// <summary>One thing being watched right now.</summary>
    private sealed class Live
    {
        public Live(Play shape, (string Id, string Name)[] users, PlayClock clock)
        {
            Shape = shape;
            Users = users;
            Clock = clock;
        }

        public Play Shape { get; }

        public (string Id, string Name)[] Users { get; }

        /// <summary>Adds up what the app itself reports.</summary>
        public PlayClock Clock { get; }

        /// <summary>The last time anything at all was heard about this play.</summary>
        public DateTime Seen { get; set; }
    }
}
