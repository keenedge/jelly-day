using Jellyfin.Plugin.Tor2Jelly.Core;
using Jellyfin.Plugin.Tor2Jelly.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Tor2Jelly;

/// <summary>
/// Registers the plugin's services with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Tor2JellyService>();
        serviceCollection.AddSingleton<SearchCache>();

        // Adds the Tor2Jelly button to jellyfin-web's index.html (works without any other plugin).
        serviceCollection.AddTransient<IStartupFilter, IndexHtmlStartupFilter>();

        // If the File Transformation plugin is installed, also register through it.
        serviceCollection.AddHostedService<FileTransformationRegistration>();
    }
}
