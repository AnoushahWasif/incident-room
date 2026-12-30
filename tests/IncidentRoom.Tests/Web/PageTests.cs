using System.Net;
using IncidentRoom.Tests.Database;
using IncidentRoom.Web.Page;

namespace IncidentRoom.Tests.Web;

public sealed class PageTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/", HttpStatusCode.OK, "text/html", "no-cache")]
    [InlineData("/incidents/0199f0a0-0000-7000-8000-000000000000", HttpStatusCode.OK, "text/html", "no-cache")]
    [InlineData("/assets/index-abc123.js", HttpStatusCode.OK, "text/javascript", "public, max-age=31536000, immutable")]
    // A missing script must not come back as the page. Nothing says it's open to all, so the answer is to sign in.
    [InlineData("/assets/old.js", HttpStatusCode.Unauthorized, null, null)]
    [InlineData("/api/nothing-here", HttpStatusCode.NotFound, null, "no-store")]
    [InlineData("/api/incidents", HttpStatusCode.Unauthorized, null, "no-store")]
    public async Task EachAddressGetsTheRightThingWithSafeHeaders(
        string path, HttpStatusCode status, string? type, string? caching)
    {
        await using var app = await TestApp.StartAsync(postgres);
        using var browser = app.Browser();

        using var response = await browser.GetAsync(TestApp.Url(path), Ct);

        Assert.Equal(status, response.StatusCode);
        if (type is not null)
        {
            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
        }
        if (caching is not null)
        {
            Assert.Equal(caching, response.Headers.NonValidated["Cache-Control"].ToString());
        }
        Assert.Equal(PageHosting.ContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }
}
