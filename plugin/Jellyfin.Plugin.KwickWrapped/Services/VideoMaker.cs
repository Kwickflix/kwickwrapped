using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.KwickWrapped.Configuration;
using Jellyfin.Plugin.KwickWrapped.Data;
using Jellyfin.Plugin.KwickWrapped.Video;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// Makes the TV recap videos on this server (added in 1.3.0.0), so nobody has to make them on a
/// PC and upload them: one for each member who is in the year's numbers and still has a Jellyfin
/// account, plus the one for everybody else. The slides are drawn with SkiaSharp and joined by
/// ffmpeg, both of which every Jellyfin already has; nothing leaves the server.
///
/// It runs by itself, in the background, one video at a time and at a low priority: when the
/// numbers change, when "Show It On TVs" is switched on, and when Jellyfin starts. A video is
/// only made again when what it was made from has changed.
/// </summary>
public sealed class VideoMaker : IHostedService, IDisposable
{
    private static readonly Regex ImageAddress = new(@"Items/([0-9a-fA-F]{32}|[0-9a-fA-F-]{36})/Images/([A-Za-z]+)", RegexOptions.Compiled);

    private readonly WrappedStore _store;
    private readonly TvStore _tv;
    private readonly TvService _tvService;
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;
    private readonly IMediaEncoder _encoder;
    private readonly IServerApplicationHost _host;
    private readonly ILogger<VideoMaker> _log;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _down = new();
    private CancellationTokenSource? _job;
    private bool _listening;
    private int _queued;
    private bool _running;
    private bool _stopped;
    private bool _dirty;
    private bool _byHand;
    private string _step = string.Empty;
    private int _at;
    private int _total;
    private int _made;
    private int _kept;
    private int _failed;
    private string _problem = string.Empty;
    private string _last = string.Empty;
    private int _lastYear;
    private int _lastMade;
    private int _lastKept;
    private int _lastFailed;
    private double _lastSeconds;
    private DateTime _began = DateTime.UtcNow;

    public VideoMaker(
        WrappedStore store,
        TvStore tv,
        TvService tvService,
        IUserManager users,
        ILibraryManager library,
        IMediaEncoder encoder,
        IServerApplicationHost host,
        ILogger<VideoMaker> log)
    {
        _store = store;
        _tv = tv;
        _tvService = tvService;
        _users = users;
        _library = library;
        _encoder = encoder;
        _host = host;
        _log = log;
    }

    /// <summary>How long the automatic making waits after Jellyfin starts. A test may shorten it.</summary>
    public TimeSpan StartWait { get; set; } = TimeSpan.FromSeconds(20);

    // ------------------------------------------------------------------ start and stop with Jellyfin

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _store.Changed += OnDataChanged;
            if (Plugin.Instance is not null)
            {
                Plugin.Instance.ConfigurationChanged += OnConfigurationChanged;
            }

            _listening = true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KwickWrapped: the video maker could not start listening; use the button on the plugin's page");
        }

        Queue(StartWait);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _down.Cancel();
        if (_listening)
        {
            _listening = false;
            _store.Changed -= OnDataChanged;
            if (Plugin.Instance is not null)
            {
                Plugin.Instance.ConfigurationChanged -= OnConfigurationChanged;
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _down.Dispose();
        _job?.Dispose();
    }

    private void OnDataChanged() => Queue(TimeSpan.FromSeconds(4));

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => Queue(TimeSpan.FromSeconds(3));

    // ------------------------------------------------------------------ what the settings page asks

    /// <summary>Where the making stands, for the settings page. Counts and times only.</summary>
    public object Status()
    {
        var config = Plugin.Instance?.Configuration;
        var year = _store.Year() ?? 0;
        lock (_gate)
        {
            return new
            {
                here = config?.TvMakeHere != false,
                // Deleted by the administrator: not made again until they press the button.
                skipped = year != 0 && config?.TvSkipYear == year,
                page = config?.TvPage ?? string.Empty,
                tool = Tool() is not null,
                running = _running,
                step = _step,
                at = _at,
                total = _total,
                made = _made,
                kept = _kept,
                failed = _failed,
                // How long this run has been going, for the page's "about N minutes left".
                seconds = _running ? Math.Round((DateTime.UtcNow - _began).TotalSeconds) : 0,
                problem = _problem,
                last = _last,
                lastYear = _lastYear,
                lastMade = _lastMade,
                lastKept = _lastKept,
                lastFailed = _lastFailed,
                lastSeconds = Math.Round(_lastSeconds)
            };
        }
    }

    /// <summary>
    /// Start making the videos in the background. <paramref name="again"/> = make every one
    /// afresh, even those that are up to date. False when it is already running.
    /// </summary>
    /// <param name="again">Make every video afresh.</param>
    /// <param name="byHand">True when the administrator pressed the button (it then runs even while "Show It On TVs" is off).</param>
    public bool Start(bool again, bool byHand = true)
    {
        CancellationToken cancel;
        lock (_gate)
        {
            if (_running)
            {
                return false;
            }

            _running = true;
            _byHand = byHand;
            _stopped = false;
            _dirty = false;
            _step = "Starting";
            _began = DateTime.UtcNow;
            _at = _total = _made = _kept = _failed = 0;
            _problem = string.Empty;
            _job?.Dispose();
            _job = CancellationTokenSource.CreateLinkedTokenSource(_down.Token);
            cancel = _job.Token;
        }

        _ = Task.Run(() => Work(again, cancel));
        return true;
    }

    /// <summary>Stop the making part way. The videos already made are kept.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_running)
            {
                _stopped = true;
                _job?.Cancel();
            }
        }
    }

    /// <summary>Stop, and wait (a short while) for it to have stopped: used before a year's videos are deleted.</summary>
    public async Task StopAndWaitAsync()
    {
        Stop();
        for (var i = 0; i < 100 && Running; i++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    public bool Running
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <summary>
    /// Have the videos catch up, shortly: this is what runs by itself. It does nothing unless
    /// "Show It On TVs" and "Make The Videos On This Server" are both on.
    /// </summary>
    public void Queue(TimeSpan wait)
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(wait, _down.Token).ConfigureAwait(false);
                for (var i = 0; i < 300 && !Started(); i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _down.Token).ConfigureAwait(false);
                }

                Interlocked.Exchange(ref _queued, 0);
                lock (_gate)
                {
                    if (_running)
                    {
                        // Something changed while videos were being made: that run stops at its
                        // next video and it starts over with the new numbers or settings.
                        _dirty = true;
                        return;
                    }
                }

                if (Wanted())
                {
                    Start(false, false);
                }
            }
            catch (OperationCanceledException)
            {
                // Jellyfin is shutting down.
            }
            finally
            {
                Interlocked.Exchange(ref _queued, 0);
            }
        });
    }

    /// <summary>
    /// A video was uploaded from a PC: note it as made from the numbers loaded now, so it is kept
    /// (and only made again here when those numbers change).
    /// </summary>
    public void NoteUploaded(int year, string name)
    {
        try
        {
            var all = _store.All();
            if (all is null || all.Year != year || !name.EndsWith(".mp4", StringComparison.Ordinal))
            {
                return;
            }

            string? me = null;
            if (name != TvStore.EveryoneName)
            {
                foreach (var pair in all.ByName)
                {
                    if (TvStore.FileKey(pair.Key) + ".mp4" == name)
                    {
                        me = pair.Value;
                        break;
                    }
                }

                if (me is null)
                {
                    return;
                }
            }

            _tv.SetMade(year, name, Stamp(LookOf(Plugin.Instance?.Configuration, year), all, me));
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KwickWrapped: an uploaded video could not be noted");
        }
    }

    // ------------------------------------------------------------------ the work

    private bool Wanted()
    {
        var config = Plugin.Instance?.Configuration;
        return config is { ShowOnTv: true, TvMakeHere: true } && _store.Year() is { } year && config.TvSkipYear != year;
    }

    private bool Started()
    {
        try
        {
            return _host.CoreStartupHasCompleted;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Jellyfin's own ffmpeg, or null when there is none.</summary>
    private string? Tool()
    {
        try
        {
            var path = _encoder.EncoderPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            // A bare name ("ffmpeg") is looked for by the system; a full path must be there.
            return Path.IsPathRooted(path) && !File.Exists(path) ? null : path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed record LookText(int Shift, string Brand, string Site, string Page, string Text);

    /// <summary>Everything about the look that is not the numbers: a change to any of it means every video is made again.</summary>
    private LookText LookOf(PluginConfiguration? config, int year)
    {
        var zone = BuildService.Zone(config, out _);
        var shift = (int)Math.Round(zone.GetUtcOffset(new DateTime(year, 12, 15, 12, 0, 0, DateTimeKind.Utc)).TotalHours);
        var brand = Names.Brand(config, _store, _host);
        var site = Names.Site(config, _store);
        var page = (config?.TvPage ?? string.Empty).Trim();
        if (string.Equals(page, "none", StringComparison.OrdinalIgnoreCase))
        {
            page = string.Empty;
        }
        else if (page.Length > 0 && !page.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !page.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // A phone's camera only offers to open a QR code that reads as a whole address.
            page = "https://" + page;
        }

        return new LookText(shift, brand, site, page, string.Join('\n', Renderer.LookVersion, shift, brand, site, page));
    }

    private static string Stamp(LookText look, WholeYear all, string? me)
    {
        var text = string.Join('\n', look.Text, all.Year, all.Through, all.Community, me);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16).ToLowerInvariant();
    }

    private void Work(bool again, CancellationToken cancel)
    {
        string? problem = null;
        var year = 0;
        int made = 0, kept = 0, failed = 0;
        var full = false;
        var clock = Stopwatch.StartNew();
        string? making = null;
        try
        {
            var config = Plugin.Instance?.Configuration;
            var all = _store.All();
            if (all is null)
            {
                problem = "There is no year loaded yet. Upload this year's data file, or work the year out here; the videos follow.";
                return;
            }

            year = all.Year;
            var ffmpeg = Tool();
            if (ffmpeg is null)
            {
                problem = "Jellyfin's video tool (ffmpeg) was not found on this server, so the videos cannot be made here. Jellyfin's Dashboard, Playback, Transcoding shows where it looks for it.";
                return;
            }

            var dir = _tv.YearDir(year);
            Directory.CreateDirectory(dir);
            if (FreeBytes(dir) is { } free && free < 700_000_000)
            {
                problem = "The disk Jellyfin keeps its data on is nearly full (under 700 MB free), so no videos were made.";
                return;
            }

            making = _tv.MakingDir(year);
            Empty(making);
            Directory.CreateDirectory(making);

            Fonts fonts;
            try
            {
                fonts = new Fonts();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "KwickWrapped: the slides could not be drawn on this server");
                problem = "This server could not draw the slides (" + ex.GetType().Name + "). Jellyfin's log has the details. The videos can still be made on a PC with the tool and uploaded.";
                return;
            }

            using (fonts)
            using (var community = all.Community is null ? null : JsonDocument.Parse(all.Community))
            using (var posters = new Posters(_library, _log))
            {
                var look = LookOf(config, year);

                // Who gets a video: everybody (one shared video), then each Jellyfin account that is in the numbers.
                var targets = new List<(string File, string? Me)> { (TvStore.EveryoneName, null) };
                var wanted = new HashSet<string>(StringComparer.Ordinal);
                foreach (var user in _users.GetUsers().ToList())
                {
                    var key = _store.KeyFor(user.Id, user.Username);
                    if (key is not null && all.ByName.TryGetValue(key, out var me) && wanted.Add(TvStore.FileKey(key) + ".mp4"))
                    {
                        targets.Add((TvStore.FileKey(key) + ".mp4", me));
                    }
                }

                // The videos of accounts that are gone go too (never when no account was found at all).
                if (wanted.Count > 0)
                {
                    foreach (var name in _tv.Files(year).Keys)
                    {
                        if (name.Length == 36 && name.EndsWith(".mp4", StringComparison.Ordinal) && !wanted.Contains(name))
                        {
                            _tv.Remove(year, name);
                        }
                    }
                }

                if (again)
                {
                    // "Make them all again": every video counts as not made yet. If this run is
                    // stopped part way, the next one carries on from where it got to.
                    _tv.ClearMade(year);
                }

                var stamps = _tv.Made(year);
                var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
                var inRow = 0;
                lock (_gate)
                {
                    _total = targets.Count;
                }

                for (var i = 0; i < targets.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        if (_dirty)
                        {
                            // The numbers or the settings changed part way: start over with them
                            // (what is already made and still right is kept, so nothing is wasted).
                            break;
                        }
                    }

                    var (file, me) = targets[i];
                    var stamp = Stamp(look, all, me);
                    var final = Path.Combine(dir, file);
                    if (stamps.TryGetValue(file, out var had) && had == stamp && File.Exists(final) && TvStore.Mp4Ticks(final) is not null)
                    {
                        kept++;
                        Progress(null, i + 1, made, kept, failed);
                        continue;
                    }

                    // A big server makes hundreds of these: look at the room before each one, not just once.
                    if (FreeBytes(dir) is { } room && room < 700_000_000)
                    {
                        full = true;
                        break;
                    }

                    Progress(me is null ? "Making the video for everyone" : "Making members' videos", i, made, kept, failed);
                    try
                    {
                        using var mine = me is null ? null : JsonDocument.Parse(me);
                        var ctx = new SlideContext
                        {
                            Year = year,
                            Me = mine?.RootElement,
                            Community = community?.RootElement,
                            Through = all.Through ?? string.Empty,
                            Brand = look.Brand,
                            Site = look.Site,
                            Page = look.Page,
                            Shift = look.Shift,
                            Poster = posters.Get
                        };
                        var temp = Path.Combine(making, file);
                        Renderer.Render(ctx, fonts, temp, Path.Combine(making, "w"), ffmpeg, threads, 22, cancel);
                        if (TvStore.Mp4Ticks(temp) is null)
                        {
                            throw new InvalidDataException("the video that came out could not be read back");
                        }

                        File.Move(temp, final, true);
                        _tv.SetMade(year, file, stamp);
                        made++;
                        inRow = 0;
                        if (me is null)
                        {
                            // The shared video is the one Jellyfin lists: with it in, the library can show already.
                            var poster = Path.Combine(dir, TvStore.PosterName);
                            if (!File.Exists(poster))
                            {
                                Renderer.WritePoster(poster, year, fonts);
                            }

                            _tvService.Queue(TimeSpan.FromSeconds(1));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        inRow++;
                        _log.LogWarning(ex, "KwickWrapped: one recap video could not be made");
                        problem ??= ex is InvalidOperationException or TimeoutException or InvalidDataException
                            ? ex.Message
                            : "A video could not be made (" + ex.GetType().Name + "). Jellyfin's log has the details.";
                        if (me is null || inRow >= 5)
                        {
                            // If the shared video cannot be made, or five in a row fail, the rest will not either.
                            break;
                        }
                    }

                    Progress(null, i + 1, made, kept, failed);
                }
            }

            if (full)
            {
                problem = "The disk Jellyfin keeps its data on is nearly full (under 700 MB free), so the rest of the videos were not made. The ones already made are kept. Free some room (Room On The Server, below, can delete an old year) and press Make The Videos Now.";
            }
            else if (failed == 0)
            {
                problem = null;
            }
            else if (made > 0 && problem is not null)
            {
                problem = failed + " of the videos could not be made. The first problem: " + problem;
            }

            _tvService.Queue(TimeSpan.FromSeconds(1));
            if (made > 0 || failed > 0)
            {
                _log.LogInformation("KwickWrapped: recap videos for {Year}: {Made} made, {Kept} already up to date, {Failed} failed, in {Seconds:0} s", year, made, kept, failed, clock.Elapsed.TotalSeconds);
            }
        }
        catch (OperationCanceledException)
        {
            problem = _stopped ? "Stopped. The videos made so far are kept; press the button to carry on." : null;
            _tvService.Queue(TimeSpan.FromSeconds(1));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KwickWrapped: the recap videos could not be made");
            problem = "The videos could not be made (" + ex.GetType().Name + "). Jellyfin's log has the details.";
        }
        finally
        {
            if (making is not null)
            {
                Empty(making);
            }

            bool goAgain, byHand;
            lock (_gate)
            {
                byHand = _byHand;
                _running = false;
                _step = string.Empty;
                _problem = problem ?? string.Empty;
                _last = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                _lastYear = year;
                _lastMade = made;
                _lastKept = kept;
                _lastFailed = failed;
                _lastSeconds = clock.Elapsed.TotalSeconds;
                goAgain = _dirty && !_stopped && !_down.IsCancellationRequested;
                _dirty = false;
            }

            if (goAgain && (byHand || Wanted()))
            {
                // Carry on with the new numbers or settings. A run the administrator started
                // carries on even while "Show It On TVs" is off.
                Start(false, byHand);
            }
        }
    }

    private void Progress(string? step, int at, int made, int kept, int failed)
    {
        lock (_gate)
        {
            if (step is not null)
            {
                _step = step;
            }

            _at = at;
            _made = made;
            _kept = kept;
            _failed = failed;
        }
    }

    private static long? FreeBytes(string dir)
    {
        try
        {
            var where = OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(dir)) : dir;
            return string.IsNullOrEmpty(where) ? null : new DriveInfo(where).AvailableFreeSpace;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Empty(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next run.
        }
    }

    /// <summary>
    /// The posters on the slides, read from the picture files Jellyfin already keeps for each show
    /// and movie. Each is shrunk once and kept (small) for the rest of the run, because the same
    /// few hundred titles turn up in video after video.
    /// </summary>
    private sealed class Posters : IDisposable
    {
        private const int Widest = 560;
        private readonly ILibraryManager _library;
        private readonly ILogger _log;
        private readonly Dictionary<string, byte[]?> _small = new(StringComparer.Ordinal);

        public Posters(ILibraryManager library, ILogger log)
        {
            _library = library;
            _log = log;
        }

        public SKImage? Get(string? address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return null;
            }

            if (!_small.TryGetValue(address, out var bytes))
            {
                bytes = Load(address);
                if (_small.Count >= 500)
                {
                    _small.Clear();
                }

                _small[address] = bytes;
            }

            return bytes is null ? null : SKImage.FromEncodedData(bytes);
        }

        public void Dispose() => _small.Clear();

        private byte[]? Load(string address)
        {
            try
            {
                var m = ImageAddress.Match(address);
                if (!m.Success || !Guid.TryParse(m.Groups[1].Value, out var id) || !Enum.TryParse<ImageType>(m.Groups[2].Value, true, out var type))
                {
                    return null;
                }

                var info = _library.GetItemById(id)?.GetImageInfo(type, 0);
                if (info is null || !info.IsLocalFile || !File.Exists(info.Path))
                {
                    return null;
                }

                using var full = SKBitmap.Decode(info.Path);
                if (full is null || full.Width < 8 || full.Height < 8)
                {
                    return null;
                }

                if (full.Width <= Widest)
                {
                    using var same = SKImage.FromBitmap(full);
                    using var kept = same.Encode(SKEncodedImageFormat.Jpeg, 90);
                    return kept?.ToArray();
                }

                var height = Math.Max(1, (int)Math.Round(full.Height * (Widest / (double)full.Width)));
                using var small = full.Resize(new SKImageInfo(Widest, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
                if (small is null)
                {
                    return null;
                }

                using var image = SKImage.FromBitmap(small);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
                return data?.ToArray();
            }
            catch (Exception ex)
            {
                // A poster that cannot be read is drawn as a letter tile instead.
                _log.LogDebug(ex, "KwickWrapped: a poster could not be read for the recap video");
                return null;
            }
        }
    }
}
