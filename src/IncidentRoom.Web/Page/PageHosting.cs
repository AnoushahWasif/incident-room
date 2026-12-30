using Microsoft.AspNetCore.StaticFiles;

namespace IncidentRoom.Web.Page;

/// <summary>
/// Serves the built page from wwwroot. The files are code and hold nobody's data, so anyone may fetch them. What the
/// page shows comes from /api, behind sign-in.
/// </summary>
internal static class PageHosting
{
    // Scripts and styles only as files from this address, so text that someone typed can never run.
    public const string ContentSecurityPolicy =
        "default-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    public static IApplicationBuilder UseSafeHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            // Just before the answer starts: the error handler clears whatever was set earlier.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy = ContentSecurityPolicy;
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    // Incidents shouldn't stay behind in the cache of a shared computer.
                    headers.CacheControl = "no-store";
                }
                return Task.CompletedTask;
            });
            await next(context);
        });

    public static IApplicationBuilder UsePageFiles(this IApplicationBuilder app) =>
        app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = SetCaching });

    /// <summary>Any address of the page's own, such as /incidents/{id}, gets the page, which then shows the right thing.</summary>
    public static void MapPage(this IEndpointRouteBuilder app) =>
        app.MapFallback("{*path:nonfile}", async (HttpContext context, IWebHostEnvironment environment) =>
        {
            var page = environment.WebRootFileProvider.GetFileInfo("index.html");
            if (!page.Exists || context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.SendFileAsync(page, context.RequestAborted);
        }).AllowAnonymous();

    private static void SetCaching(StaticFileResponseContext context) =>
        // The build puts a fingerprint in every name under /assets, so a changed file has a new name.
        context.Context.Response.Headers.CacheControl =
            context.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache";
}
