using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Tor2Jelly.Web;

/// <summary>The embedded browser files and the script tag that loads them.</summary>
public static class WebAssets
{
    /// <summary>Marks a page that already has the script, so it is never added twice.</summary>
    public const string Marker = "data-tor2jelly";

    private static readonly Lazy<string> ScriptText = new(() => Read("Web.tor2jelly.js"));
    private static readonly Lazy<string> PageText = new(() => Read("Web.page.html"));
    private static readonly Lazy<string> Version = new(() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ScriptText.Value)))[..12].ToLowerInvariant());

    /// <summary>Gets the client script.</summary>
    public static string Script => ScriptText.Value;

    /// <summary>Gets the stand-alone search page.</summary>
    public static string Page => PageText.Value;

    /// <summary>Gets a hash of the script, used to bust browser caches when it changes.</summary>
    public static string ScriptVersion => Version.Value;

    /// <summary>
    /// Adds the script tag to jellyfin-web's index.html. The path is relative to /web/ so it also works
    /// when Jellyfin runs under a base URL.
    /// </summary>
    /// <param name="html">index.html.</param>
    /// <returns>The page with the script added, or unchanged if it is already there or the page has no body.</returns>
    public static string InjectInto(string html)
    {
        if (html.Contains(Marker, StringComparison.Ordinal))
        {
            return html;
        }

        var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return html;
        }

        var tag = $"<script {Marker} src=\"../Tor2Jelly/ClientScript?v={ScriptVersion}\" defer></script>";
        return html.Insert(at, tag);
    }

    private static string Read(string name)
    {
        var asm = typeof(WebAssets).Assembly;
        using var stream = asm.GetManifestResourceStream(typeof(Plugin).Namespace + "." + name)
            ?? throw new InvalidOperationException("Missing embedded resource " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
