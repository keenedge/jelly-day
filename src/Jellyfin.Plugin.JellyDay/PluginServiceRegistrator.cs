using Jellyfin.Plugin.JellyDay.Core;
using Jellyfin.Plugin.JellyDay.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.JellyDay;

/// <summary>
/// Registers the plugin's services with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<JellyDayService>();
        serviceCollection.AddSingleton<SearchCache>();
        serviceCollection.AddSingleton<MetadataLookup>();

        // Adds the Jelly Day button to jellyfin-web's index.html (works without any other plugin).
        serviceCollection.AddTransient<IStartupFilter, IndexHtmlStartupFilter>();

        // If the File Transformation plugin is installed, also register through it.
        serviceCollection.AddHostedService<FileTransformationRegistration>();
    }
}
