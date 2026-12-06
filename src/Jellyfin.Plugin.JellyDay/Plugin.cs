using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.JellyDay.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.JellyDay;

/// <summary>
/// Jelly Day: search TorrentDay from inside Jellyfin and send a pick to rtorrent.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The plugin id.</summary>
    public const string PluginGuid = "6f2b6f43-5c2e-4f0b-9d0a-7a8e2a1f4c11";

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        AdoptEarlierSettings();
    }

    /// <inheritdoc />
    public override string Name => "Jelly Day";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse(PluginGuid);

    /// <inheritdoc />
    public override string Description => "Search TorrentDay and send releases to rtorrent on your seedbox.";

    /// <summary>Gets the running plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Settings are stored in a file named after the plugin's assembly. When that name changes, carry the
    /// admin's existing settings over: find this plugin's settings file under its earlier name (recognised
    /// by its TorrentDay and rtorrent fields) and move it to the current name before it is first read.
    /// </summary>
    private void AdoptEarlierSettings()
    {
        try
        {
            var dir = ApplicationPaths.PluginConfigurationsPath;
            if (File.Exists(ConfigurationFilePath) || !Directory.Exists(dir))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(dir, "Jellyfin.Plugin.*.xml"))
            {
                if (string.Equals(file, ConfigurationFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = File.ReadAllText(file);
                if (text.Contains("<TdCookie", StringComparison.Ordinal) && text.Contains("<RtXmlRpcUrl", StringComparison.Ordinal))
                {
                    File.Move(file, ConfigurationFilePath);
                    return;
                }
            }
        }
        catch (IOException)
        {
            // Leave things as they are; the admin can re-enter the settings.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            },
        ];
    }
}
