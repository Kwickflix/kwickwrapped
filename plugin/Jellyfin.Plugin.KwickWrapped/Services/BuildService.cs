using System.Globalization;
using Jellyfin.Plugin.KwickWrapped.Configuration;
using Jellyfin.Plugin.KwickWrapped.Data;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// Works the year in review out on this server (added in 1.2.0.0): gathers the plays this plugin
/// has counted, fills in the part of the year from before it was installed (once, see
/// <see cref="PastPlays"/>), runs <see cref="WrappedBuilder"/> and hands the result to
/// <see cref="WrappedStore"/>, which serves it exactly as it serves an uploaded file.
/// </summary>
public sealed class BuildService
{
    private readonly PlayStore _plays;
    private readonly PastPlays _past;
    private readonly WrappedStore _store;
    private readonly PlayRecorder _recorder;
    private readonly TvService _tv;
    private readonly IUserManager _users;
    private readonly IServerApplicationHost _host;
    private readonly ILogger<BuildService> _log;
    private readonly object _gate = new();
    private bool _running;
    private string _step = string.Empty;
    private double _done;
    private string _problem = string.Empty;
    private string _last = string.Empty;

    public BuildService(PlayStore plays, PastPlays past, WrappedStore store, PlayRecorder recorder, TvService tv, IUserManager users, IServerApplicationHost host, ILogger<BuildService> log)
    {
        _plays = plays;
        _past = past;
        _store = store;
        _recorder = recorder;
        _tv = tv;
        _users = users;
        _host = host;
        _log = log;
    }

    /// <summary>
    /// The year a Wrapped is for right now: this year, or last year for the first weeks of
    /// January (when "this year" has barely started and last year has just finished).
    /// </summary>
    public static int SeasonYear(DateTime now) => now.Month == 1 ? now.Year - 1 : now.Year;

    /// <summary>
    /// Is a Wrapped due now? December, and the January after it. These are the months the
    /// nightly work runs in, and the months the settings page warns in when the cards members
    /// are shown are still for an older year.
    /// </summary>
    public static bool InSeason(DateTime now) => now.Month is 12 or 1;

    /// <summary>The time zone the year is counted in: the one on the settings page, else the server's own.</summary>
    public static TimeZoneInfo Zone(PluginConfiguration? config, out bool understood)
    {
        understood = true;
        var asked = config?.TimeZone?.Trim();
        if (string.IsNullOrEmpty(asked))
        {
            return TimeZoneInfo.Local;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(asked);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            understood = false;
            return TimeZoneInfo.Local;
        }
    }

    /// <summary>Where counting stands, for the settings page. Counts and dates only.</summary>
    public object Status()
    {
        var config = Plugin.Instance?.Configuration;
        var zone = Zone(config, out var understood);
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        var year = SeasonYear(now);
        var past = _plays.Past(year);

        // A past joined from two places: where the Playback Reporting record starts, and how
        // many plays came from Jellyfin's own memory for the months before that.
        var joined = past is { Source: "both" } ? PastPlays.ReadBothNote(past.Value.Note) : (Starts: string.Empty, Older: 0);
        lock (_gate)
        {
            return new
            {
                counting = config?.CountPlays != false,
                since = _plays.Since().ToString("o", CultureInfo.InvariantCulture),
                year,
                inSeason = InSeason(now),
                counted = _plays.Counted(year),
                watching = _recorder.Watching,
                reporting = _past.HasReporting,
                pastSource = past?.Source ?? string.Empty,
                pastPlays = past?.Plays ?? 0,
                pastWhen = past?.When ?? string.Empty,
                pastRecordFrom = joined.Starts,
                pastOlder = joined.Older,
                running = _running,
                step = _step,
                done = _done,
                problem = _problem,
                last = _last,
                zone = zone.Id,
                zoneUnderstood = understood,
                nightly = config?.BuildNightly != false
            };
        }
    }

    /// <summary>Starts working a year out in the background. False when one is already running.</summary>
    public bool Start(int year, bool pastAgain)
    {
        lock (_gate)
        {
            if (_running)
            {
                return false;
            }

            _running = true;
            _step = "Starting";
            _done = 0;
            _problem = string.Empty;
        }

        _ = Task.Run(() => Work(year, pastAgain, null, CancellationToken.None));
        return true;
    }

    /// <summary>The same, waited for: what the nightly task calls. Returns a problem in plain words, or null.</summary>
    public string? Run(int year, bool pastAgain, IProgress<double>? progress, CancellationToken cancel)
    {
        lock (_gate)
        {
            if (_running)
            {
                return "It is already being worked out.";
            }

            _running = true;
            _step = "Starting";
            _done = 0;
            _problem = string.Empty;
        }

        return Work(year, pastAgain, progress, cancel);
    }

    private string? Work(int year, bool pastAgain, IProgress<double>? progress, CancellationToken cancel)
    {
        string? problem = null;
        try
        {
            var config = Plugin.Instance?.Configuration;
            var since = _plays.Since();

            // The months before the plugin was installed: brought in once, then kept.
            if (pastAgain || _plays.Past(year) is null)
            {
                Step("Looking at what was watched before this plugin was installed", 0.02, progress);
                var (source, found, note) = _past.Gather(year, since, new Progress<double>(p => Step(null, 0.02 + (p * 0.68), progress)), cancel);
                _plays.SavePast(year, source, note, found);
            }

            Step("Adding up the plays", 0.72, progress);
            var plays = _plays.ReadPast(year).Where(p => p.Start < since).ToList();
            plays.AddRange(_plays.Read(year));

            var names = new Dictionary<string, string?>(StringComparer.Ordinal);
            var options = new BuildOptions
            {
                Year = year,
                Server = string.IsNullOrWhiteSpace(_host.FriendlyName) ? "Jellyfin" : _host.FriendlyName,
                Zone = Zone(config, out _),
                MinHours = Math.Clamp(config?.MinHours ?? 5, 0, 1000),
                MinPlays = Math.Clamp(config?.MinPlays ?? 10, 0, 10000),
                ExcludeTitles = (config?.ExcludeTitles ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                NameOf = id =>
                {
                    if (!names.TryGetValue(id, out var name))
                    {
                        name = Guid.TryParse(id, out var guid) ? _users.GetUserById(guid)?.Username : null;
                        names[id] = name;
                    }

                    return name;
                }
            };

            Step("Working out everyone's year", 0.8, progress);
            var result = WrappedBuilder.Build(plays, options);
            if (result.Accounts == 0)
            {
                problem = "Nothing has been counted for " + year + " yet. Once members have watched something, try again.";
            }
            else
            {
                Step("Saving", 0.95, progress);
                problem = _store.SaveBuilt(result.Json);
                if (problem is null)
                {
                    _log.LogInformation("KwickWrapped: {Year} worked out here from {Kept} plays: {Accounts} accounts, {Full} with a full Wrapped", year, result.Kept, result.Accounts, result.Full);
                    // A new year's file can mean a new year's TV library.
                    _tv.Queue(TimeSpan.FromSeconds(1));
                }
            }
        }
        catch (OperationCanceledException)
        {
            problem = "It was stopped before it finished.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KwickWrapped: the year could not be worked out");
            problem = "It could not be worked out (" + ex.GetType().Name + "). Jellyfin's log has the details.";
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
                _step = string.Empty;
                _done = 0;
                _problem = problem ?? string.Empty;
                if (problem is null)
                {
                    _last = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                }
            }

            progress?.Report(100);
        }

        return problem;
    }

    private void Step(string? what, double done, IProgress<double>? progress)
    {
        lock (_gate)
        {
            if (what is not null)
            {
                _step = what;
            }

            _done = done;
        }

        progress?.Report(done * 100);
    }
}

/// <summary>
/// "Work Out KwickWrapped" in Jellyfin's Scheduled Tasks: each night through December and
/// January it works the year out again, so the cards keep up with what members watch. It does
/// nothing when the numbers come from an uploaded file, or when it is switched off on the
/// plugin's page.
/// </summary>
public sealed class BuildTask : IScheduledTask
{
    private readonly BuildService _build;
    private readonly WrappedStore _store;

    public BuildTask(BuildService build, WrappedStore store)
    {
        _build = build;
        _store = store;
    }

    public string Name => "Work Out KwickWrapped";

    public string Key => "KwickWrappedBuild";

    public string Description => "Works out each member's year in review from the plays this plugin has counted. Runs nightly in December and January.";

    public string Category => "KwickWrapped";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, BuildService.Zone(config, out _));
        if (config?.BuildNightly == false || _store.Source() != "count" || !BuildService.InSeason(now))
        {
            progress.Report(100);
            return Task.CompletedTask;
        }

        return Task.Run(() => _build.Run(BuildService.SeasonYear(now), false, progress, cancellationToken), cancellationToken);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // A quiet hour, a little off the hour so it does not pile onto Jellyfin's own nightly jobs.
        return new[] { new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromMinutes((3 * 60) + 40).Ticks } };
    }
}
