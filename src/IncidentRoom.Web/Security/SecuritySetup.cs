using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using IncidentRoom.Web.Accounts;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Npgsql;

namespace IncidentRoom.Web.Security;

internal static class SecuritySetup
{
    public const string SignInLimit = "sign-in";
    public const string ChangeLimit = "changes";
    public const string VersionClaim = "incident-room:session-version";

    public static IServiceCollection AddSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        // An office behind one address may need more sign-ins than this.
        var signIns = Limit(configuration, "App:SignInsPerMinute", 10);
        var changes = Limit(configuration, "App:ChangesPerMinute", 120);
        services.AddDataProtection().SetApplicationName("incident-room");
        services.AddOptions<KeyManagementOptions>()
            .Configure<NpgsqlDataSource>((options, db) => options.XmlRepository = new PostgresKeys(db));

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "__Host-incident-room";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            // A long shift, and then sign in again, however busy it was.
            options.ExpireTimeSpan = TimeSpan.FromHours(12);
            options.SlidingExpiration = false;
            // An API says 401 or 403. It doesn't send a script to a sign-in page.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = async context =>
            {
                var users = context.HttpContext.RequestServices.GetRequiredService<Users>();
                if (!int.TryParse(context.Principal?.FindFirstValue(VersionClaim), CultureInfo.InvariantCulture, out var version)
                    || !await users.IsCurrentAsync(context.Principal!.Id(), version, context.HttpContext.RequestAborted))
                {
                    context.RejectPrincipal();
                }
            };
        });
        // An endpoint that says nothing about who may call it needs a signed-in person.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(SignInLimit, context => PerMinute(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", signIns));
            options.AddPolicy(ChangeLimit, context => PerMinute(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "nobody", changes));
        });
        return services;
    }

    private static int Limit(IConfiguration configuration, string name, int usual)
    {
        var limit = configuration.GetValue(name, usual);
        return limit > 0 ? limit : throw new InvalidOperationException($"{name} must be a number above 0.");
    }

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(
            key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1) });

    /// <summary>
    /// Refuses a change, or a live connection, that comes from another website. Browsers put the page's own address in the Origin header and
    /// a page can't alter it. Something that isn't a browser can, but it doesn't have the person's cookie.
    /// </summary>
    public static IApplicationBuilder UseSameOriginChanges(this IApplicationBuilder app, Uri publicUrl)
    {
        var expected = publicUrl.GetLeftPart(UriPartial.Authority);
        return app.Use(async (context, next) =>
        {
            var method = context.Request.Method;
            // A live connection starts as a GET, and browsers let any website open one with the person's cookie.
            var checkedHere = (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
                || context.Request.Path.StartsWithSegments(LiveHub.Path);
            if (checkedHere
                && !string.Equals(context.Request.Headers.Origin, expected, StringComparison.OrdinalIgnoreCase))
            {
                await Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "This didn't come from the app's own page").ExecuteAsync(context);
                return;
            }
            await next(context);
        });
    }
}
