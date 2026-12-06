using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Tor2Jelly.Web;

/// <summary>
/// If the optional File Transformation plugin is installed, also asks it to add our script to index.html.
/// Tor2Jelly's own middleware already does this, and the marker attribute stops it being added twice;
/// this is a second route in case a reverse proxy or another plugin gets in the way.
/// </summary>
public class FileTransformationRegistration : IHostedService
{
    private readonly ILogger<FileTransformationRegistration> _logger;

    /// <summary>Initializes a new instance of the <see cref="FileTransformationRegistration"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public FileTransformationRegistration(ILogger<FileTransformationRegistration> logger)
    {
        _logger = logger;
    }

    /// <summary>Called by File Transformation with { contents } and returns the changed file.</summary>
    /// <param name="payload">The file's contents.</param>
    /// <returns>The transformed index.html.</returns>
    public static string TransformIndexHtml(TransformPayload payload)
    {
        var contents = payload?.Contents ?? string.Empty;
        return Plugin.Instance?.Configuration.InjectWebButton == false ? contents : WebAssets.InjectInto(contents);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var ft = AssemblyLoadContext.All
                .SelectMany(ctx => ctx.Assemblies)
                .FirstOrDefault(a => a.FullName?.Contains(".FileTransformation", StringComparison.Ordinal) ?? false);
            var register = ft?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface")?.GetMethod("RegisterTransformation");
            if (register is null)
            {
                return Task.CompletedTask;
            }

            var payload = new JsonObject
            {
                ["id"] = Plugin.PluginGuid,
                ["fileNamePattern"] = @"index\.html$",
                ["callbackAssembly"] = typeof(FileTransformationRegistration).Assembly.FullName,
                ["callbackClass"] = typeof(FileTransformationRegistration).FullName,
                ["callbackMethod"] = nameof(TransformIndexHtml),
            };
            // RegisterTransformation takes a Newtonsoft JObject; build one from JSON without referencing Newtonsoft.
            var jobject = register.GetParameters()[0].ParameterType.GetMethod("Parse", [typeof(string)])?.Invoke(null, [payload.ToJsonString()]);
            if (jobject is null)
            {
                return Task.CompletedTask;
            }

            register.Invoke(null, [jobject]);
            _logger.LogInformation("Tor2Jelly registered with File Transformation");
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Tor2Jelly could not register with File Transformation; its own injection still works");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>What File Transformation passes to the callback.</summary>
public class TransformPayload
{
    /// <summary>Gets or sets the file's contents.</summary>
    public string? Contents { get; set; }
}
