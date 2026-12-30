using System.Globalization;
using System.Security.Claims;
using IncidentRoom.Web.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace IncidentRoom.Web.Accounts;

internal static class SessionEndpoints
{
    public static void MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/session", SignInAsync).AllowAnonymous().RequireRateLimiting(SecuritySetup.SignInLimit);
        app.MapGet("/api/session", (ClaimsPrincipal user) => Results.Ok(new Me(user.Id(), user.Identity!.Name!)));
        app.MapDelete("/api/session", async (HttpContext context) =>
        {
            await context.SignOutAsync();
            return Results.NoContent();
        });
    }

    private static async Task<IResult> SignInAsync(
        SignInRequest request, HttpContext context, Users users, CancellationToken cancellationToken)
    {
        // A null character can't be stored, so PostgreSQL would refuse the lookup.
        var user = request.Email is { Length: > 0 and <= 320 } email && !email.Contains('\0', StringComparison.Ordinal)
            && request.Password is { Length: > 0 and <= Users.MaxPassword } password
            ? await users.SignInAsync(email, password, cancellationToken)
            : null;
        if (user is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed",
                detail: "The email or password is wrong, or this account can't sign in right now.");
        }
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(SecuritySetup.VersionClaim, user.SessionVersion.ToString(CultureInfo.InvariantCulture)),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(new ClaimsPrincipal(identity));
        return Results.Ok(new Me(user.Id, user.Name));
    }

    /// <summary>The signed-in person. Never taken from the request body.</summary>
    public static Guid Id(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static int SessionVersion(this ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(SecuritySetup.VersionClaim)!, CultureInfo.InvariantCulture);
}

internal sealed record SignInRequest(string? Email, string? Password);

internal sealed record Me(Guid Id, string Name);
