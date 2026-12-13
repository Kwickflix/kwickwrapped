namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Adds up how long one play was really watched, from the reports an app sends while it plays
/// ("I am at 12:40, playing", "I am at 12:50, paused" ...).
/// Between two reports the time that went by counts, unless the play was paused, and never more
/// than the video itself moved on. So a pause adds nothing, a jump forward adds only the seconds
/// it took, and an app that froze or a TV that went to sleep adds nothing either.
/// </summary>
public sealed class PlayClock
{
    private DateTime _last;
    private long? _position;
    private bool _paused;

    /// <param name="now">When the play started.</param>
    /// <param name="position">Where in the video it started, in Jellyfin's ticks (null = not known).</param>
    /// <param name="paused">Whether it started paused.</param>
    public PlayClock(DateTime now, long? position, bool paused)
    {
        _last = now;
        _position = position;
        _paused = paused;
    }

    /// <summary>What has been watched so far, in thousandths of a second.</summary>
    public long Ms { get; private set; }

    /// <summary>The app reported in.</summary>
    public void Heard(DateTime now, long? position, bool paused)
    {
        if (!_paused)
        {
            var gap = Math.Max(0, (long)(now - _last).TotalMilliseconds);
            long add;
            if (position is not null && _position is not null)
            {
                var moved = (position.Value - _position.Value) / TimeSpan.TicksPerMillisecond;
                // Moved back (a rewind) or not at all: the time still went by, within reason.
                add = moved > 0 ? Math.Min(gap, moved) : Math.Min(gap, 60_000);
            }
            else
            {
                add = Math.Min(gap, 300_000);
            }

            Ms += add;
        }

        _last = now;
        _position = position ?? _position;
        _paused = paused;
    }
}
