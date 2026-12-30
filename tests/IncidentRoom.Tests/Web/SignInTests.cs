using System.Net;
using IncidentRoom.Tests.Database;
using IncidentRoom.Web.Accounts;

namespace IncidentRoom.Tests.Web;

/// <summary>Sign-in allows 10 tries a minute from one address, so each test stays under.</summary>
public sealed class SignInTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string Body)> TryAsync(HttpClient browser, string name, string password)
    {
        using var response = await TestApp.SignInAsync(browser, name, password);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task TheCookieIsLockedDownAndSigningOutEndsTheSession()
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        using var browser = app.Browser();

        using var response = await TestApp.SignInAsync(browser, "ada", TestApp.Password);

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-incident-room=", cookie, StringComparison.Ordinal);
        foreach (var flag in new[] { "secure", "httponly", "samesite=strict", "path=/" })
        {
            Assert.Contains(flag, cookie, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(HttpStatusCode.OK, await TestApp.StatusAsync(browser));
        using var signedOut = await browser.DeleteAsync(TestApp.Url("/api/session"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, await TestApp.StatusAsync(browser));
    }

    [Fact]
    public async Task AWrongPasswordAnUnknownEmailAndADisabledAccountLookTheSame()
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        await app.AddUserAsync("gone");
        await app.SqlAsync("UPDATE users SET disabled_at = now() WHERE display_name = 'gone'");
        using var browser = app.Browser();

        var answers = new[]
        {
            await TryAsync(browser, "ada", "not the password"),
            await TryAsync(browser, "nobody", TestApp.Password),
            await TryAsync(browser, "gone", TestApp.Password),
            await TryAsync(browser, "ada", ""),
            await TryAsync(browser, "a\0da", TestApp.Password),
        };

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Unauthorized, a.Status));
        // The trace id differs from request to request; nothing else may.
        Assert.Single(answers.Select(a => a.Body.Split("\"traceId\"")[0]).Distinct());
    }

    [Fact]
    public async Task FiveWrongPasswordsLockEvenWhenSentTogether()
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        using var browser = app.Browser();

        await Task.WhenAll(Enumerable.Range(0, Users.TriesBeforeLock).Select(i => TryAsync(browser, "ada", $"wrong guess {i}")));

        Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync(browser, "ada", TestApp.Password)).Status);
        await app.SqlAsync("UPDATE users SET locked_until = now() - interval '1 second'");
        // One more wrong one doesn't lock again: the count started over.
        await TryAsync(browser, "ada", "wrong once more");
        Assert.Equal(HttpStatusCode.OK, (await TryAsync(browser, "ada", TestApp.Password)).Status);
    }

    [Fact]
    public async Task TooManyTriesFromOneAddressAreTurnedAway()
    {
        await using var app = await TestApp.StartAsync(postgres);
        using var browser = app.Browser();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync(browser, $"person{i}", TestApp.Password)).Status);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await TryAsync(browser, "person10", TestApp.Password)).Status);
    }

    [Theory]
    [InlineData("disabled_at = now()")]
    [InlineData("session_version = session_version + 1")]
    public async Task ALiveSessionEndsAtOnce(string change)
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        using var browser = await app.SignedInAsync("ada");
        Assert.Equal(HttpStatusCode.OK, await TestApp.StatusAsync(browser));

        await app.SqlAsync($"UPDATE users SET {change}");

        Assert.Equal(HttpStatusCode.Unauthorized, await TestApp.StatusAsync(browser));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("https://evil.example.test")]
    [InlineData("https://room.example.test.evil.test")]
    [InlineData("http://room.example.test")]
    public async Task AChangeFromAnotherWebsiteIsRefused(string? origin)
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        using var browser = app.Browser(origin);

        using var response = await TestApp.SignInAsync(browser, "ada", TestApp.Password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task ASecondCopyOfTheServerKnowsTheSession()
    {
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        await using var first = new TestApp(db);
        await using var second = new TestApp(db);
        await first.AddUserAsync("ada");
        using var signIn = await TestApp.SignInAsync(first.Browser(), "ada", TestApp.Password);
        var cookie = Assert.Single(signIn.Headers.GetValues("Set-Cookie")).Split(';')[0];
        using var other = second.Browser();
        other.DefaultRequestHeaders.Add("Cookie", cookie);

        Assert.Equal(HttpStatusCode.OK, await TestApp.StatusAsync(other));
    }

    [Fact]
    public async Task TheCommandAddsSomeoneOnce()
    {
        await using var app = await TestApp.StartAsync(postgres);
        string[] args = ["add-user", "--email", TestApp.EmailOf("ada"), "--name", "Ada"];
        async Task<int> RunAsync(string[] with, string password)
        {
            using var input = new StringReader(password);
            using var output = new StringWriter();
            var code = await AddUserCommand.RunAsync(app.Services, with, input, output, Ct);
            Assert.DoesNotContain(TestApp.Password, output.ToString(), StringComparison.Ordinal);
            return code;
        }

        Assert.Equal(1, await RunAsync(args, "too short"));
        Assert.Equal(0, await RunAsync(args, TestApp.Password));
        Assert.Equal(1, await RunAsync(args, TestApp.Password));
        Assert.Equal(2, await RunAsync(["add-user", "--email", "ada"], TestApp.Password));
        using var browser = await app.SignedInAsync("ADA");
        Assert.Equal(HttpStatusCode.OK, await TestApp.StatusAsync(browser));
    }
}
