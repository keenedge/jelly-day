using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Tor2Jelly.Web;

/// <summary>
/// Puts a small middleware in front of Jellyfin that adds the Tor2Jelly script tag to jellyfin-web's
/// index.html as it is served. Nothing on disk is changed, so Jellyfin upgrades and read-only installs
/// (Docker, packages) are fine. The LG webOS app loads this same index.html from the server.
/// </summary>
public class IndexHtmlStartupFilter : IStartupFilter
{
    private readonly ILogger<IndexHtmlStartupFilter> _logger;

    /// <summary>Initializes a new instance of the <see cref="IndexHtmlStartupFilter"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public IndexHtmlStartupFilter(ILogger<IndexHtmlStartupFilter> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(InjectAsync);
            next(app);
        };
    }

    /// <summary>Whether a request is for jellyfin-web's index.html (with or without a base URL).</summary>
    /// <param name="request">The request.</param>
    /// <returns>True for GET /web/ and /web/index.html.</returns>
    internal static bool IsIndexRequest(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method))
        {
            return false;
        }

        var path = request.Path.Value ?? string.Empty;
        return path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase);
    }

    private async Task InjectAsync(HttpContext context, Func<Task> next)
    {
        if (!IsIndexRequest(context.Request) || Plugin.Instance?.Configuration.InjectWebButton == false)
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for the plain, full file so it can be edited: no compression, no 304, no ranges.
        var headers = context.Request.Headers;
        headers.Remove("Accept-Encoding");
        headers.Remove("If-None-Match");
        headers.Remove("If-Modified-Since");
        headers.Remove("Range");

        var original = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        var bytes = buffer.ToArray();
        var isHtml = context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true;
        if (context.Response.StatusCode == StatusCodes.Status200OK && isHtml && !context.Response.Headers.ContainsKey("Content-Encoding"))
        {
            try
            {
                var html = Encoding.UTF8.GetString(bytes);
                var changed = WebAssets.InjectInto(html);
                if (!ReferenceEquals(changed, html))
                {
                    bytes = Encoding.UTF8.GetBytes(changed);
                    context.Response.Headers.Remove("ETag");
                    context.Response.Headers.Remove("Last-Modified");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Tor2Jelly could not add its button to index.html");
            }
        }

        if (!context.Response.HasStarted)
        {
            context.Response.ContentLength = bytes.Length;
        }

        await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
    }
}
