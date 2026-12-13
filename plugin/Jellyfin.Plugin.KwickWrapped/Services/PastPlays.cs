using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.KwickWrapped.Data;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// The part of the year from BEFORE this plugin was installed (added in 1.2.0.0). The plugin can
/// only count what happens while it is running, so for the months before that it looks at what
/// this Jellyfin server already holds, in this order:
///
///   1. The Playback Reporting plugin's own record, if that plugin has been running here. It is
///      a proper play-by-play history (who, what, when, how long, which app).
///   2. Jellyfin's own memory. Jellyfin remembers, for each member and each thing, the LAST time
///      it was played and whether it was finished. That is rougher: a second viewing is not
///      there, the length watched is taken to be the whole thing, and the kind of device is not
///      known. It is still enough for a fair first year.
///
/// Nothing here changes anything on the server; both are only read.
/// </summary>
public sealed class PastPlays
{
    /// <summary>Playback Reporting's name for an episode: "Show - s01e02 - Episode Name".</summary>
    private static readonly Regex EpisodeName = new(@"^(?<show>.+) - s(?<s>\d+)e(?<e>\d+) - (?<name>.*)$", RegexOptions.CultureInvariant);

    private readonly IApplicationPaths _paths;
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly ILogger<PastPlays> _log;

    public PastPlays(IApplicationPaths paths, ILibraryManager library, IUserManager users, IUserDataManager userData, ILogger<PastPlays> log)
    {
        _paths = paths;
        _library = library;
        _users = users;
        _userData = userData;
        _log = log;
    }

    /// <summary>Where the Playback Reporting plugin keeps its record on this server.</summary>
    public string ReportingFile => Path.Combine(_paths.DataPath, "playback_reporting.db");

    /// <summary>True when the Playback Reporting plugin has left a record on this server.</summary>
    public bool HasReporting => File.Exists(ReportingFile);

    /// <summary>
    /// The plays of <paramref name="year"/> from before <paramref name="before"/> (the moment this
    /// plugin began counting). Says where they came from: "reporting", "memory" or "none".
    /// </summary>
    public (string Source, List<Play> Plays, string Note) Gather(int year, DateTime before, IProgress<double>? progress, CancellationToken cancel)
    {
        // Counting began before the year did: there is no "before" to fill in.
        if (before <= new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-1))
        {
            return ("none", new List<Play>(), "This plugin was already counting when the year began.");
        }

        if (HasReporting)
        {
            try
            {
                var plays = FromReporting(year, before, cancel);
                if (plays.Count > 0)
                {
                    return ("reporting", plays, string.Empty);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "KwickWrapped: the Playback Reporting plugin's record could not be read; using Jellyfin's own memory instead");
            }
        }

        return ("memory", FromMemory(year, before, progress, cancel), string.Empty);
    }

    /// <summary>
    /// One row of the Playback Reporting plugin's record as a play, or null when it is not a
    /// movie, an episode or a track. The item is looked up in the library for the details that
    /// record does not keep; if it has since been deleted, the name the record kept is used.
    /// </summary>
    public static Play? FromReportingRow(string? created, string? userId, string? itemId, string? itemType, string? itemName, string? client, string? device, long seconds, Func<Guid, BaseItem?> item, Func<Guid, string?> userName)
    {
        if (string.IsNullOrWhiteSpace(created) || string.IsNullOrWhiteSpace(userId) || seconds <= 0
            || !DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
        {
            return null;
        }

        // That plugin writes the server's local time with nothing to say so; a stamp that does
        // say (a Z or an offset) is taken at its word.
        var start = when.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(when, DateTimeKind.Local).ToUniversalTime() : when.ToUniversalTime();
        var uid = Guid.TryParse(userId, out var user) ? user.ToString("N", CultureInfo.InvariantCulture) : userId.Trim().ToLowerInvariant();
        var play = new Play
        {
            Start = start,
            UserId = uid,
            Name = (Guid.TryParse(userId, out var u2) ? userName(u2) : null) ?? string.Empty,
            Ms = seconds * 1000,
            Client = client,
            Device = device,
            Id = "pr:" + created + "|" + uid + "|" + itemId
        };

        var found = Guid.TryParse(itemId, out var id) ? item(id) : null;
        if (found is not null)
        {
            return PlayRecorder.Describe(found, play) ? play : null;
        }

        // The item is gone from the library: go by what the record kept.
        var name = (itemName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return null;
        }

        switch ((itemType ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "episode":
                play.Kind = 'e';
                var m = EpisodeName.Match(name);
                if (m.Success)
                {
                    play.Title = m.Groups["show"].Value.Trim();
                    play.Episode = m.Groups["name"].Value.Trim();
                    play.Season = int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
                    play.Number = int.Parse(m.Groups["e"].Value, CultureInfo.InvariantCulture);
                }
                else
                {
                    play.Title = name;
                }

                break;
            case "movie":
                play.Kind = 'm';
                play.Title = name;
                break;
            case "audio":
                play.Kind = 't';
                // "Artist - Track (Album)"
                var cut = name.IndexOf(" - ", StringComparison.Ordinal);
                play.Title = cut > 0 ? name[..cut].Trim() : name;
                break;
            default:
                return null;
        }

        return play.Title.Length > 0 ? play : null;
    }

    /// <summary>
    /// Turns "the last time each thing was played" into plays. A thing that was finished counts
    /// for its whole length, an unfinished one for how far they got. Nobody can have watched more
    /// than the time that went by before the next thing they played, so a play is cut to that:
    /// a whole season ticked off as "played" in one go then counts as one episode, not sixty.
    /// </summary>
    public static List<Play> FromMarks(IEnumerable<Play> marks)
    {
        var plays = new List<Play>();
        foreach (var mine in marks.GroupBy(p => p.Who, StringComparer.Ordinal))
        {
            var inOrder = mine.OrderBy(p => p.Start).ToList();
            for (var i = 0; i < inOrder.Count; i++)
            {
                var play = inOrder[i];
                if (i + 1 < inOrder.Count)
                {
                    play.Ms = Math.Min(play.Ms, (long)(inOrder[i + 1].Start - play.Start).TotalMilliseconds);
                }

                if (play.Ms > 0)
                {
                    plays.Add(play);
                }
            }
        }

        return plays;
    }

    private List<Play> FromReporting(int year, DateTime before, CancellationToken cancel)
    {
        var plays = new List<Play>();
        using var connection = OpenSqlite(ReportingFile);
        if (connection is null)
        {
            return plays;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DateCreated, UserId, ItemId, ItemType, ItemName, ClientName, DeviceName, PlayDuration FROM PlaybackActivity WHERE DateCreated >= @from AND DateCreated < @to";
        AddText(command, "@from", (year - 1).ToString(CultureInfo.InvariantCulture) + "-12-31");
        AddText(command, "@to", (year + 1).ToString(CultureInfo.InvariantCulture) + "-01-02");
        var names = new Dictionary<Guid, string?>();
        var items = new Dictionary<Guid, BaseItem?>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            cancel.ThrowIfCancellationRequested();
            var play = FromReportingRow(
                Cell(reader, 0),
                Cell(reader, 1),
                Cell(reader, 2),
                Cell(reader, 3),
                Cell(reader, 4),
                Cell(reader, 5),
                Cell(reader, 6),
                reader.IsDBNull(7) ? 0 : Convert.ToInt64(reader.GetValue(7), CultureInfo.InvariantCulture),
                id =>
                {
                    if (!items.TryGetValue(id, out var found))
                    {
                        found = _library.GetItemById(id);
                        items[id] = found;
                    }

                    return found;
                },
                id =>
                {
                    if (!names.TryGetValue(id, out var name))
                    {
                        name = _users.GetUserById(id)?.Username;
                        names[id] = name;
                    }

                    return name;
                });
            if (play is not null && play.Start < before)
            {
                plays.Add(play);
            }
        }

        return plays;
    }

    private List<Play> FromMemory(int year, DateTime before, IProgress<double>? progress, CancellationToken cancel)
    {
        var from = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-1);
        var to = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(1);
        var marks = new List<Play>();
        var users = (_users.GetUsers() ?? Enumerable.Empty<Jellyfin.Database.Implementations.Entities.User>()).ToList();
        for (var n = 0; n < users.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            var user = users[n];
            var uid = user.Id.ToString("N", CultureInfo.InvariantCulture);
            var seen = new HashSet<Guid>();
            try
            {
                // Finished things, then things started and not finished.
                foreach (var finished in new[] { true, false })
                {
                    var query = new InternalItemsQuery(user)
                    {
                        IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
                        Recursive = true,
                        IsPlayed = finished ? true : null,
                        IsResumable = finished ? null : true
                    };
                    foreach (var item in _library.GetItemList(query))
                    {
                        if (!seen.Add(item.Id))
                        {
                            continue;
                        }

                        var data = _userData.GetUserData(user, item);
                        if (data?.LastPlayedDate is not { } last)
                        {
                            continue;
                        }

                        var start = last.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(last, DateTimeKind.Utc) : last.ToUniversalTime();
                        if (start < from || start >= to || start >= before)
                        {
                            continue;
                        }

                        var play = new Play { Start = start, UserId = uid, Name = user.Username ?? string.Empty };
                        if (!PlayRecorder.Describe(item, play))
                        {
                            continue;
                        }

                        play.Ms = data.Played ? play.Runtime : data.PlaybackPositionTicks / TimeSpan.TicksPerMillisecond;
                        play.Id = "mem:" + uid + "|" + item.Id.ToString("N", CultureInfo.InvariantCulture);
                        marks.Add(play);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "KwickWrapped: one account's history could not be read from Jellyfin's memory");
            }

            progress?.Report((n + 1.0) / users.Count);
        }

        return FromMarks(marks);
    }

    /// <summary>
    /// Opens a SQLite file for reading with the database part Jellyfin itself runs on, so the
    /// plugin carries no database code of its own. Null when that part cannot be found.
    /// </summary>
    private DbConnection? OpenSqlite(string file)
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, "Microsoft.Data.Sqlite", StringComparison.Ordinal));
        try
        {
            assembly ??= System.Reflection.Assembly.Load(new System.Reflection.AssemblyName("Microsoft.Data.Sqlite"));
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            _log.LogDebug(ex, "KwickWrapped: Jellyfin's database part was not found");
        }

        var type = assembly?.GetType("Microsoft.Data.Sqlite.SqliteConnection");
        if (type is null)
        {
            return null;
        }

        var text = new DbConnectionStringBuilder { ["Data Source"] = file, ["Mode"] = "ReadOnly" }.ConnectionString;
        if (Activator.CreateInstance(type, text) is not DbConnection connection)
        {
            return null;
        }

        connection.Open();
        return connection;
    }

    private static void AddText(DbCommand command, string name, string value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }

    private static string? Cell(DbDataReader reader, int column)
    {
        return reader.IsDBNull(column) ? null : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture);
    }
}
