using Jellyfin.Plugin.KwickWrapped.Configuration;
using MediaBrowser.Controller;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// What the cards call the service, and where its links point. Each one is taken from the first
/// place that has it: the plugin's settings page, then the data file (the tool writes them in
/// from its config.json), then a plain fallback.
/// </summary>
public static class Names
{
    /// <summary>The name in "Your 2026 On ...": settings, else the data file, else this Jellyfin server's own name.</summary>
    public static string Brand(PluginConfiguration? config, WrappedStore store, IServerApplicationHost? host)
    {
        string? server = null;
        try
        {
            server = host?.FriendlyName;
        }
        catch (Exception)
        {
            // The server's name is only a fallback; never let it stop the cards.
        }

        return First(config?.Brand, store.Host("brand"), server, "Jellyfin");
    }

    /// <summary>The address printed on the saved picture: settings, else the data file, else none.</summary>
    public static string Site(PluginConfiguration? config, WrappedStore store)
    {
        return First(config?.Site, store.Host("site"), string.Empty);
    }

    /// <summary>A community link ("discord", "telegram" or "forum") as a full https address, or "" for none.</summary>
    public static string Community(string kind, PluginConfiguration? config, WrappedStore store)
    {
        var typed = kind switch
        {
            "discord" => config?.Discord,
            "telegram" => config?.Telegram,
            "forum" => config?.Forum,
            _ => null
        };
        return Share.Link(kind, First(typed, store.Host(kind), string.Empty));
    }

    private static string First(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }
}
