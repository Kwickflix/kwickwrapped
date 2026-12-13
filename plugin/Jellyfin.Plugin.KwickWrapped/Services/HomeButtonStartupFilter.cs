using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KwickWrapped.Services;

/// <summary>
/// Adds one script tag to Jellyfin's own web page as it is sent out, so the
/// "Your KwickWrapped" button can appear on the home screen. Nothing on disk is changed.
///
/// It only acts when "Show The Button" is switched on in the plugin's settings, only on the
/// web app's index page, and it must never be the reason that page fails: on any doubt the
/// page goes out exactly as Jellyfin made it.
/// </summary>
public sealed class HomeButtonStartupFilter : IStartupFilter
{
    private const string Marker = "<!-- KwickWrapped -->";
    private readonly ILogger<HomeButtonStartupFilter> _log;
    private int _warned;

    public HomeButtonStartupFilter(ILogger<HomeButtonStartupFilter> log)
    {
        _log = log;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            // Registered first so it wraps everything else, including response compression.
            app.Use(InvokeAsync);
            next(app);
        };
    }

    private static bool IsIndex(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        // The plugin's own cards page (/KwickWrapped/Web/) also ends in "/web/": it is not
        // Jellyfin's page and needs no button.
        if (path.Contains("/KwickWrapped/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // EndsWith so a base address such as /jellyfin/web/ is matched too.
        return path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/web", StringComparison.OrdinalIgnoreCase);
    }

    private async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var on = Plugin.Instance?.Configuration.ShowButton == true;
        if (!on || !HttpMethods.IsGet(context.Request.Method) || !IsIndex(context.Request.Path.Value))
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for the whole page, uncompressed and fresh, so there is real HTML to add the tag to.
        var headers = context.Request.Headers;
        headers.Remove("Accept-Encoding");
        headers.Remove("Range");
        headers.Remove("If-Range");
        headers.Remove("If-None-Match");
        headers.Remove("If-Modified-Since");

        var real = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        catch
        {
            // Let Jellyfin's own error handling answer; never send half a page.
            context.Response.Body = real;
            throw;
        }

        context.Response.Body = real;
        var bytes = buffer.ToArray();
        var isHtml = context.Response.StatusCode == StatusCodes.Status200OK
            && (context.Response.ContentType ?? string.Empty).Contains("text/html", StringComparison.OrdinalIgnoreCase)
            && !context.Response.Headers.ContainsKey("Content-Encoding");
        if (isHtml)
        {
            try
            {
                var html = Encoding.UTF8.GetString(bytes);
                var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && !html.Contains(Marker, StringComparison.Ordinal))
                {
                    // "../" because the page is at <base>/web/ and the plugin is at <base>/KwickWrapped/.
                    var tag = Marker + "<script defer src=\"../KwickWrapped/Web/inject.js?v=" + Plugin.AssetVersion + "\"></script>\n";
                    bytes = Encoding.UTF8.GetBytes(html.Insert(at, tag));
                    context.Response.Headers.Remove("ETag");
                    context.Response.Headers.Remove("Last-Modified");
                    context.Response.Headers.Remove("Accept-Ranges");
                    context.Response.Headers.CacheControl = "no-cache";
                }
            }
            catch (Exception ex)
            {
                bytes = buffer.ToArray();
                if (Interlocked.Exchange(ref _warned, 1) == 0)
                {
                    _log.LogWarning(ex, "KwickWrapped: could not add the home button; the page was sent unchanged");
                }
            }

            context.Response.ContentLength = bytes.Length;
        }

        await real.WriteAsync(bytes).ConfigureAwait(false);
    }
}
