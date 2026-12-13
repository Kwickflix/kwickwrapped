using Jellyfin.Plugin.KwickWrapped.Data;
using Jellyfin.Plugin.KwickWrapped.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.KwickWrapped;

/// <summary>
/// Tells Jellyfin about the pieces this plugin adds: the data store, the view counts, the
/// home-screen button and the TV recap.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<WrappedStore>();
        serviceCollection.AddSingleton<StatsStore>();
        serviceCollection.AddSingleton<IStartupFilter, HomeButtonStartupFilter>();

        // The TV recap (1.1.0.0): the uploaded videos, the library that shows them, and the
        // step that gives each member their own video when they press play.
        serviceCollection.AddSingleton<TvStore>();
        serviceCollection.AddSingleton<TvService>();
        serviceCollection.AddHostedService(services => services.GetRequiredService<TvService>());
        // Counting on this server (1.2.0.0): write each play down as it happens, fill in the part
        // of the year from before the plugin was installed, and work the year out here.
        serviceCollection.AddSingleton<PlayStore>();
        serviceCollection.AddSingleton<PlayRecorder>();
        serviceCollection.AddHostedService(services => services.GetRequiredService<PlayRecorder>());
        serviceCollection.AddSingleton<PastPlays>();
        serviceCollection.AddSingleton<BuildService>();

        // Making the recap videos on this server (1.3.0.0), so nobody has to make and upload them.
        serviceCollection.AddSingleton<VideoMaker>();
        serviceCollection.AddHostedService(services => services.GetRequiredService<VideoMaker>());

        serviceCollection.AddSingleton<TvPlaybackFilter>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<TvPlaybackFilter>());
    }
}
