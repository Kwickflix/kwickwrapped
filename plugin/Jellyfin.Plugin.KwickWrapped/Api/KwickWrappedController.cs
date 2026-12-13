using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.KwickWrapped.Data;
using Jellyfin.Plugin.KwickWrapped.Services;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.KwickWrapped.Api;

/// <summary>
/// The plugin's web addresses, all under /KwickWrapped:
///   GET  /KwickWrapped/Web/      the member page (the page itself holds no data, so it needs no sign-in)
///   GET  /KwickWrapped/Me        the signed-in member's own Wrapped (sign-in required)
///   GET  /KwickWrapped/Status    what is loaded (administrators only)
///   POST /KwickWrapped/Data      upload this year's data file (administrators only)
///   GET  /KwickWrapped/Data      download the data file in use (administrators only)
///   DELETE /KwickWrapped/Data    take the uploaded file away again (administrators only)
///   GET  /KwickWrapped/Count/Status  where the plugin's own counting stands (administrators only)
///   POST /KwickWrapped/Count/Build   work the year out now from the plays counted here (administrators only)
///   POST /KwickWrapped/Event     the cards saying what the signed-in member did (opened, how far, saved)
///   GET  /KwickWrapped/Stats     how many members have looked, and the Stats Key (administrators only)
///   GET  /KwickWrapped/StatsFeed the counts for a companion site's page (needs the Stats Key, no sign-in)
///   GET  /KwickWrapped/Tv/Status where the TV recap stands and which videos are in (administrators only)
///   POST /KwickWrapped/Tv/Part   one piece of a recap video being uploaded (administrators only)
///   POST /KwickWrapped/Tv/Apply  bring the TV library in line with the settings now (administrators only)
///   DELETE /KwickWrapped/Tv      remove this year's recap videos (administrators only)
///   POST /KwickWrapped/Tv/Make   make the recap videos on this server now (administrators only)
///   POST /KwickWrapped/Tv/Make/Stop  stop making them part way (administrators only)
///   GET  /KwickWrapped/Storage   how much room each year takes on the server (administrators only)
///   DELETE /KwickWrapped/Storage/{year}  delete a year's videos, or everything kept for it (administrators only)
/// Jellyfin has no "sign-in required by default" rule, so every address that returns data
/// says so itself with [Authorize].
/// </summary>
[ApiController]
[Route("KwickWrapped")]
public class KwickWrappedController : ControllerBase
{
    private static readonly Dictionary<string, (string Resource, string Type)> WebFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = ("Web.index.html", "text/html; charset=utf-8"),
        ["index.html"] = ("Web.index.html", "text/html; charset=utf-8"),
        ["inject.js"] = ("Web.inject.js", "text/javascript; charset=utf-8"),
        ["kwickwrapped.js"] = ("Web.kwickwrapped.js", "text/javascript; charset=utf-8"),
        ["kwickwrapped.css"] = ("Web.kwickwrapped.css", "text/css; charset=utf-8")
    };

    // A stamp that changes with every build of the plugin. Browsers check it each time, so nobody
    // keeps the old cards after the plugin is updated (found on the test Jellyfin 2026-12-12:
    // with a one-hour cache the browser went on showing the previous build's cards).
    private static readonly Microsoft.Net.Http.Headers.EntityTagHeaderValue BuildTag =
        new("\"" + typeof(Plugin).Module.ModuleVersionId.ToString("N") + "\"");

    private readonly WrappedStore _store;
    private readonly StatsStore _stats;
    private readonly IUserManager _users;
    private readonly TvStore _tv;
    private readonly TvService _tvService;
    private readonly IServerApplicationHost _host;
    private readonly BuildService _build;
    private readonly VideoMaker _videos;
    private readonly PlayStore _plays;

    public KwickWrappedController(WrappedStore store, StatsStore stats, IUserManager users, TvStore tv, TvService tvService, IServerApplicationHost host, BuildService build, VideoMaker videos, PlayStore plays)
    {
        _videos = videos;
        _plays = plays;
        _store = store;
        _stats = stats;
        _users = users;
        _tv = tv;
        _tvService = tvService;
        _host = host;
        _build = build;
    }

    /// <summary>Where this plugin's own counting stands (counts and dates only).</summary>
    [HttpGet("Count/Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetCountStatus()
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(_build.Status());
    }

    /// <summary>
    /// Work the year out now from the plays counted here. It carries on in the background; the
    /// page asks Count/Status how it is going. "past=again" also looks afresh at what was watched
    /// before the plugin was installed.
    /// </summary>
    [HttpPost("Count/Build")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult PostCountBuild([FromQuery] int year, [FromQuery] string? past)
    {
        var zone = BuildService.Zone(Plugin.Instance?.Configuration, out _);
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        if (year == 0)
        {
            year = BuildService.SeasonYear(now);
        }

        if (year < 2020 || year > now.Year)
        {
            return BadRequest(new { message = "That year cannot be worked out." });
        }

        if (!_build.Start(year, string.Equals(past, "again", StringComparison.OrdinalIgnoreCase)))
        {
            return BadRequest(new { message = "It is already being worked out. Give it a moment." });
        }

        Response.Headers.CacheControl = "no-store";
        return new JsonResult(_build.Status());
    }

    /// <summary>
    /// The whole data file members are being shown from, for an administrator to keep or to
    /// make the TV recap videos from with the tool. It holds every account's numbers.
    /// </summary>
    [HttpGet("Data")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Download()
    {
        var text = _store.Whole();
        if (text is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return File(Encoding.UTF8.GetBytes(text), "application/json", "kwickwrapped-" + (_store.Year() ?? 0) + "-jellyfin.json");
    }

    [HttpGet("Me")]
    [Authorize]
    public ActionResult GetMine()
    {
        var id = CallerId();
        if (id is null)
        {
            // An API key signs in as "administrator with no user": there is no "me" to show.
            return Unauthorized();
        }

        var user = _users.GetUserById(id.Value);
        var config = Plugin.Instance?.Configuration;
        // The name, the address and the community links: the settings page first, then what the
        // data file carries, then (for the name) this Jellyfin server's own name.
        var site = Names.Site(config, _store);
        // What the Share panel needs: the community links, and the member's own share link on the
        // companion site (if there is one). The link names the account the way the data file does
        // (its Jellyfin id, or its name when the file has no id for it), so that site finds the
        // same account. Never for an administrator (whose looks are not counted either), and only
        // once that site has shown it holds the Stats Key.
        var link = !User.IsInRole("Administrator") && config?.ShopLinked == true;
        var json = _store.For(id.Value, user?.Username, Names.Brand(config, _store, _host), site, (year, who) => new[]
        {
            new KeyValuePair<string, string>("discord", Names.Community("discord", config, _store)),
            new KeyValuePair<string, string>("telegram", Names.Community("telegram", config, _store)),
            new KeyValuePair<string, string>("forum", Names.Community("forum", config, _store)),
            new KeyValuePair<string, string>("shareLink", link ? Share.LinkFor(site, config?.StatsKey, year, who) : string.Empty)
        });
        if (json is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return Content(json, "application/json; charset=utf-8");
    }

    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetStatus()
    {
        Response.Headers.CacheControl = "no-store";
        return Content(_store.Status(), "application/json; charset=utf-8");
    }

    [HttpPost("Data")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(WrappedStore.MaxBytes)]
    public async Task<ActionResult> Upload(CancellationToken cancel)
    {
        var problem = await _store.SaveAsync(Request.Body, cancel).ConfigureAwait(false);
        if (problem is not null)
        {
            return BadRequest(new { message = problem });
        }

        // A new file can be for a new year: have the TV library catch up.
        _tvService.Queue(TimeSpan.FromSeconds(1));
        return Content(_store.Status(), "application/json; charset=utf-8");
    }

    /// <summary>
    /// Takes the uploaded file away. With the source left on automatic, members are then shown
    /// the year worked out on this server (once it has been worked out).
    /// </summary>
    [HttpDelete("Data")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult RemoveUpload()
    {
        _store.RemoveUploaded();
        _tvService.Queue(TimeSpan.FromSeconds(1));
        Response.Headers.CacheControl = "no-store";
        return Content(_store.Status(), "application/json; charset=utf-8");
    }

    /// <summary>
    /// The cards saying what the signed-in member just did: {"e":"open"}, {"e":"card","i":5,"of":14,
    /// "id":"movies"}, {"e":"replay"}, {"e":"save"} or {"e":"shared"}. Counted against the caller's own
    /// account and nobody else's. An administrator is never counted, so testing does not bend the
    /// numbers. It always answers the same empty reply, counted or not.
    /// </summary>
    [HttpPost("Event")]
    [Authorize]
    [RequestSizeLimit(2048)]
    public async Task<ActionResult> PostEvent(CancellationToken cancel)
    {
        var id = CallerId();
        if (id is null || User.IsInRole("Administrator"))
        {
            return NoContent();
        }

        string what;
        int card = 0, cards = 0;
        string? cardId = null;
        string? to = null;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[1024];
            int read;
            while ((read = await Request.Body.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > 2048)
                {
                    return NoContent();
                }

                buffer.Write(chunk, 0, read);
            }

            using var doc = JsonDocument.Parse(buffer.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("e", out var e) || e.ValueKind != JsonValueKind.String)
            {
                return NoContent();
            }

            what = e.GetString() ?? string.Empty;
            if (root.TryGetProperty("i", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetInt32(out var iv))
            {
                card = iv;
            }

            if (root.TryGetProperty("of", out var of) && of.ValueKind == JsonValueKind.Number && of.TryGetInt32(out var ov))
            {
                cards = ov;
            }

            if (root.TryGetProperty("id", out var c) && c.ValueKind == JsonValueKind.String)
            {
                cardId = c.GetString();
            }

            // Where a share went ("discord", "link" ...), when the cards say.
            if (root.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.String)
            {
                to = t.GetString();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or BadHttpRequestException)
        {
            return NoContent();
        }

        var user = _users.GetUserById(id.Value);
        // Only a member who has a Wrapped can have looked at one.
        var year = _store.YearFor(id.Value, user?.Username);
        if (year is not null)
        {
            _stats.Record(year.Value, id.Value, user?.Username, "web", what, card, cards, cardId, to);
        }

        return NoContent();
    }

    /// <summary>For the dashboard page: how many accounts have looked, and the key a companion site needs.</summary>
    [HttpGet("Stats")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetStats()
    {
        Response.Headers.CacheControl = "no-store";
        var year = _store.Year();
        var t = year is null ? default : _stats.Totals(year.Value);
        return new JsonResult(new
        {
            key = Plugin.Instance?.StatsKey() ?? string.Empty,
            loaded = year is not null,
            year = year ?? 0,
            viewers = t.Viewers,
            finished = t.Finished,
            saved = t.Saved,
            shared = t.Shared,
            tv = t.Tv,
            // Has a companion site read these counts with the key yet? (Share links are handed out only after.)
            shop = Plugin.Instance?.Configuration.ShopLinked ?? false,
            // What the cards use right now, so the settings page can show it beside an empty box.
            brand = Names.Brand(Plugin.Instance?.Configuration, _store, _host),
            site = Names.Site(Plugin.Instance?.Configuration, _store)
        });
    }

    /// <summary>Where the TV recap stands, and which videos are already uploaded (names and sizes only).</summary>
    [HttpGet("Tv/Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetTvStatus()
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(TvStatus());
    }

    /// <summary>
    /// One piece of a recap video (or of the tile's picture) being uploaded. Videos are sent in
    /// small pieces so a big batch gets through any proxy in front of Jellyfin, and so an upload
    /// that is cut off can carry on where it stopped.
    /// </summary>
    [HttpPost("Tv/Part")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(TvStore.MaxPartBytes + 4096)]
    public async Task<ActionResult> PostTvPart([FromQuery] int year, [FromQuery] string? name, [FromQuery] long at, [FromQuery] long size, CancellationToken cancel)
    {
        var loaded = _store.Year();
        if (loaded is null)
        {
            return BadRequest(new { message = "Upload this year's data file first, then the videos." });
        }

        if (year != loaded.Value)
        {
            return BadRequest(new { message = "These videos are for " + year + ", but the data file loaded here is for " + loaded.Value + ". Upload the matching data file first." });
        }

        try
        {
            var (state, problem) = await _tv.PartAsync(year, name, at, size, Request.Body, cancel).ConfigureAwait(false);
            if (state == "refused")
            {
                return BadRequest(new { message = problem });
            }

            if (state == "done")
            {
                // A video made on a PC: kept as it is until the numbers it was made from change.
                _videos.NoteUploaded(year, name!);
            }

            return new JsonResult(new { state });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Jellyfin could not save that file (is its data folder full or read-only?)." });
        }
    }

    /// <summary>Bring the TV library in line with the settings and the uploaded videos now.</summary>
    [HttpPost("Tv/Apply")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> ApplyTv()
    {
        // Not tied to this request: once started it should finish even if the page is closed.
        await _tvService.SyncAsync(CancellationToken.None).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(TvStatus());
    }

    /// <summary>Remove this year's recap videos (and with them the TV library).</summary>
    [HttpDelete("Tv")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> DeleteTv()
    {
        if (_store.Year() is { } year)
        {
            // Deleted on purpose: they are not made again until "Make The Videos Now" is pressed.
            await _videos.StopAndWaitAsync().ConfigureAwait(false);
            Plugin.Instance?.SetTvSkipYear(year);
            _tv.Clear(year);
        }

        await _tvService.SyncAsync(CancellationToken.None).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(TvStatus());
    }

    /// <summary>
    /// Make the recap videos on this server now. It carries on in the background; the page asks
    /// Tv/Status how it is going. "again=1" makes every video afresh, even those up to date.
    /// </summary>
    [HttpPost("Tv/Make")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult MakeTv([FromQuery] int again)
    {
        if (_store.Year() is null)
        {
            return BadRequest(new { message = "There is no year loaded yet. Upload this year's data file, or work the year out here, first." });
        }

        // Pressing the button is the administrator saying "make them", even after deleting them.
        Plugin.Instance?.SetTvSkipYear(0);
        if (!_videos.Start(again == 1))
        {
            return BadRequest(new { message = "The videos are already being made. Give it a moment." });
        }

        Response.Headers.CacheControl = "no-store";
        return new JsonResult(TvStatus());
    }

    /// <summary>Stop making the videos part way. Those already made are kept.</summary>
    [HttpPost("Tv/Make/Stop")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> StopMakingTv()
    {
        await _videos.StopAndWaitAsync().ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(TvStatus());
    }

    /// <summary>
    /// How much room KwickWrapped takes on the server, year by year: the recap videos, the play
    /// records ("logs"), the counts of who has looked, and the year's numbers. Sizes only.
    /// </summary>
    [HttpGet("Storage")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetStorage()
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(Storage());
    }

    /// <summary>
    /// Delete what is kept for one year. "what=videos" removes only its recap videos; "what=all"
    /// removes the videos, the play records, the counts of who has looked and the year's numbers.
    /// It cannot be undone.
    /// </summary>
    [HttpDelete("Storage/{year:int}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> DeleteStorage([FromRoute] int year, [FromQuery] string? what)
    {
        if (year < 2020 || year > 2100 || what is not ("videos" or "all"))
        {
            return BadRequest(new { message = "Say which year, and whether to delete its videos or everything." });
        }

        var showing = _store.Year() == year;
        if (showing)
        {
            // The year members are being shown: stop any making first, and do not make them again by itself.
            await _videos.StopAndWaitAsync().ConfigureAwait(false);
            Plugin.Instance?.SetTvSkipYear(what == "videos" ? year : 0);
        }

        _tv.Clear(year);
        if (what == "all")
        {
            _plays.Clear(year, BuildService.Zone(Plugin.Instance?.Configuration, out _));
            _stats.Clear(year);
            _store.RemoveYear(year);
        }

        await _tvService.SyncAsync(CancellationToken.None).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(Storage());
    }

    private object Storage()
    {
        var videos = _tv.Sizes();
        var plays = _plays.Sizes();
        var looks = _stats.Sizes();
        var data = _store.Files();
        var showing = _store.Year() ?? 0;
        var zone = BuildService.Zone(Plugin.Instance?.Configuration, out _);
        var counting = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Year;
        var years = new SortedSet<int>(videos.Keys.Concat(plays.Keys).Concat(looks.Keys).Concat(data.Select(d => d.Year)).Where(y => y is >= 2020 and <= 2100));
        var rows = years.Reverse().Select(y =>
        {
            videos.TryGetValue(y, out var v);
            plays.TryGetValue(y, out var p);
            looks.TryGetValue(y, out var l);
            var d = data.Where(x => x.Year == y).ToList();
            var dataBytes = d.Sum(x => x.Bytes);
            return new
            {
                year = y,
                videos = v.Videos,
                videoBytes = v.Bytes,
                playFiles = p.Files,
                playBytes = p.Bytes,
                lookBytes = l,
                dataBytes,
                // Which numbers are kept for the year: "upload", "count", or both.
                data = d.Select(x => x.Kind).ToArray(),
                bytes = v.Bytes + p.Bytes + l + dataBytes,
                // The year members are being shown, and the year plays are being counted for now.
                showing = y == showing,
                counting = y == counting && Plugin.Instance?.Configuration.CountPlays != false
            };
        }).ToList();
        return new { years = rows, bytes = rows.Sum(x => x.bytes), making = _videos.Running };
    }

    private object TvStatus()
    {
        var config = Plugin.Instance?.Configuration;
        var year = _store.Year();
        var files = year is null ? new Dictionary<string, long>(StringComparer.Ordinal) : _tv.Files(year.Value);
        int accounts = 0, with = 0;
        foreach (var key in _store.Keys())
        {
            accounts++;
            if (files.ContainsKey(TvStore.FileKey(key) + ".mp4"))
            {
                with++;
            }
        }

        // How many videos there should be: one for each Jellyfin account that is in the numbers.
        int members = 0, ready = 0;
        if (year is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var user in _users.GetUsers().ToList())
            {
                var key = _store.KeyFor(user.Id, user.Username);
                if (key is not null && seen.Add(key))
                {
                    members++;
                    if (files.ContainsKey(TvStore.FileKey(key) + ".mp4"))
                    {
                        ready++;
                    }
                }
            }
        }

        return new
        {
            loaded = year is not null,
            year = year ?? 0,
            on = config?.ShowOnTv == true,
            state = _tvService.State,
            everyone = files.ContainsKey(TvStore.EveryoneName),
            poster = files.ContainsKey(TvStore.PosterName),
            // How many accounts in the data file there are, and how many of them have a video.
            accounts,
            with,
            members,
            ready,
            // Where making the videos on this server stands.
            making = _videos.Status(),
            bytes = files.Values.Sum(),
            partBytes = 512 * 1024,
            files
        };
    }

    /// <summary>
    /// For a companion site: every account's counts (names, numbers and times; nothing anyone watched).
    /// There is no sign-in on this address; the caller must show the Stats Key instead.
    /// </summary>
    [HttpGet("StatsFeed")]
    [AllowAnonymous]
    public ActionResult GetStatsFeed()
    {
        var given = Encoding.UTF8.GetBytes(Request.Headers["X-KwickWrapped-Key"].ToString());
        var real = Encoding.UTF8.GetBytes(Plugin.Instance?.StatsKey() ?? string.Empty);
        if (real.Length < 32 || !CryptographicOperations.FixedTimeEquals(given, real))
        {
            return Unauthorized();
        }

        // The companion site holds the key: share links made here will work there from now on.
        Plugin.Instance?.MarkShopLinked();

        var year = _store.Year();
        if (year is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return Content(_stats.Feed(year.Value), "application/json; charset=utf-8");
    }

    [HttpGet("Web/{*file}")]
    [AllowAnonymous]
    public ActionResult GetWebFile([FromRoute] string? file)
    {
        file = (file ?? string.Empty).Trim('/');
        if (file.Length == 0 && !(Request.Path.Value ?? string.Empty).EndsWith('/'))
        {
            // The page loads its files by short names, which only works from ".../Web/".
            // A relative address, so it is right whatever base address Jellyfin is served under.
            return Redirect("Web/" + Request.QueryString.Value);
        }

        // Only the files listed above exist; anything else (including "..") is simply not found.
        if (!WebFiles.TryGetValue(file, out var entry))
        {
            return NotFound();
        }

        var assembly = Assembly.GetExecutingAssembly();
        var stream = assembly.GetManifestResourceStream(typeof(Plugin).Namespace + "." + entry.Resource);
        if (stream is null)
        {
            return NotFound();
        }

        // "no-cache" = keep a copy but ask before using it; the stamp makes that a tiny "unchanged" reply.
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, entry.Type, null, BuildTag);
    }

    private Guid? CallerId()
    {
        var value = User.Claims.FirstOrDefault(c => string.Equals(c.Type, "Jellyfin-UserId", StringComparison.OrdinalIgnoreCase))?.Value;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
    }
}
