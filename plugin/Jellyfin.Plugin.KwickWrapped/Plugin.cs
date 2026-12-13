using Jellyfin.Plugin.KwickWrapped.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.KwickWrapped;

/// <summary>
/// KwickWrapped: each member's year in review, shown inside Jellyfin.
/// The numbers come from one of two places. Since 1.2.0.0 the plugin counts what members watch
/// itself and works the year out on the server (nothing else needed). Or they are worked out
/// elsewhere (by the KwickWrapped tool, from Tracearr's history) and uploaded as one data file.
/// Either way this plugin hands each signed-in member their own part, as cards in a browser and
/// as a recap video on TVs.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The version put on script and style addresses so browsers fetch fresh copies after an update.</summary>
    public const string AssetVersion = "1.3.0";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    private readonly object _keyGate = new();

    public static Plugin? Instance { get; private set; }

    public override string Name => "KwickWrapped";

    // Must stay the same for ever, and match "guid" in the repo's manifest.json.
    public override Guid Id => Guid.Parse("5d1f6c1e-9a47-4c3b-8e2a-7b0d4f3a9c21");

    public override string Description => "Shows each member their year in review (hours watched, top shows and movies, biggest binge day and more).";

    /// <summary>
    /// The Stats Key, made (48 random letters and numbers) and saved the first time it is asked for.
    /// </summary>
    public string StatsKey()
    {
        lock (_keyGate)
        {
            if (Configuration.StatsKey is not { Length: >= 32 })
            {
                Configuration.StatsKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
                SaveConfiguration();
            }

            return Configuration.StatsKey;
        }
    }

    /// <summary>
    /// Note down (once) that a companion site has read the counts with the right Stats Key. From
    /// then on members here are given their share link, which that site checks with the same key.
    /// </summary>
    public void MarkShopLinked()
    {
        lock (_keyGate)
        {
            if (!Configuration.ShopLinked)
            {
                Configuration.ShopLinked = true;
                SaveConfiguration();
            }
        }
    }

    /// <summary>
    /// Note which year's videos the administrator deleted (0 = none), so they are not made again
    /// by themselves. Saved quietly: nothing else is told the settings changed.
    /// </summary>
    public void SetTvSkipYear(int year)
    {
        lock (_keyGate)
        {
            if (Configuration.TvSkipYear != year)
            {
                Configuration.TvSkipYear = year;
                SaveConfiguration();
            }
        }
    }

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
            }
        };
    }
}
