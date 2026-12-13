using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Turns the app and device a play came from into the KIND of device members are shown
/// ("Roku", "Web Browser"). The device's own name ("Sam's iPhone") is only looked at to tell
/// the kind; it is never shown or kept in the year in review.
/// The same list as the tool's compute.py, plus a few names Jellyfin's own apps report.
/// </summary>
public static class Devices
{
    // First match wins, so the specific ones come before the general ones.
    private static readonly (Regex[] Words, string Name)[] Rules = Compile(
        (new[] { "roku" }, "Roku"),
        (new[] { "chromecast" }, "Chromecast"),
        (new[] { "android tv", "androidtv", "wholphin", "shield", "google tv" }, "Android TV"),
        (new[] { "tvos", "apple tv" }, "Apple TV"),
        (new[] { "infuse", "vidhub" }, "Infuse"),
        (new[] { "tizen", "samsung" }, "Samsung TV"),
        (new[] { "webos", "lg smart", "lg tv" }, "LG TV"),
        (new[] { "xbox", "uwp" }, "Xbox / Windows App"),
        (new[] { "ipados", "iphone", "ipad", "ios" }, "iPhone / iPad"),
        (new[] { "streamyfin", "findroid", "android" }, "Android Phone / Tablet"),
        (new[] { "media player", "tsukimi", "fladder", "windows", "macos", "linux", "desktop" }, "Computer"),
        (new[] { "web", "chrome", "firefox", "safari", "edge" }, "Web Browser"),
        (new[] { "kodi" }, "Kodi"));

    private static readonly Regex Fire = new(
        "(?<![a-z])(aft[a-z0-9]{1,6}|fire ?tv|fire stick|firestick)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The kind of device, or null when nothing at all is known about where it was played.</summary>
    public static string? Kind(string? client, string? device)
    {
        var hay = ((client ?? string.Empty) + " " + (device ?? string.Empty)).ToLowerInvariant();
        if (hay.Trim().Length == 0)
        {
            return null;
        }

        foreach (var (words, name) in Rules)
        {
            foreach (var word in words)
            {
                if (word.IsMatch(hay))
                {
                    // A Fire TV runs the Android TV app; its model name (AFT...) gives it away.
                    return name == "Android TV" && device is not null && Fire.IsMatch(device) ? "Fire TV" : name;
                }
            }
        }

        // An app the list does not know: its own name (never the device's name).
        var app = (client ?? string.Empty).Trim();
        if (app.Length > 40)
        {
            app = app[..40];
        }

        return app.Length > 0 ? app : "Other";
    }

    private static (Regex[] Words, string Name)[] Compile(params (string[] Words, string Name)[] rules)
    {
        return rules
            .Select(r => (r.Words.Select(w => new Regex("(?<![a-z])" + Regex.Escape(w), RegexOptions.CultureInvariant | RegexOptions.Compiled)).ToArray(), r.Name))
            .ToArray();
    }
}
