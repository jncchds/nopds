namespace Nopds.Web.Infrastructure;

/// <summary>
/// Keeps books from running scripts. The web reader shows them in frames of the app's own origin (the library needs that),
/// and frames made from blobs take over the page's content policy: only the app's own script files run, so neither scripts
/// nor event handlers in a book can reach the page or the session. Books cannot load anything from other sites either.
/// </summary>
public static class SecurityHeaders
{
    private const string ContentPolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' blob: 'unsafe-inline'; img-src 'self' blob: data:; font-src 'self' blob: data:; "
        + "media-src 'self' blob: data:; connect-src 'self' blob: data: ws: wss:; worker-src 'self' blob:; frame-src blob:; object-src 'none'; base-uri 'self'";

    public static void UseSecurityHeaders(this IApplicationBuilder app) => app.Use((http, next) =>
    {
        http.Response.OnStarting(() =>
        {
            // Without this a book file downloaded by its address could pass for a script.
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (http.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                http.Response.Headers.ContentSecurityPolicy = ContentPolicy;
            }

            return Task.CompletedTask;
        });
        return next(http);
    });
}
