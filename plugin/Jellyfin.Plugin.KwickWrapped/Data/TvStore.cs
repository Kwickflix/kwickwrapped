using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Keeps the TV recap videos (added in 1.1.0.0). TV apps cannot show the cards, but every one of
/// them plays a plain video, so the tool makes each member a short recap video and they are
/// uploaded here. They live in Jellyfin's data folder:
///   data/kwickwrapped/tv/YEAR/NAME.mp4        one per member, named by <see cref="FileKey"/>
///   data/kwickwrapped/tv/YEAR/everyone.mp4    the video for anyone the plugin cannot tell apart
///   data/kwickwrapped/tv/YEAR/poster.jpg, backdrop.jpg   the pictures for the tile
///   data/kwickwrapped/tv/library/             what Jellyfin's own library points at (one video)
/// The members' videos are never inside the library folder, so Jellyfin never lists them.
/// </summary>
public sealed class TvStore
{
    /// <summary>The largest video accepted, in bytes (a 90 second recap is about 8 MB).</summary>
    public const long MaxVideoBytes = 120_000_000;

    /// <summary>The largest picture accepted, in bytes.</summary>
    public const long MaxPictureBytes = 6_000_000;

    /// <summary>The largest single piece of an upload, in bytes. The page sends half a megabyte at a time.</summary>
    public const int MaxPartBytes = 8_000_000;

    public const string EveryoneName = "everyone.mp4";
    public const string PosterName = "poster.jpg";
    public const string BackdropName = "backdrop.jpg";

    private readonly string _root;
    private readonly ILogger<TvStore> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime Stamp, long Length, long Ticks)> _lengths = new(StringComparer.OrdinalIgnoreCase);

    public TvStore(IApplicationPaths paths, ILogger<TvStore> log)
    {
        _root = Path.Combine(paths.DataPath, "kwickwrapped", "tv");
        _log = log;
    }

    /// <summary>The folder Jellyfin's "KwickWrapped" library points at. It only ever holds the one shared video and its pictures.</summary>
    public string LibraryDir => Path.Combine(_root, "library");

    /// <summary>
    /// The file name (without ".mp4") of a member's video: 32 letters and numbers worked out from
    /// the name the data file knows them by. The tool (make_videos.py) uses the same rule, so the
    /// files it makes are found here. A name is never written into a file name.
    /// </summary>
    public static string FileKey(string nameKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("kww-tv|" + nameKey.Trim().ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    /// <summary>Only the file names the tool makes are ever accepted or opened.</summary>
    public static bool GoodName(string? name)
    {
        return name is EveryoneName or PosterName or BackdropName || IsMemberName(name);
    }

    public string YearDir(int year) => Path.Combine(_root, year.ToString(CultureInfo.InvariantCulture));

    /// <summary>The finished files for a year: name and size. Half-uploaded files are not listed.</summary>
    public Dictionary<string, long> Files(int year)
    {
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            var dir = YearDir(year);
            if (Directory.Exists(dir))
            {
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
                {
                    if (GoodName(file.Name))
                    {
                        found[file.Name] = file.Length;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "KwickWrapped: the TV videos could not be listed");
        }

        return found;
    }

    /// <summary>The path of a member's video for the year, or null when there is none.</summary>
    public string? VideoFor(int year, string? nameKey)
    {
        return string.IsNullOrWhiteSpace(nameKey) ? null : Existing(year, FileKey(nameKey) + ".mp4");
    }

    public string? Everyone(int year) => Existing(year, EveryoneName);

    public string? Poster(int year) => Existing(year, PosterName);

    public string? Backdrop(int year) => Existing(year, BackdropName);

    /// <summary>How long a video runs, in Jellyfin's ticks (ten million a second). 0 when it cannot be read.</summary>
    public long Ticks(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return 0;
            }

            lock (_gate)
            {
                if (_lengths.TryGetValue(path, out var known) && known.Stamp == info.LastWriteTimeUtc && known.Length == info.Length)
                {
                    return known.Ticks;
                }
            }

            var ticks = Mp4Ticks(path) ?? 0;
            lock (_gate)
            {
                if (_lengths.Count > 5000)
                {
                    _lengths.Clear();
                }

                _lengths[path] = (info.LastWriteTimeUtc, info.Length, ticks);
            }

            return ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Take one piece of an uploaded file. Pieces arrive in order; the last one completes the file,
    /// which is checked and only then put in place of any older copy.
    /// </summary>
    /// <returns>
    /// "more" (send the next piece), "done" (the file is in place), "restart" (the pieces got out of
    /// step: send this file again from the start) or "refused" with a plain-words reason.
    /// </returns>
    public async Task<(string State, string? Problem)> PartAsync(int year, string? name, long at, long size, Stream body, CancellationToken cancel)
    {
        if (!GoodName(name))
        {
            return ("refused", "That is not a file the KwickWrapped tool makes. Choose the files inside its out/tv/YEAR folder.");
        }

        var limit = name!.EndsWith(".jpg", StringComparison.Ordinal) ? MaxPictureBytes : MaxVideoBytes;
        if (size < 1 || size > limit || at < 0 || at >= size)
        {
            return ("refused", "That file is too big, or empty.");
        }

        var dir = YearDir(year);
        var incoming = Path.Combine(dir, ".incoming");
        Directory.CreateDirectory(incoming);
        var part = Path.Combine(incoming, name + ".part");
        long have = at == 0 || !File.Exists(part) ? 0 : new FileInfo(part).Length;
        if (at != have)
        {
            return ("restart", null);
        }

        long wrote = 0;
        var tooMuch = false;
        await using (var file = new FileStream(part, at == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 81920, true))
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
            {
                wrote += read;
                if (wrote > MaxPartBytes || at + wrote > size)
                {
                    tooMuch = true;
                    break;
                }

                await file.WriteAsync(chunk.AsMemory(0, read), cancel).ConfigureAwait(false);
            }
        }

        if (tooMuch)
        {
            TryDelete(part);
            return ("refused", "More was sent than the file's size.");
        }

        if (at + wrote < size)
        {
            return wrote == 0 ? ("restart", null) : ("more", null);
        }

        // The whole file is here. Make sure it is what it says before it replaces anything.
        var problem = name.EndsWith(".jpg", StringComparison.Ordinal) ? CheckJpeg(part) : CheckMp4(part);
        if (problem is not null)
        {
            TryDelete(part);
            return ("refused", problem);
        }

        var final = Path.Combine(dir, name);
        File.Move(part, final, true);
        lock (_gate)
        {
            _lengths.Remove(final);
        }

        return ("done", null);
    }

    /// <summary>Where the video maker keeps a video while it is being made (inside the year's own folder).</summary>
    public string MakingDir(int year) => Path.Combine(YearDir(year), ".making");

    /// <summary>
    /// What each of a year's videos was made from: file name to a fingerprint of the numbers and
    /// the look. A video whose fingerprint no longer matches is made again. No names are in it.
    /// </summary>
    public Dictionary<string, string> Made(int year)
    {
        lock (_gate)
        {
            return ReadMade(year);
        }
    }

    /// <summary>Note what one video was made from.</summary>
    public void SetMade(int year, string name, string stamp)
    {
        lock (_gate)
        {
            try
            {
                var made = ReadMade(year);
                made[name] = stamp;
                Directory.CreateDirectory(YearDir(year));
                var file = Path.Combine(YearDir(year), "made.json");
                File.WriteAllText(file + ".new", System.Text.Json.JsonSerializer.Serialize(made), new UTF8Encoding(false));
                File.Move(file + ".new", file, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogDebug(ex, "KwickWrapped: the list of made videos could not be saved");
            }
        }
    }

    /// <summary>Forget what a year's videos were made from, so every one of them counts as "not made yet".</summary>
    public void ClearMade(int year)
    {
        lock (_gate)
        {
            TryDelete(Path.Combine(YearDir(year), "made.json"));
        }
    }

    /// <summary>How much room each year's videos take: how many videos, and the bytes of everything in the year's folder.</summary>
    public Dictionary<int, (int Videos, long Bytes)> Sizes()
    {
        var sizes = new Dictionary<int, (int Videos, long Bytes)>();
        try
        {
            if (!Directory.Exists(_root))
            {
                return sizes;
            }

            foreach (var dir in new DirectoryInfo(_root).EnumerateDirectories())
            {
                if (!int.TryParse(dir.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
                {
                    continue;
                }

                var videos = 0;
                long bytes = 0;
                foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    bytes += file.Length;
                    if (file.DirectoryName == dir.FullName && file.Name.EndsWith(".mp4", StringComparison.Ordinal) && GoodName(file.Name))
                    {
                        videos++;
                    }
                }

                sizes[year] = (videos, bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogDebug(ex, "KwickWrapped: the TV videos could not be sized");
        }

        return sizes;
    }

    /// <summary>Remove one finished file of a year (a video of an account that is gone).</summary>
    public void Remove(int year, string name)
    {
        if (GoodName(name))
        {
            TryDelete(Path.Combine(YearDir(year), name));
        }
    }

    private Dictionary<string, string> ReadMade(int year)
    {
        try
        {
            var file = Path.Combine(YearDir(year), "made.json");
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file, Encoding.UTF8))
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Unreadable: every video simply counts as "not made yet".
        }

        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>Remove a year's videos (the library's own copy is dealt with by the TV service).</summary>
    public void Clear(int year)
    {
        TryDeleteDir(YearDir(year));
        lock (_gate)
        {
            _lengths.Clear();
        }
    }

    /// <summary>Remove the videos of every year but this one, and any half-finished upload older than a day.</summary>
    public void Prune(int keepYear)
    {
        try
        {
            if (!Directory.Exists(_root))
            {
                return;
            }

            foreach (var dir in new DirectoryInfo(_root).EnumerateDirectories())
            {
                if (int.TryParse(dir.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year != keepYear)
                {
                    TryDeleteDir(dir.FullName);
                }
            }

            var incoming = new DirectoryInfo(Path.Combine(YearDir(keepYear), ".incoming"));
            if (incoming.Exists)
            {
                foreach (var file in incoming.EnumerateFiles("*.part"))
                {
                    if (DateTime.UtcNow - file.LastWriteTimeUtc > TimeSpan.FromDays(1))
                    {
                        TryDelete(file.FullName);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "KwickWrapped: old TV videos could not be cleared");
        }
    }

    /// <summary>
    /// How long an MP4 file runs, read from its own header (the "mvhd" box), in ticks. Null when
    /// the file is not an MP4 or its length cannot be found.
    /// </summary>
    public static long? Mp4Ticks(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[16];
            long pos = 0, end = file.Length;
            var first = true;
            while (pos + 8 <= end)
            {
                file.Position = pos;
                var got = file.ReadAtLeast(head, 8, false);
                if (got < 8)
                {
                    return null;
                }

                long size = BinaryPrimitives.ReadUInt32BigEndian(head);
                var type = Encoding.ASCII.GetString(head, 4, 4);
                long header = 8;
                if (size == 1)
                {
                    if (got < 16)
                    {
                        return null;
                    }

                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(8));
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }

                if (size < header || pos + size > end || (first && type != "ftyp"))
                {
                    return null;
                }

                first = false;
                if (type == "moov")
                {
                    return MovieTicks(file, pos + header, pos + size);
                }

                pos += size;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // falls through to "cannot tell"
        }

        return null;
    }

    private static long? MovieTicks(FileStream file, long from, long to)
    {
        var head = new byte[8];
        var pos = from;
        while (pos + 8 <= to)
        {
            file.Position = pos;
            if (file.ReadAtLeast(head, 8, false) < 8)
            {
                return null;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size < 8 || pos + size > to)
            {
                return null;
            }

            if (Encoding.ASCII.GetString(head, 4, 4) == "mvhd")
            {
                var body = new byte[32];
                var got = file.ReadAtLeast(body, (int)Math.Min(32, size - 8), false);
                if (got < 20)
                {
                    return null;
                }

                long scale, length;
                if (body[0] == 1)
                {
                    if (got < 32)
                    {
                        return null;
                    }

                    scale = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(20));
                    length = (long)BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(24));
                }
                else
                {
                    scale = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(12));
                    length = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16));
                }

                if (scale <= 0 || length <= 0)
                {
                    return null;
                }

                var ticks = (long)(length * 10_000_000.0 / scale);
                // A recap runs from a few seconds to a few minutes; anything else is not one.
                return ticks is >= 10_000_000 and <= 36_000_000_000 ? ticks : null;
            }

            pos += size;
        }

        return null;
    }

    private static bool IsMemberName(string? name)
    {
        return name is { Length: 36 } && name.EndsWith(".mp4", StringComparison.Ordinal)
            && name.AsSpan(0, 32).IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    private static string? CheckMp4(string path)
    {
        return Mp4Ticks(path) is null ? "That is not a video the KwickWrapped tool made (it is not an MP4 it can read)." : null;
    }

    private static string? CheckJpeg(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[3];
            return file.ReadAtLeast(head, 3, false) == 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF
                ? null
                : "That picture is not a JPEG.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "That picture could not be read.";
        }
    }

    private string? Existing(int year, string name)
    {
        var path = Path.Combine(YearDir(year), name);
        return File.Exists(path) ? path : null;
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogDebug(ex, "KwickWrapped: could not remove {Path}", path);
        }
    }

    private void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "KwickWrapped: could not remove {Path}", path);
        }
    }
}
