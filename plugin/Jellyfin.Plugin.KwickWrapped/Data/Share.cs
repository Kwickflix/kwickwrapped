using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// Share Your Wrapped: the community links the Share panel offers, and a
/// member's own share link. The link always points at a COMPANION SITE (the Site setting, then
/// /wrapped.php?s=...), never at this Jellyfin server, so the server's own address is not what
/// members post around. That site can tell the link is real because it is made with the Stats
/// Key, which only this plugin and the site hold. With no such site, members simply get no link
/// and share the picture instead.
/// </summary>
public static class Share
{
    /// <summary>The places the Share panel can send a member to, by the short names the cards use.</summary>
    public static readonly string[] Places = { "app", "discord", "telegram", "forum", "facebook", "x", "whatsapp", "reddit", "link" };

    private static readonly Regex Address = new("^https://[^\\s\"'<>\\\\]{4,300}$", RegexOptions.CultureInvariant);
    private static readonly Regex Domain = new("^[a-z0-9.-]+\\.[a-z]{2,}(/\\S*)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex DiscordCode = new("^[A-Za-z0-9-]{2,40}$", RegexOptions.CultureInvariant);
    private static readonly Regex TelegramCode = new("^[@+]?[A-Za-z0-9_-]{3,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex Host = new("^[a-z0-9.-]+\\.[a-z]{2,}(/[A-Za-z0-9._~/-]*)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// A community link as typed on the settings page, made into a full https:// address. It may
    /// be a whole address or, for Discord and Telegram, just the invite code. Empty when the box
    /// is empty or holds something that is neither (that button is then not shown).
    /// </summary>
    public static string Link(string kind, string? value)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.Length == 0 || v.Length > 300)
        {
            return string.Empty;
        }

        if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            v = "https://" + v[7..];
        }
        else if (!v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Domain.IsMatch(v))
            {
                v = "https://" + v;
            }
            else if (kind == "discord" && DiscordCode.IsMatch(v))
            {
                v = "https://discord.gg/" + v;
            }
            else if (kind == "telegram" && TelegramCode.IsMatch(v))
            {
                v = "https://t.me/" + v.TrimStart('@');
            }
            else
            {
                return string.Empty;
            }
        }
        else
        {
            v = "https://" + v[8..];
        }

        return Address.IsMatch(v) && Uri.TryCreate(v, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps ? v : string.Empty;
    }

    /// <summary>
    /// How a share link names its account, the same way a companion site does: the Jellyfin id (32
    /// letters and numbers) when the data file has one for the account, otherwise "n:" and the
    /// account's name as the file spells it (lower case). An account deleted from Jellyfin since
    /// its plays were recorded has no id in the file, so the name form can be the common one.
    /// </summary>
    public static string Who(Guid userId, string? nameKey, bool byId)
    {
        if (byId && userId != Guid.Empty)
        {
            return userId.ToString("N");
        }

        var name = (nameKey ?? string.Empty).Trim().ToLowerInvariant();
        return name.Length == 0 ? string.Empty : "n:" + name;
    }

    /// <summary>The 40 letters of a share link: made from the year, the account (see Who) and the Stats Key.</summary>
    public static string Code(string statsKey, int year, string who)
    {
        var what = "kww-share|" + year.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + who;
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(statsKey), Encoding.UTF8.GetBytes(what));
        return Convert.ToHexString(mac).ToLowerInvariant()[..40];
    }

    /// <summary>The same, for an account named by its Jellyfin id.</summary>
    public static string Code(string statsKey, int year, Guid userId) => Code(statsKey, year, userId.ToString("N"));

    /// <summary>The same as below, for an account named by its Jellyfin id.</summary>
    public static string LinkFor(string? site, string? statsKey, int year, Guid userId) =>
        LinkFor(site, statsKey, year, userId == Guid.Empty ? string.Empty : userId.ToString("N"));

    /// <summary>
    /// A member's share link on the companion site, or empty when it cannot be made: no Stats Key yet, no
    /// account, or the Site setting is not a plain web address.
    /// </summary>
    public static string LinkFor(string? site, string? statsKey, int year, string who)
    {
        var host = (site ?? string.Empty).Trim();
        if (host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            host = host[8..];
        }
        else if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            host = host[7..];
        }

        host = host.TrimEnd('/');
        if (string.IsNullOrEmpty(who) || statsKey is not { Length: >= 32 } || !Host.IsMatch(host))
        {
            return string.Empty;
        }

        return "https://" + host + "/wrapped.php?s=" + Code(statsKey, year, who);
    }
}
