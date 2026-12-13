using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// One play: who watched what, when, and for how long. This is what the plugin writes down as
/// members watch (added in 1.2.0.0), and what the year in review is worked out from.
/// </summary>
public sealed class Play
{
    /// <summary>When it started, in UTC.</summary>
    public DateTime Start { get; set; }

    /// <summary>The member's Jellyfin id (32 letters and numbers), or empty when it is not known.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The member's Jellyfin name at the time.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>'e' an episode, 'm' a movie, 't' a music track, 'o' anything else (never counted).</summary>
    public char Kind { get; set; } = 'o';

    /// <summary>The show (for an episode), the movie, or the artist (for a track).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The episode's own name.</summary>
    public string? Episode { get; set; }

    /// <summary>The year the movie came out.</summary>
    public int? Year { get; set; }

    /// <summary>How long they actually watched, in thousandths of a second.</summary>
    public long Ms { get; set; }

    /// <summary>How long the thing itself runs, in thousandths of a second (0 = not known).</summary>
    public long Runtime { get; set; }

    public int? Season { get; set; }

    public int? Number { get; set; }

    /// <summary>The app it was played in, as Jellyfin names it ("Jellyfin Android TV").</summary>
    public string? Client { get; set; }

    /// <summary>The device's own name. Only ever used to tell what KIND of device it is; never shown.</summary>
    public string? Device { get; set; }

    /// <summary>The kind of device, when it has already been worked out (else it is worked out from Client and Device).</summary>
    public string? DeviceKind { get; set; }

    /// <summary>The picture for the title: "/Items/ID/Images/Primary" (the show's poster for an episode).</summary>
    public string? Img { get; set; }

    /// <summary>Something that is the same only for the same play, so a play brought in twice is counted once.</summary>
    public string? Id { get; set; }

    /// <summary>What plays are grouped by: the Jellyfin id when there is one, else the name.</summary>
    public string Who => UserId.Length > 0 ? UserId : Name;

    /// <summary>One line of a plays file.</summary>
    public string ToLine()
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("t", Start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
            if (UserId.Length > 0)
            {
                w.WriteString("u", UserId);
            }

            w.WriteString("n", Name);
            w.WriteString("k", Kind.ToString());
            w.WriteString("s", Title);
            if (Episode is not null)
            {
                w.WriteString("e", Episode);
            }

            if (Year is not null)
            {
                w.WriteNumber("y", Year.Value);
            }

            w.WriteNumber("ms", Ms);
            if (Runtime > 0)
            {
                w.WriteNumber("rt", Runtime);
            }

            if (Season is not null)
            {
                w.WriteNumber("sn", Season.Value);
            }

            if (Number is not null)
            {
                w.WriteNumber("en", Number.Value);
            }

            if (!string.IsNullOrEmpty(Client))
            {
                w.WriteString("c", Client);
            }

            if (!string.IsNullOrEmpty(Device))
            {
                w.WriteString("d", Device);
            }

            if (!string.IsNullOrEmpty(DeviceKind))
            {
                w.WriteString("dk", DeviceKind);
            }

            if (!string.IsNullOrEmpty(Img))
            {
                w.WriteString("img", Img);
            }

            if (!string.IsNullOrEmpty(Id))
            {
                w.WriteString("id", Id);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Reads one line of a plays file, or null when the line is damaged (it is then skipped).</summary>
    public static Play? FromLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || Text(o, "t") is not { } stamp
                || !DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
            {
                return null;
            }

            return new Play
            {
                Start = DateTime.SpecifyKind(start, DateTimeKind.Utc),
                UserId = Text(o, "u") ?? string.Empty,
                Name = Text(o, "n") ?? string.Empty,
                Kind = Text(o, "k") is { Length: > 0 } k ? k[0] : 'o',
                Title = Text(o, "s") ?? string.Empty,
                Episode = Text(o, "e"),
                Year = Whole(o, "y") is { } y ? (int)y : null,
                Ms = Whole(o, "ms") ?? 0,
                Runtime = Whole(o, "rt") ?? 0,
                Season = Whole(o, "sn") is { } sn ? (int)sn : null,
                Number = Whole(o, "en") is { } en ? (int)en : null,
                Client = Text(o, "c"),
                Device = Text(o, "d"),
                DeviceKind = Text(o, "dk"),
                Img = Text(o, "img"),
                Id = Text(o, "id")
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement o, string name)
    {
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static long? Whole(JsonElement o, string name)
    {
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
    }
}
