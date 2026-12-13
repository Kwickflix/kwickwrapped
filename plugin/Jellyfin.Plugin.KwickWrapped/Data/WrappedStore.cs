using System.Text;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Keeps the year's data file and answers "what is this member's Wrapped?".
/// There can be two files, both in Jellyfin's data folder (data/kwickwrapped/, NOT the plugins
/// folder: Jellyfin treats every folder under plugins/ as a plugin):
///   data.json    one that was uploaded (made by the tool from Tracearr)
///   built.json   one this plugin worked out itself from the plays it counted (1.2.0.0)
/// Which one members are shown is the "Source" setting: "upload", "count", or "auto" (the
/// uploaded one when there is one, else the plugin's own).
/// </summary>
public sealed class WrappedStore
{
    /// <summary>Largest data file accepted, in bytes.</summary>
    public const long MaxBytes = 40_000_000;

    private readonly string _dir;
    private readonly string _uploaded;
    private readonly string _built;
    private readonly ILogger<WrappedStore> _log;
    private readonly object _gate = new();
    private Loaded? _loaded;
    private DateTime _loadedStamp = DateTime.MinValue;
    private string _loadedFile = string.Empty;

    public WrappedStore(IApplicationPaths paths, ILogger<WrappedStore> log)
    {
        _dir = Path.Combine(paths.DataPath, "kwickwrapped");
        _uploaded = Path.Combine(_dir, "data.json");
        _built = Path.Combine(_dir, "built.json");
        _log = log;
    }

    /// <summary>What the "Source" setting says: "auto", "upload" or "count". The plugin's own setting unless a test sets it.</summary>
    public Func<string> Mode { get; set; } = () => Plugin.Instance?.Configuration.Source ?? "auto";

    /// <summary>Raised when a data file arrives, is worked out afresh, or is taken away (the TV videos follow it).</summary>
    public event Action? Changed;

    /// <summary>
    /// The whole year that is loaded, for making the TV videos: the shared parts, and every
    /// account's own part as JSON text under the name the file knows it by. Null when nothing is loaded.
    /// </summary>
    public WholeYear? All()
    {
        var d = Current();
        return d is null ? null : new WholeYear(d.Year, d.Through, d.Community, d.ByName);
    }

    /// <summary>Which year each of the two files is for, and how big it is: "upload" and "count". Missing files are left out.</summary>
    public List<(string Kind, int Year, long Bytes)> Files()
    {
        var found = new List<(string Kind, int Year, long Bytes)>();
        lock (_gate)
        {
            foreach (var (kind, file) in new[] { ("upload", _uploaded), ("count", _built) })
            {
                try
                {
                    if (File.Exists(file))
                    {
                        found.Add((kind, YearOf(file), new FileInfo(file).Length));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Not listed; nothing else depends on it.
                }
            }
        }

        return found;
    }

    /// <summary>Takes away whichever of the two files is for this year. True when something was removed.</summary>
    public bool RemoveYear(int year)
    {
        var removed = false;
        lock (_gate)
        {
            foreach (var file in new[] { _uploaded, _built })
            {
                try
                {
                    if (File.Exists(file) && YearOf(file) == year)
                    {
                        File.Delete(file);
                        removed = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.LogWarning(ex, "KwickWrapped: a data file could not be removed");
                }
            }

            if (removed)
            {
                _loaded = null;
                _loadedFile = string.Empty;
            }
        }

        if (removed)
        {
            _log.LogInformation("KwickWrapped: the data for {Year} was removed", year);
            Changed?.Invoke();
        }

        return removed;
    }

    /// <summary>The year a data file says it is for (0 when it cannot be told). Only the start of the file is read.</summary>
    private static int YearOf(string file)
    {
        try
        {
            var head = new char[4096];
            int got;
            using (var reader = new StreamReader(file, Encoding.UTF8))
            {
                got = reader.ReadBlock(head, 0, head.Length);
            }

            var m = System.Text.RegularExpressions.Regex.Match(new string(head, 0, got), "\"year\"\\s*:\\s*(\\d{4})\\b");
            if (m.Success)
            {
                return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }

            return Parse(File.ReadAllText(file, Encoding.UTF8).TrimStart('﻿')).Year;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or FormatException)
        {
            return 0;
        }
    }

    /// <summary>Where the numbers members see come from right now: "upload" or "count".</summary>
    public string Source()
    {
        var mode = (Mode() ?? string.Empty).Trim().ToLowerInvariant();
        return mode switch
        {
            "upload" => "upload",
            "count" => "count",
            _ => File.Exists(_uploaded) ? "upload" : "count"
        };
    }

    /// <summary>The whole file members are being shown from, for an administrator to download; null when there is none.</summary>
    public string? Whole()
    {
        lock (_gate)
        {
            var file = _file;
            try
            {
                return File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8).TrimStart('﻿') : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Puts a file this plugin worked out in place. Null when saved; else why not, in plain words.</summary>
    public string? SaveBuilt(string json)
    {
        try
        {
            Parse(json);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException or FormatException)
        {
            return "What was worked out could not be used: " + ex.Message;
        }

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_dir);
                var temp = _built + ".new";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _built, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Jellyfin could not save it (is its data folder full or read-only?).";
        }

        Changed?.Invoke();
        return null;
    }

    /// <summary>The file in use right now.</summary>
    private string _file => Source() == "upload" ? _uploaded : _built;

    /// <summary>What is loaded right now, for the dashboard page. Names no member.</summary>
    public string Status()
    {
        var d = Current();
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteBoolean("loaded", d is not null);
            // Where the numbers come from: an uploaded file, or this plugin's own count.
            w.WriteString("source", Source());
            var mode = (Mode() ?? string.Empty).Trim().ToLowerInvariant();
            w.WriteString("mode", mode is "upload" or "count" ? mode : "auto");
            w.WriteBoolean("hasUpload", File.Exists(_uploaded));
            if (File.Exists(_uploaded))
            {
                // When the uploaded file arrived, whether or not it is the one being shown.
                w.WriteString("uploadedAt", File.GetLastWriteTimeUtc(_uploaded).ToString("o"));
            }

            w.WriteBoolean("hasBuilt", File.Exists(_built));
            if (d is not null)
            {
                w.WriteNumber("year", d.Year);
                w.WriteString("server", d.Server);
                w.WriteString("through", d.Through);
                w.WriteString("built", d.Built);
                w.WriteNumber("accounts", d.ByName.Count);
                w.WriteNumber("fullWrapped", d.Full);
                w.WriteString("uploaded", _loadedStamp.ToString("o"));
                // What the data file itself says the name, site and community links are (the
                // settings page shows them as "used when the box is empty").
                w.WriteStartObject("host");
                foreach (var pair in d.Host)
                {
                    w.WriteString(pair.Key, pair.Value);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// The JSON the cards need for one member, or null when there is nothing for them.
    /// Matches on the Jellyfin user id first (survives a rename), then on the username.
    /// </summary>
    /// <param name="userId">The member's Jellyfin id.</param>
    /// <param name="username">The member's Jellyfin name.</param>
    /// <param name="brand">What the cards call the service.</param>
    /// <param name="site">The address printed on the saved picture.</param>
    /// <param name="more">
    /// More options for the cards (the community links, the share link). It is told the file's
    /// year and how a share link names this account (see <see cref="Share.Who"/>).
    /// </param>
    public string? For(Guid userId, string? username, string brand, string site, Func<int, string, IEnumerable<KeyValuePair<string, string>>>? more = null)
    {
        var d = Current();
        if (d is null)
        {
            return null;
        }

        string? me = null;
        if (userId != Guid.Empty)
        {
            d.ById.TryGetValue(userId.ToString("N"), out me);
        }

        var byId = me is not null;
        if (me is null && !string.IsNullOrWhiteSpace(username))
        {
            d.ByName.TryGetValue(username.Trim().ToLowerInvariant(), out me);
        }

        if (me is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteNumber("year", d.Year);
            w.WriteString("server", d.Server);
            w.WriteString("through", d.Through);
            w.WriteString("built", d.Built);
            w.WritePropertyName("community");
            w.WriteRawValue(d.Community ?? "null", true);
            w.WritePropertyName("me");
            w.WriteRawValue(me, true);
            w.WriteStartObject("options");
            w.WriteString("brand", brand);
            w.WriteString("site", site);
            if (more is not null)
            {
                foreach (var pair in more(d.Year, Share.Who(userId, username, byId)))
                {
                    w.WriteString(pair.Key, pair.Value);
                }
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The year of the file that is loaded, or null when nothing is.</summary>
    public int? Year() => Current()?.Year;

    /// <summary>
    /// What the data file says about the service itself: "brand", "site", "discord", "telegram"
    /// or "forum" (written by the tool from its config.json). Empty when the file does not say.
    /// </summary>
    public string Host(string key)
    {
        var d = Current();
        return d is not null && d.Host.TryGetValue(key, out var value) ? value : string.Empty;
    }

    /// <summary>The name of every account in the data file, the way the file spells it.</summary>
    public IReadOnlyCollection<string> Keys()
    {
        var d = Current();
        return d is null ? Array.Empty<string>() : d.ByName.Keys;
    }

    /// <summary>
    /// The name the data file knows this member by (its key in the file), or null when the file
    /// has nothing for them. Found the same way as <see cref="For"/>: by Jellyfin user id first,
    /// then by username. The TV videos are named from this.
    /// </summary>
    public string? KeyFor(Guid userId, string? username)
    {
        var d = Current();
        if (d is null)
        {
            return null;
        }

        if (userId != Guid.Empty && d.NameOfId.TryGetValue(userId.ToString("N"), out var byId))
        {
            return byId;
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            var name = username.Trim().ToLowerInvariant();
            if (d.ByName.ContainsKey(name))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// The loaded file's year when this member has a Wrapped in it, else null. Found the same way
    /// as <see cref="For"/>: by Jellyfin user id first, then by username.
    /// </summary>
    public int? YearFor(Guid userId, string? username)
    {
        var d = Current();
        if (d is null)
        {
            return null;
        }

        var found = userId != Guid.Empty && d.ById.ContainsKey(userId.ToString("N"));
        if (!found && !string.IsNullOrWhiteSpace(username))
        {
            found = d.ByName.ContainsKey(username.Trim().ToLowerInvariant());
        }

        return found ? d.Year : null;
    }

    /// <summary>Checks an uploaded file and, only if it is sound, puts it in place of the old one.</summary>
    /// <returns>Null when saved; otherwise a plain-words reason it was refused.</returns>
    public async Task<string?> SaveAsync(Stream body, CancellationToken cancel)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return "That file is too big to be a KwickWrapped data file.";
            }

            buffer.Write(chunk, 0, read);
        }

        var text = Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('﻿');
        Loaded parsed;
        try
        {
            parsed = Parse(text);
        }
        catch (InvalidDataException ex)
        {
            // Our own checks: the message is already in plain words.
            return "That is not a KwickWrapped data file: " + ex.Message;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return "That is not a KwickWrapped data file. Choose the file named kwickwrapped-YEAR-jellyfin.json.";
        }

        Directory.CreateDirectory(_dir);
        var temp = _uploaded + ".new";
        await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false), cancel).ConfigureAwait(false);
        lock (_gate)
        {
            File.Move(temp, _uploaded, true);
            // Read afresh next time: whether this file is the one in use depends on the Source setting.
            _loaded = null;
            _loadedFile = string.Empty;
        }

        _log.LogInformation("KwickWrapped: data file for {Year} saved, {Count} accounts", parsed.Year, parsed.ByName.Count);
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// Takes the uploaded file away, so that "auto" falls back to the year worked out here.
    /// The year worked out here is never touched by this.
    /// </summary>
    /// <returns>False when there was no uploaded file.</returns>
    public bool RemoveUploaded()
    {
        lock (_gate)
        {
            if (!File.Exists(_uploaded))
            {
                return false;
            }

            File.Delete(_uploaded);
            _loaded = null;
            _loadedFile = string.Empty;
        }

        _log.LogInformation("KwickWrapped: the uploaded data file was removed");
        Changed?.Invoke();
        return true;
    }

    private Loaded? Current()
    {
        lock (_gate)
        {
            try
            {
                var file = _file;
                if (!File.Exists(file))
                {
                    _loaded = null;
                    return null;
                }

                var stamp = File.GetLastWriteTimeUtc(file);
                if (_loaded is null || stamp != _loadedStamp || !string.Equals(file, _loadedFile, StringComparison.Ordinal))
                {
                    _loaded = Parse(File.ReadAllText(file, Encoding.UTF8).TrimStart('﻿'));
                    _loadedStamp = stamp;
                    _loadedFile = file;
                }
            }
            catch (Exception ex)
            {
                // A damaged file must never take Jellyfin pages down with it: behave as "nothing loaded".
                _log.LogWarning(ex, "KwickWrapped: the data file could not be read");
                _loaded = null;
            }

            return _loaded;
        }
    }

    /// <summary>
    /// Reads the file once and keeps each member's part as ready-made JSON text, so answering
    /// a member is a dictionary lookup and nothing is shared between requests.
    /// </summary>
    private static Loaded Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("the file is not a JSON object.");
        }

        if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1)
        {
            throw new InvalidDataException("it is not version 1.");
        }

        if (!root.TryGetProperty("year", out var y) || y.ValueKind != JsonValueKind.Number || y.GetInt32() < 2020 || y.GetInt32() > 2100)
        {
            throw new InvalidDataException("the year is missing.");
        }

        if (!root.TryGetProperty("users", out var users) || users.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("it has no accounts in it.");
        }

        var d = new Loaded
        {
            Year = y.GetInt32(),
            Server = Text(root, "server") ?? "Jellyfin",
            Through = Text(root, "through"),
            Built = Text(root, "built"),
            Community = root.TryGetProperty("community", out var c) && c.ValueKind == JsonValueKind.Object ? c.GetRawText() : null
        };
        if (root.TryGetProperty("host", out var host) && host.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in host.EnumerateObject())
            {
                // Short plain values only; anything else in there is ignored.
                if (pair.Value.ValueKind == JsonValueKind.String && pair.Name.Length <= 20 && pair.Value.GetString() is { Length: > 0 and <= 300 } said)
                {
                    d.Host[pair.Name] = said.Trim();
                }
            }
        }

        foreach (var pair in users.EnumerateObject())
        {
            if (pair.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var raw = pair.Value.GetRawText();
            var name = pair.Name.Trim().ToLowerInvariant();
            d.ByName[name] = raw;
            var uid = Text(pair.Value, "uid");
            if (!string.IsNullOrEmpty(uid) && Guid.TryParse(uid, out var id))
            {
                d.ById[id.ToString("N")] = raw;
                d.NameOfId[id.ToString("N")] = name;
            }

            if (pair.Value.TryGetProperty("enough", out var enough) && enough.ValueKind == JsonValueKind.True)
            {
                d.Full++;
            }
        }

        if (d.ByName.Count == 0)
        {
            throw new InvalidDataException("it has no accounts in it.");
        }

        return d;
    }

    private static string? Text(JsonElement parent, string name)
    {
        return parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private sealed class Loaded
    {
        public int Year { get; init; }

        public string Server { get; init; } = "Jellyfin";

        public string? Through { get; init; }

        public string? Built { get; init; }

        public string? Community { get; init; }

        public Dictionary<string, string> ByName { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> ById { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> NameOfId { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Host { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Full { get; set; }
    }
}

/// <summary>A whole loaded year, for making the TV videos.</summary>
/// <param name="Year">The year it is for.</param>
/// <param name="Through">The last day the numbers cover.</param>
/// <param name="Community">The whole server's part, as JSON text.</param>
/// <param name="ByName">Each account's own part as JSON text, under the name the file knows it by.</param>
public sealed record WholeYear(int Year, string? Through, string? Community, IReadOnlyDictionary<string, string> ByName);
