using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.KwickWrapped.Configuration;

/// <summary>The plugin's own settings, changed on its page in the Jellyfin dashboard.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Where the numbers come from: "count" = this plugin's own count of what members watched,
    /// "upload" = a data file made by the tool and uploaded, "auto" = the uploaded file when
    /// there is one, else the plugin's own count. (Added in 1.2.0.0.)
    /// </summary>
    public string Source { get; set; } = "auto";

    /// <summary>Write down each play as it happens, so the year can be worked out here.</summary>
    public bool CountPlays { get; set; } = true;

    /// <summary>
    /// Work the year out again each night through December and January (only when the numbers
    /// come from this plugin's own count).
    /// </summary>
    public bool BuildNightly { get; set; } = true;

    /// <summary>An account under this many hours for the year gets the short "not much this year" card.</summary>
    public int MinHours { get; set; } = 5;

    /// <summary>...and so does one with fewer plays than this.</summary>
    public int MinPlays { get; set; } = 10;

    /// <summary>
    /// The time zone the year and each day are counted in, such as America/Chicago. Empty = the
    /// server's own (a Jellyfin in Docker is often on UTC unless it was told otherwise).
    /// </summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>Shows and movies left out of everyone's year, one title per line.</summary>
    public string ExcludeTitles { get; set; } = string.Empty;

    /// <summary>
    /// Show the "Your KwickWrapped" button on Jellyfin's home screen (web and the phone apps).
    /// Off by default: with it off the plugin never touches Jellyfin's own pages, and members
    /// can still open their Wrapped at /KwickWrapped/Web/.
    /// </summary>
    public bool ShowButton { get; set; } = false;

    /// <summary>
    /// The name used in "Your 2026 On ...". Empty = the name the data file carries (set in the
    /// tool's config.json), and failing that the Jellyfin server's own name.
    /// </summary>
    public string Brand { get; set; } = string.Empty;

    /// <summary>
    /// The address printed at the bottom of the picture members can save. Empty = the one the data
    /// file carries, and failing that nothing is printed.
    /// </summary>
    public string Site { get; set; } = string.Empty;

    /// <summary>
    /// The community links the Share panel offers as "Our Community": a whole address or, for
    /// Discord and Telegram, just the invite code. Empty = the one the data file carries; if that
    /// is empty too, the button is not shown.
    /// </summary>
    public string Discord { get; set; } = string.Empty;

    public string Telegram { get; set; } = string.Empty;

    public string Forum { get; set; } = string.Empty;

    /// <summary>
    /// The key a companion site shows to read who has looked at their Wrapped here (counts only).
    /// Made by the plugin itself the first time it is needed.
    /// </summary>
    public string StatsKey { get; set; } = string.Empty;

    /// <summary>
    /// Set by the plugin itself the first time a companion site reads the counts with the right
    /// Stats Key. Until then members here are given no share link, because that site could not yet
    /// tell that such a link is real.
    /// </summary>
    public bool ShopLinked { get; set; } = false;

    /// <summary>
    /// KwickWrapped on TVs: add a library holding one video, "Your KwickWrapped YEAR", which plays
    /// each member their own recap. Off by default, and it does nothing until the recap videos
    /// (made by the tool) have been uploaded on the plugin's page.
    /// </summary>
    public bool ShowOnTv { get; set; } = false;

    /// <summary>
    /// Make the recap videos on this server (added in 1.3.0.0), with the drawing code and the
    /// ffmpeg every Jellyfin already has: one for each member in the year's numbers, made again
    /// by themselves when the numbers change. On by default; it only does anything while "Show
    /// It On TVs" is on. Off = the videos are made on a PC with the tool and uploaded.
    /// </summary>
    public bool TvMakeHere { get; set; } = true;

    /// <summary>
    /// The address behind the QR code on the video's last slide: the page where a member sees
    /// their cards on a phone. Empty = no QR code is drawn.
    /// </summary>
    public string TvPage { get; set; } = string.Empty;

    /// <summary>
    /// Set when the administrator deletes a year's videos on the plugin's page: that year's
    /// videos are not made again by themselves (pressing "Make The Videos Now" clears it).
    /// </summary>
    public int TvSkipYear { get; set; } = 0;

    /// <summary>The name of that library, as members see it on the TV home screen.</summary>
    public string TvLibraryName { get; set; } = "KwickWrapped";

    /// <summary>
    /// Members who are only allowed some libraries would not see a new one. With this on, the
    /// plugin adds its library to each of those accounts' lists (and takes it off again when the
    /// TV recap is switched off). Accounts that see every library are never touched.
    /// </summary>
    public bool TvForEveryone { get; set; } = true;

    /// <summary>
    /// Send members on the Android TV app a short on-screen message, once each, the first time
    /// they open the app after their recap is ready.
    /// </summary>
    public bool TvTell { get; set; } = false;
}
