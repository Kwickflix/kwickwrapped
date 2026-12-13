using System.Globalization;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// The part of the TV recap that makes one library video play each member their own (1.1.0.0).
/// It watches Jellyfin's own answers about ONE video, the recap, and touches nothing else:
///
///   1. A player asks "how do I play this?". Jellyfin answers with the shared video. For a
///      signed-in member who has a recap, the answer is changed to carry their private version
///      id, and their own video's length and size.
///   2. The player then asks for the video itself. If the request carries that private id (or a
///      play number noted in step 1, or the member's sign-in), Jellyfin is about to send the
///      shared file and is handed the member's own file instead.
///   3. Anybody else gets the shared video, which tells them where to see their own.
///
/// While the TV recap is off this does nothing at all, and on any doubt it leaves Jellyfin's
/// answer exactly as it was: it must never be the reason a video fails to play.
/// </summary>
public sealed class TvPlaybackFilter : IAsyncActionFilter
{
    private readonly TvService _tv;
    private readonly ILogger<TvPlaybackFilter> _log;
    private int _warned;

    public TvPlaybackFilter(TvService tv, ILogger<TvPlaybackFilter> log)
    {
        _tv = tv;
        _log = log;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var item = _tv.ItemId;
        if (item == Guid.Empty)
        {
            await next().ConfigureAwait(false);
            return;
        }

        TvMember? member = null;
        var ours = false;
        try
        {
            ours = Before(context, item, _tv.ItemN, out member);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }

        var done = await next().ConfigureAwait(false);
        if (!ours || member is null || done.Exception is not null)
        {
            return;
        }

        try
        {
            After(context, done, member);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    /// <summary>
    /// Before Jellyfin handles the request: anything that carries a member's private id is given
    /// the video's real id instead, so Jellyfin finds the video as usual.
    /// </summary>
    /// <returns>True when the request is about the recap video.</returns>
    private bool Before(ActionExecutingContext context, Guid item, string itemN, out TvMember? member)
    {
        member = null;
        var args = context.ActionArguments;

        // Players reporting "started", "still playing" and "stopped" name the video in the body.
        object? dto = null;
        foreach (var value in args.Values)
        {
            switch (value)
            {
                case PlaybackProgressInfo progress when progress.ItemId == item:
                    if (_tv.ByPersonal(progress.MediaSourceId) is not null)
                    {
                        progress.MediaSourceId = itemN;
                    }

                    break;
                case PlaybackStopInfo stop when stop.ItemId == item:
                    if (_tv.ByPersonal(stop.MediaSourceId) is not null)
                    {
                        stop.MediaSourceId = itemN;
                    }

                    break;
                case not null when value.GetType().Name == "PlaybackInfoDto":
                    dto = value;
                    break;
            }
        }

        if (!context.RouteData.Values.TryGetValue("itemId", out var route)
            || !Guid.TryParse(Convert.ToString(route, CultureInfo.InvariantCulture), out var asked) || asked != item)
        {
            return false;
        }

        TvMember? byId = null;
        if (args.TryGetValue("mediaSourceId", out var raw) && raw is string given && _tv.ByPersonal(given) is { } named)
        {
            byId = named;
            args["mediaSourceId"] = itemN;
        }

        // "How do I play this?" can also carry the id in its body.
        if (dto is not null && dto.GetType().GetProperty("MediaSourceId") is { CanRead: true, CanWrite: true } property
            && property.PropertyType == typeof(string) && property.GetValue(dto) is string inBody && _tv.ByPersonal(inBody) is { } bodyNamed)
        {
            byId ??= bodyNamed;
            property.SetValue(dto, itemN);
        }

        member = byId
            ?? _tv.ByPlay(args.TryGetValue("playSessionId", out var play) ? play as string : null)
            ?? _tv.ByUser(Caller(context));
        return true;
    }

    /// <summary>After Jellyfin has its answer, and before it is sent.</summary>
    private void After(ActionExecutingContext context, ActionExecutedContext done, TvMember member)
    {
        switch (done.Result)
        {
            case ObjectResult { Value: PlaybackInfoResponse info }:
                if (info.MediaSources is null)
                {
                    return;
                }

                var file = new FileInfo(member.Path);
                var ticks = _tv.Ticks(member);
                foreach (var source in info.MediaSources)
                {
                    if (!string.Equals(source.Id, _tv.ItemN, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    source.Id = member.PersonalId;
                    source.ETag = member.PersonalId;
                    if (file.Exists)
                    {
                        source.Size = file.Length;
                        if (ticks > 0)
                        {
                            source.RunTimeTicks = ticks;
                            source.Bitrate = (int)Math.Min(int.MaxValue, file.Length * 8 * 10_000_000.0 / ticks);
                        }
                    }
                }

                _tv.Remember(info.PlaySessionId, member.UserId);
                break;

            case PhysicalFileResult sending when _tv.IsLibraryFile(sending.FileName) && File.Exists(member.Path):
                sending.FileName = member.Path;
                // Each member's copy is theirs alone: nothing in between may keep it for someone else.
                context.HttpContext.Response.Headers.CacheControl = "private";
                break;
        }
    }

    private static Guid? Caller(ActionExecutingContext context)
    {
        var value = context.HttpContext.User.Claims.FirstOrDefault(c => string.Equals(c.Type, "Jellyfin-UserId", StringComparison.OrdinalIgnoreCase))?.Value;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
    }

    private void Warn(Exception ex)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            _log.LogWarning(ex, "KwickWrapped: the TV recap could not be made personal for one request; Jellyfin's own answer was sent");
        }
    }
}
