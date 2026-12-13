using System.Collections.Concurrent;
using System.Globalization;
using Jellyfin.Data;
using Jellyfin.Data.Events;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.KwickWrapped.Data;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>One member's recap video.</summary>
/// <param name="UserId">Their Jellyfin id.</param>
/// <param name="Username">Their Jellyfin name.</param>
/// <param name="Path">Where their video is.</param>
/// <param name="PersonalId">The private version id their player is given (see <see cref="TvIds"/>).</param>
/// <param name="Admin">True for an administrator, whose plays are not counted.</param>
public sealed record TvMember(Guid UserId, string? Username, string Path, string PersonalId, bool Admin);

/// <summary>
/// KwickWrapped on TVs (added in 1.1.0.0). TV apps cannot show the cards, but every one of them
/// can browse a library and play a video. So, when "Show It On TVs" is switched on and the recap
/// videos have been uploaded, this adds a library holding ONE video, "Your KwickWrapped YEAR".
/// Jellyfin itself only knows the shared video (the one for anybody the plugin cannot place);
/// <see cref="TvPlaybackFilter"/> swaps in the member's own video at the moment it is played.
///
/// This class looks after the library (make it, keep its one video and picture in place, take it
/// away when switched off), knows which member is which, and counts who watched.
/// </summary>
public sealed class TvService : IHostedService, IDisposable
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly ISessionManager _sessions;
    private readonly IFileSystem _files;
    private readonly IServerApplicationHost _host;
    private readonly WrappedStore _store;
    private readonly TvStore _tv;
    private readonly StatsStore _stats;
    private readonly ILogger<TvService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (Guid User, DateTime At)> _plays = new(StringComparer.Ordinal);
    private readonly object _toldGate = new();
    private readonly CancellationTokenSource _stop = new();
    private HashSet<string>? _told;
    private int _toldYear;
    private int _queued;
    private bool _listening;

    private Guid _itemId;
    private string _itemN = string.Empty;
    private string? _libraryFile;
    private int _year;
    private string _state = "off";

    public TvService(
        ILibraryManager library,
        IUserManager users,
        ISessionManager sessions,
        IFileSystem files,
        IServerApplicationHost host,
        WrappedStore store,
        TvStore tv,
        StatsStore stats,
        ILogger<TvService> log)
    {
        _library = library;
        _users = users;
        _sessions = sessions;
        _files = files;
        _host = host;
        _store = store;
        _tv = tv;
        _stats = stats;
        _log = log;
    }

    /// <summary>Jellyfin's id for the recap video, or empty while the TV recap is not showing.</summary>
    public Guid ItemId => _itemId;

    /// <summary>The same id the way Jellyfin writes it in addresses.</summary>
    public string ItemN => _itemN;

    /// <summary>The shared video's path inside the library folder, or null.</summary>
    public string? LibraryFile => _libraryFile;

    /// <summary>
    /// Where the TV recap stands: "off", "waiting" (switched on, but no videos uploaded yet),
    /// "showing", "starting" (the library is there, Jellyfin has not listed the video yet),
    /// "nameTaken" (another library already has that name) or "error".
    /// </summary>
    public string State => _state;

    // ------------------------------------------------------------------ who is who

    /// <summary>The signed-in account's recap video, or null when they have none.</summary>
    public TvMember? ByUser(Guid? userId)
    {
        var year = _year;
        if (userId is null || userId.Value == Guid.Empty || year == 0)
        {
            return null;
        }

        try
        {
            var user = _users.GetUserById(userId.Value);
            if (user is null)
            {
                return null;
            }

            var path = _tv.VideoFor(year, _store.KeyFor(user.Id, user.Username));
            if (path is null)
            {
                return null;
            }

            var key = Plugin.Instance?.StatsKey();
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            return new TvMember(user.Id, user.Username, path, TvIds.Personal(key, year, user.Id).ToString("N"), user.HasPermission(PermissionKind.IsAdministrator));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// The member a private version id belongs to, or null when it is not one this server handed
    /// out (any other id, including Jellyfin's own, is left exactly as it came).
    /// </summary>
    public TvMember? ByPersonal(string? id)
    {
        var year = _year;
        if (year == 0 || string.IsNullOrEmpty(id) || id.Length > 40 || !Guid.TryParse(id, out var personal) || personal == _itemId || personal == Guid.Empty)
        {
            return null;
        }

        var key = Plugin.Instance?.StatsKey();
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        var member = ByUser(TvIds.Owner(key, year, personal));
        return member is not null && string.Equals(member.PersonalId, personal.ToString("N"), StringComparison.Ordinal) ? member : null;
    }

    /// <summary>Note which member a play belongs to (some TV apps only send this play number with the video request).</summary>
    public void Remember(string? playSessionId, Guid userId)
    {
        if (string.IsNullOrEmpty(playSessionId) || playSessionId.Length > 100)
        {
            return;
        }

        if (_plays.Count > 4000)
        {
            var old = DateTime.UtcNow.AddHours(-12);
            foreach (var pair in _plays)
            {
                if (pair.Value.At < old)
                {
                    _plays.TryRemove(pair.Key, out _);
                }
            }

            if (_plays.Count > 4000)
            {
                _plays.Clear();
            }
        }

        _plays[playSessionId] = (userId, DateTime.UtcNow);
    }

    /// <summary>The member a play number was noted for, or null.</summary>
    public TvMember? ByPlay(string? playSessionId)
    {
        if (string.IsNullOrEmpty(playSessionId) || !_plays.TryGetValue(playSessionId, out var play) || DateTime.UtcNow - play.At > TimeSpan.FromHours(12))
        {
            return null;
        }

        return ByUser(play.User);
    }

    /// <summary>How long a member's video runs, in Jellyfin's ticks.</summary>
    public long Ticks(TvMember member) => _tv.Ticks(member.Path);

    // ------------------------------------------------------------------ start and stop

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _sessions.PlaybackStart += OnPlaybackStart;
            _sessions.PlaybackStopped += OnPlaybackStopped;
            _sessions.SessionStarted += OnSessionStarted;
            _users.OnUserUpdated += OnUserUpdated;
            if (Plugin.Instance is not null)
            {
                Plugin.Instance.ConfigurationChanged += OnConfigurationChanged;
            }

            _listening = true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KwickWrapped: the TV recap could not start listening; it stays off");
        }

        // Jellyfin is still starting up at this point, so the library is looked at once it has finished.
        Queue(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        if (_listening)
        {
            _listening = false;
            _sessions.PlaybackStart -= OnPlaybackStart;
            _sessions.PlaybackStopped -= OnPlaybackStopped;
            _sessions.SessionStarted -= OnSessionStarted;
            _users.OnUserUpdated -= OnUserUpdated;
            if (Plugin.Instance is not null)
            {
                Plugin.Instance.ConfigurationChanged -= OnConfigurationChanged;
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stop.Dispose();
        _gate.Dispose();
    }

    /// <summary>Bring the library in line with the settings and the uploaded videos, shortly.</summary>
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
                await Task.Delay(wait, _stop.Token).ConfigureAwait(false);
                // Wait for Jellyfin to finish starting (it builds its library list during start-up).
                for (var i = 0; i < 300 && !Started(); i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _stop.Token).ConfigureAwait(false);
                }

                Interlocked.Exchange(ref _queued, 0);
                await SyncAsync(_stop.Token).ConfigureAwait(false);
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

    // ------------------------------------------------------------------ the library

    /// <summary>
    /// Make the library match the settings and the uploaded videos: there when "Show It On TVs"
    /// is on and the videos are in, gone otherwise. Safe to call at any time and as often as
    /// wanted; it never throws.
    /// </summary>
    /// <returns>The state afterwards (see <see cref="State"/>).</returns>
    public async Task<string> SyncAsync(CancellationToken cancel)
    {
        try
        {
            await _gate.WaitAsync(cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return _state;
        }

        try
        {
            _state = await SyncCoreAsync(cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            _state = "error";
            _log.LogError(ex, "KwickWrapped: the TV library could not be set up");
        }
        finally
        {
            _gate.Release();
        }

        return _state;
    }

    private async Task<string> SyncCoreAsync(CancellationToken cancel)
    {
        var config = Plugin.Instance?.Configuration;
        var year = _store.Year();
        var libraryDir = _tv.LibraryDir;
        var everyone = year is null ? null : _tv.Everyone(year.Value);
        var want = config?.ShowOnTv == true && everyone is not null;
        var mine = Mine(libraryDir);

        if (!want)
        {
            SetItem(Guid.Empty, null, year ?? 0);
            if (mine is not null)
            {
                await RemoveAsync(mine, libraryDir, cancel).ConfigureAwait(false);
            }

            ClearLibraryDir(libraryDir, null);
            return config?.ShowOnTv == true ? "waiting" : "off";
        }

        _tv.Prune(year!.Value);
        Directory.CreateDirectory(libraryDir);
        var title = "Your KwickWrapped " + year.Value.ToString(CultureInfo.InvariantCulture);
        var video = Path.Combine(libraryDir, title + ".mp4");
        ClearLibraryDir(libraryDir, title);
        var changed = Place(everyone!, video);
        changed |= PlaceOrRemove(_tv.Poster(year.Value), Path.Combine(libraryDir, title + "-poster.jpg"));
        changed |= PlaceOrRemove(_tv.Backdrop(year.Value), Path.Combine(libraryDir, title + "-fanart.jpg"));

        var name = LibraryName(config?.TvLibraryName);
        if (mine is not null && !string.Equals(mine.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            // Renamed on the settings page: take the old one away and make it again under the new name.
            await RemoveAsync(mine, libraryDir, cancel).ConfigureAwait(false);
            mine = null;
        }

        if (mine is null)
        {
            if (_library.GetVirtualFolders().Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                SetItem(Guid.Empty, null, year.Value);
                _log.LogWarning("KwickWrapped: a library named {Name} already exists; choose another name for the TV library on the plugin's page", name);
                return "nameTaken";
            }

            var options = new LibraryOptions
            {
                Enabled = true,
                EnablePhotos = false,
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                EnableTrickplayImageExtraction = false,
                ExtractTrickplayImagesDuringLibraryScan = false,
                EnableEmbeddedTitles = false,
                SaveLocalMetadata = false,
                SaveTrickplayWithMedia = false,
                AutomaticRefreshIntervalDays = 0,
                PathInfos = new[] { new MediaPathInfo(libraryDir) }
            };
            // "false" = do not start a scan of every library; only this folder is looked at, below.
            await _library.AddVirtualFolder(name, CollectionTypeOptions.homevideos, options, false).ConfigureAwait(false);
            _log.LogInformation("KwickWrapped: added the {Name} library for the TV recap", name);
            mine = Mine(libraryDir);
            changed = true;
        }

        var item = _library.FindByPath(video, false);
        if (item is null || changed)
        {
            await RefreshAsync(mine, video, cancel).ConfigureAwait(false);
            item = _library.FindByPath(video, false);
        }

        // The few words under the video's title, so a member knows it is theirs before pressing play.
        var about = "Your year on " + Names.Brand(config, _store, _host) + ", in review. Press play to see your own: your hours, your top shows and movies, your biggest binge day and more.";
        if (item is not null && !string.Equals(item.Overview, about, StringComparison.Ordinal))
        {
            item.Overview = about;
            await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancel).ConfigureAwait(false);
        }

        SetItem(item?.Id ?? Guid.Empty, video, year.Value);
        if (mine is not null && Guid.TryParse(mine.ItemId, out var folderId))
        {
            await GrantAllAsync(folderId, config?.TvForEveryone != false).ConfigureAwait(false);
        }

        return item is null ? "starting" : "showing";
    }

    private void SetItem(Guid id, string? libraryFile, int year)
    {
        _year = year;
        _libraryFile = libraryFile;
        _itemN = id == Guid.Empty ? string.Empty : id.ToString("N", CultureInfo.InvariantCulture);
        _itemId = id;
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

    /// <summary>The library that points at our folder, whatever it is called now.</summary>
    private VirtualFolderInfo? Mine(string libraryDir)
    {
        return _library.GetVirtualFolders().FirstOrDefault(f => f.Locations is not null && f.Locations.Any(l => SamePath(l, libraryDir)));
    }

    private async Task RemoveAsync(VirtualFolderInfo mine, string libraryDir, CancellationToken cancel)
    {
        if (Guid.TryParse(mine.ItemId, out var folderId))
        {
            await GrantAllAsync(folderId, false).ConfigureAwait(false);
        }

        // Take the video out of Jellyfin's lists first, so nothing of it is left behind to be
        // found by a search before the next library scan. The files themselves are ours to remove.
        try
        {
            foreach (var path in Directory.Exists(libraryDir) ? Directory.GetFiles(libraryDir, "*.mp4") : Array.Empty<string>())
            {
                if (_library.FindByPath(path, false) is { } old)
                {
                    _library.DeleteItem(old, new DeleteOptions { DeleteFileLocation = false }, false);
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KwickWrapped: the recap video could not be taken off Jellyfin's lists early; the next library scan does it");
        }

        await _library.RemoveVirtualFolder(mine.Name, false).ConfigureAwait(false);
        await _library.ValidateTopLibraryFolders(cancel, true).ConfigureAwait(false);
        _log.LogInformation("KwickWrapped: removed the {Name} library", mine.Name);
    }

    /// <summary>Have Jellyfin look at our one folder (not at every library) so the video is listed.</summary>
    private async Task RefreshAsync(VirtualFolderInfo? mine, string video, CancellationToken cancel)
    {
        if (mine is null || !Guid.TryParse(mine.ItemId, out var folderId) || _library.GetItemById(folderId) is not CollectionFolder folder)
        {
            return;
        }

        var options = new MetadataRefreshOptions(new DirectoryService(_files))
        {
            MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
            ImageRefreshMode = MetadataRefreshMode.FullRefresh,
            ReplaceAllImages = true,
            ReplaceAllMetadata = true
        };
        foreach (var child in folder.GetPhysicalFolders())
        {
            await child.RefreshMetadata(options, cancel).ConfigureAwait(false);
            await child.ValidateChildren(new Progress<double>(), options, true, false, cancel).ConfigureAwait(false);
        }

        if (_library.FindByPath(video, false) is { } item)
        {
            await item.RefreshMetadata(options, cancel).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ who may see the library

    /// <summary>
    /// Members who are only allowed some libraries would not see a new one. With "Let Every Member
    /// See It" on, the library is added to each such account's list; switched off (or when the
    /// library goes away) it is taken off again. Accounts that see every library are not touched.
    /// </summary>
    private async Task GrantAllAsync(Guid folderId, bool allow)
    {
        var changed = 0;
        foreach (var user in _users.GetUsers().ToList())
        {
            try
            {
                if (await GrantAsync(user, folderId, allow).ConfigureAwait(false))
                {
                    changed++;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "KwickWrapped: one account's library list could not be updated");
            }
        }

        if (changed > 0)
        {
            _log.LogInformation("KwickWrapped: the TV library was {What} {Count} account(s) that only see some libraries", allow ? "added for" : "taken off", changed);
        }
    }

    private async Task<bool> GrantAsync(User user, Guid folderId, bool allow)
    {
        if (user.HasPermission(PermissionKind.EnableAllFolders))
        {
            return false;
        }

        var have = user.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders);
        var has = Array.IndexOf(have, folderId) >= 0;
        if (allow == has)
        {
            return false;
        }

        user.SetPreference(PreferenceKind.EnabledFolders, allow ? have.Append(folderId).ToArray() : have.Where(id => id != folderId).ToArray());
        await _users.UpdateUserAsync(user).ConfigureAwait(false);
        return true;
    }

    private Guid? MyFolderId()
    {
        if (_itemId == Guid.Empty)
        {
            return null;
        }

        var mine = Mine(_tv.LibraryDir);
        return mine is not null && Guid.TryParse(mine.ItemId, out var id) ? id : null;
    }

    // ------------------------------------------------------------------ the files in the library folder

    private static string LibraryName(string? typed)
    {
        var name = (typed ?? string.Empty).Trim();
        foreach (var bad in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(bad.ToString(), string.Empty, StringComparison.Ordinal);
        }

        name = name.Trim().Trim('.');
        if (name.Length > 40)
        {
            name = name[..40].Trim();
        }

        return name.Length == 0 ? "KwickWrapped" : name;
    }

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }

        try
        {
            var left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
            var right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
            return string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    /// <summary>Is this the shared video Jellyfin is about to send? (Used by the playback filter.)</summary>
    public bool IsLibraryFile(string? path) => SamePath(path, _libraryFile);

    /// <summary>Copy a file in when it is missing or different. True when something changed.</summary>
    private static bool Place(string from, string to)
    {
        var source = new FileInfo(from);
        var target = new FileInfo(to);
        if (target.Exists && target.Length == source.Length && target.LastWriteTimeUtc == source.LastWriteTimeUtc)
        {
            return false;
        }

        File.Copy(from, to, true);
        File.SetLastWriteTimeUtc(to, source.LastWriteTimeUtc);
        return true;
    }

    private static bool PlaceOrRemove(string? from, string to)
    {
        if (from is not null)
        {
            return Place(from, to);
        }

        if (!File.Exists(to))
        {
            return false;
        }

        File.Delete(to);
        return true;
    }

    /// <summary>Remove everything from the library folder that does not belong to <paramref name="keepTitle"/> (null = everything).</summary>
    private void ClearLibraryDir(string libraryDir, string? keepTitle)
    {
        try
        {
            if (!Directory.Exists(libraryDir))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(libraryDir))
            {
                var name = Path.GetFileName(file);
                var keep = keepTitle is not null && (name.StartsWith(keepTitle + ".", StringComparison.Ordinal) || name.StartsWith(keepTitle + "-", StringComparison.Ordinal));
                if (!keep)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "KwickWrapped: the TV library folder could not be tidied");
        }
    }

    // ------------------------------------------------------------------ things that happen while Jellyfin runs

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => Queue(TimeSpan.FromSeconds(1));

    private void OnUserUpdated(object? sender, GenericEventArgs<User> e)
    {
        // An account whose library list was just changed (or a new account) should still see the recap.
        if (_itemId == Guid.Empty || Plugin.Instance?.Configuration.TvForEveryone == false || e.Argument is not { } user)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (MyFolderId() is { } folderId)
                {
                    await GrantAsync(user, folderId, true).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "KwickWrapped: an updated account could not be given the TV library");
            }
        });
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (_itemId == Guid.Empty || e.Item is null || e.Item.Id != _itemId || e.Users is null)
            {
                return;
            }

            foreach (var user in e.Users)
            {
                // Counted only for a member who was sent their own video; never for an administrator.
                if (ByUser(user.Id) is { Admin: false } member)
                {
                    _stats.Record(_year, member.UserId, member.Username, "tv", "open");
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KwickWrapped: a TV play could not be counted");
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (_itemId == Guid.Empty || e.Item is null || e.Item.Id != _itemId || e.Users is null)
            {
                return;
            }

            foreach (var user in e.Users)
            {
                if (ByUser(user.Id) is not { Admin: false } member)
                {
                    continue;
                }

                // "Finished" = they got to the last part of their own video (its length, not the shared one's).
                var length = _tv.Ticks(member.Path);
                if (length > 0 && (e.PlaybackPositionTicks ?? 0) >= length * 0.8)
                {
                    _stats.Record(_year, member.UserId, member.Username, "tv", "card", 1, 1, "end");
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KwickWrapped: the end of a TV play could not be counted");
        }
    }

    /// <summary>
    /// "Tell Members On Android TV": the first time a member's Android TV app connects after their
    /// recap is ready, it is sent one short on-screen message. Once per member per year.
    /// </summary>
    private void OnSessionStarted(object? sender, SessionEventArgs e)
    {
        var session = e.SessionInfo;
        if (_itemId == Guid.Empty || session is null || session.UserId == Guid.Empty || Plugin.Instance?.Configuration.TvTell != true)
        {
            return;
        }

        var client = session.Client ?? string.Empty;
        if (!client.Contains("Android TV", StringComparison.OrdinalIgnoreCase) && !client.Contains("AndroidTV", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // The app says what it can show, and starts listening, a moment after it connects.
                // Wait for both, so the one message is not spent on an app that cannot hear it yet.
                var ready = false;
                for (var i = 0; i < 10 && !ready; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(4), _stop.Token).ConfigureAwait(false);
                    ready = session.SupportedCommands.Contains(GeneralCommandType.DisplayMessage)
                        && session.SessionControllers.Any(c => c.IsSessionActive);
                }

                if (!ready || ByUser(session.UserId) is not { } member || !FirstTell(member.UserId))
                {
                    return;
                }

                var library = LibraryName(Plugin.Instance?.Configuration.TvLibraryName);
                await _sessions.SendMessageCommand(
                    null,
                    session.Id,
                    new MessageCommand
                    {
                        Header = "KwickWrapped",
                        Text = "Your " + _year.ToString(CultureInfo.InvariantCulture) + " recap is ready. Open the " + library + " library to watch it.",
                        TimeoutMs = 12000
                    },
                    _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // shutting down
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "KwickWrapped: the on-screen message could not be sent");
            }
        });
    }

    /// <summary>True the first time this member is told this year; remembered across restarts.</summary>
    private bool FirstTell(Guid userId)
    {
        var year = _year;
        var file = Path.Combine(_tv.YearDir(year), "told.txt");
        lock (_toldGate)
        {
            try
            {
                if (_told is null || _toldYear != year)
                {
                    _told = File.Exists(file) ? new HashSet<string>(File.ReadAllLines(file), StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                    _toldYear = year;
                }

                if (!_told.Add(userId.ToString("N")))
                {
                    return false;
                }

                Directory.CreateDirectory(_tv.YearDir(year));
                File.AppendAllLines(file, new[] { userId.ToString("N") });
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
