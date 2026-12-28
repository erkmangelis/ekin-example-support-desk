namespace SupportDesk.Api.Infrastructure;

internal static class SecurityHeaders
{
    // The API returns JSON only, so the strictest policy fits. The Scalar UI and the jobs dashboard
    // need scripts and styles.
    private const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";

    // The web app in wwwroot: its own scripts, styles and fonts only, no inline script, calls to its own origin.
    // Emails shown in the demo inbox render in a sandboxed iframe from a srcdoc, which frame-src 'self' allows.
    private const string AppContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'; " +
        "frame-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    /// <summary>Adds response headers that stop browsers from sniffing, framing or leaking the API.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
                headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=(), payment=(), usb=()";
                var path = context.Request.Path;
                if (path.StartsWithSegments("/scalar") || path.StartsWithSegments(JobsSetup.DashboardPath))
                {
                    // They set their own needs.
                }
                else if (IsApi(path))
                {
                    headers.ContentSecurityPolicy = ApiContentSecurityPolicy;
                }
                else
                {
                    headers.ContentSecurityPolicy = AppContentSecurityPolicy;
                }

                return Task.CompletedTask;
            });

            await next(context);
        });

    /// <summary>The API's own paths; everything else is the web app.</summary>
    public static bool IsApi(PathString path) =>
        IsVersionSegment(path) || path.StartsWithSegments("/health") || path.StartsWithSegments("/openapi") || path.StartsWithSegments("/metrics");

    /// <summary>Any <c>/v{n}</c> path is the API's, also a version that does not exist, so it answers 404 and never the web app.</summary>
    private static bool IsVersionSegment(PathString path)
    {
        var value = path.Value;
        if (value is null || value.Length < 3 || value[1] != 'v')
        {
            return false;
        }

        var end = value.IndexOf('/', 2);
        var segment = end < 0 ? value.AsSpan(2) : value.AsSpan(2, end - 2);
        return segment.Length > 0 && int.TryParse(segment, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
    }
}
