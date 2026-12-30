using System.Net;
using System.Net.Http.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Tests.Web;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace IncidentRoom.Tests.Live;

/// <summary>Real connections to the real app: who sees what, when, and what a dropped connection costs.</summary>
public sealed class LiveTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task NoteAsync(HttpClient browser, Guid incident)
    {
        using var response = await browser.PostAsJsonAsync(
            TestApp.Url($"/api/incidents/{incident}/notes"), new { requestId = Guid.NewGuid(), text = "note" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AChangeReachesEveryoneOnTheIncident()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var (ada, ben) = (await app.AddUserAsync("ada"), await app.AddUserAsync("ben"));
        var incident = await app.OpenIncidentAsync(ada, (ben, Roles.Viewer));
        using var writer = await app.SignedInAsync("ada");
        await using var first = new LiveBrowser(app, await app.CookieAsync("ada"), incident);
        await using var second = new LiveBrowser(app, await app.CookieAsync("ben"), incident);

        Assert.Equal(2, await first.ConnectAsync());
        Assert.Equal(2, await second.ConnectAsync());
        await NoteAsync(writer, incident);
        await NoteAsync(writer, incident);

        foreach (var browser in new[] { first, second })
        {
            await browser.WaitForAsync(4);
            Assert.Equal([1, 2, 3, 4], browser.Shown);
            // The new ones came by themselves and weren't fetched.
            Assert.Equal([3, 4], browser.Pushed);
        }
    }

    [Fact]
    public async Task EveryScreenEndsUpCompleteWhilePeopleWriteAndConnectionsDrop()
    {
        const int writers = 6;
        const int notesEach = 20;
        await using var app = await TestApp.StartAsync(postgres);
        var lead = await app.AddUserAsync("lead");
        var incident = await app.OpenIncidentAsync(lead);
        var cookie = await app.CookieAsync("lead");
        await using var steady = new LiveBrowser(app, cookie, incident);
        await using var flaky = new LiveBrowser(app, cookie, incident);
        await steady.ConnectAsync();
        await flaky.ConnectAsync();
        var store = app.Services.GetRequiredService<IncidentStore>();
        var feed = app.Services.GetRequiredService<LiveFeed>();

        // Straight to the store, because the limit on changes per person would get in the way.
        var writing = Task.WhenAll(Enumerable.Range(0, writers).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < notesEach; i++)
            {
                await store.AddNoteAsync(incident, Guid.NewGuid(), lead, "note", Ct);
                feed.Changed(incident);
            }
        }, Ct)));
        for (var i = 0; i < 5; i++)
        {
            await flaky.DropAsync();
            await Task.Delay(30, Ct);
            await flaky.ConnectAsync();
        }
        await writing;

        var all = Enumerable.Range(1, 1 + (writers * notesEach));
        await steady.WaitForAsync(all.Last());
        await flaky.WaitForAsync(all.Last());
        Assert.Equal(all, steady.Shown);
        Assert.Equal(all, flaky.Shown);
        // In order and without repeats over the wire too, for the one that never dropped.
        Assert.Equal(all.Skip(1), steady.Pushed);
    }

    [Fact]
    public async Task SomeoneRemovedWhileConnectedIsToldAndGetsNothingMore()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var (ada, ben) = (await app.AddUserAsync("ada"), await app.AddUserAsync("ben"));
        var incident = await app.OpenIncidentAsync(ada, (ben, Roles.Responder));
        using var lead = await app.SignedInAsync("ada");
        await using var stays = new LiveBrowser(app, await app.CookieAsync("ada"), incident);
        await using var removed = new LiveBrowser(app, await app.CookieAsync("ben"), incident);
        await stays.ConnectAsync();
        await removed.ConnectAsync();

        using var response = await lead.PostAsJsonAsync(
            TestApp.Url($"/api/incidents/{incident}/members/{ben}/remove"), new { requestId = Guid.NewGuid() }, Ct);
        await removed.ToldRemoved.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await NoteAsync(lead, incident);
        await stays.WaitForAsync(4);

        Assert.Equal([3, 4], stays.Pushed);
        Assert.Empty(removed.Pushed);
        await removed.DropAsync();
        Assert.Null(await removed.ConnectAsync());
    }

    [Theory]
    [InlineData("disabled_at = now()")]
    [InlineData("session_version = session_version + 1")]
    public async Task SomeoneWhoseSessionEndedGetsNothingMore(string change)
    {
        await using var app = await TestApp.StartAsync(postgres);
        var (ada, ben) = (await app.AddUserAsync("ada"), await app.AddUserAsync("ben"));
        var incident = await app.OpenIncidentAsync(ada, (ben, Roles.Responder));
        using var lead = await app.SignedInAsync("ada");
        await using var ended = new LiveBrowser(app, await app.CookieAsync("ben"), incident);
        await ended.ConnectAsync();

        await app.SqlAsync($"UPDATE users SET {change} WHERE display_name = 'ben'");
        await NoteAsync(lead, incident);
        await ended.ToldRemoved.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Empty(ended.Pushed);
    }

    [Fact]
    public async Task AnOutsiderCannotTellAnIncidentFromNoneAtAll()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ada = await app.AddUserAsync("ada");
        await app.AddUserAsync("outsider");
        var incident = await app.OpenIncidentAsync(ada);
        using var lead = await app.SignedInAsync("ada");
        var cookie = await app.CookieAsync("outsider");
        await using var real = new LiveBrowser(app, cookie, incident);
        await using var madeUp = new LiveBrowser(app, cookie, Guid.NewGuid());

        Assert.Null(await real.ConnectAsync());
        Assert.Null(await madeUp.ConnectAsync());
        await NoteAsync(lead, incident);
        await Task.Delay(300, Ct);

        Assert.Empty(real.Pushed);
        Assert.False(real.ToldRemoved.Task.IsCompleted);
    }

    [Theory]
    [InlineData(true, "https://evil.example.test")]
    [InlineData(true, null)]
    [InlineData(false, TestApp.Origin)]
    public async Task AnotherWebsiteOrNoSessionCannotConnect(bool signedIn, string? origin)
    {
        await using var app = await TestApp.StartAsync(postgres);
        await app.AddUserAsync("ada");
        await using var connection = LiveBrowser.Connection(app, signedIn ? await app.CookieAsync("ada") : null, origin);

        await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync(Ct));

        Assert.Equal(HubConnectionState.Disconnected, connection.State);
    }

    [Fact]
    public async Task OnePersonCanOnlyHoldSoManyConnections()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ada = await app.AddUserAsync("ada");
        var incident = await app.OpenIncidentAsync(ada);
        var cookie = await app.CookieAsync("ada");
        var open = Enumerable.Range(0, LiveFeed.ConnectionsPerPerson).Select(_ => new LiveBrowser(app, cookie, incident)).ToList();
        foreach (var browser in open)
        {
            Assert.Equal(1, await browser.ConnectAsync());
        }

        await using (var oneTooMany = new LiveBrowser(app, cookie, incident))
        {
            await Assert.ThrowsAnyAsync<Exception>(oneTooMany.ConnectAsync);
        }

        foreach (var browser in open)
        {
            await browser.DisposeAsync();
        }
    }
}
