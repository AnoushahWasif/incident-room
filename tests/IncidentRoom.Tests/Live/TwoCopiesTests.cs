using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Tests.Web;
using IncidentRoom.Web.Live;

namespace IncidentRoom.Tests.Live;

/// <summary>Two copies of the server on one database.</summary>
public sealed class TwoCopiesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpStatusCode> NoteAsync(HttpClient browser, Guid incident, Guid requestId)
    {
        using var response = await browser.PostAsJsonAsync(
            TestApp.Url($"/api/incidents/{incident}/notes"), new { requestId, text = "note" }, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task AChangeThroughOneCopyReachesPeopleOnTheOther()
    {
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        await using var first = new TestApp(db);
        await using var second = new TestApp(db);
        var ada = await first.AddUserAsync("ada");
        var incident = await first.OpenIncidentAsync(ada);
        using var writer = await first.SignedInAsync("ada");
        await using var elsewhere = new LiveBrowser(second, await second.CookieAsync("ada"), incident);
        await elsewhere.ConnectAsync();

        Assert.Equal(HttpStatusCode.OK, await NoteAsync(writer, incident, Guid.NewGuid()));
        await elsewhere.WaitForAsync(2);

        Assert.Equal([2], elsewhere.Pushed);
    }

    [Fact]
    public async Task ACopyThatLosesItsListeningConnectionSendsWhatItMissed()
    {
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        await using var app = new TestApp(db);
        var ada = await app.AddUserAsync("ada");
        var incident = await app.OpenIncidentAsync(ada);
        using var writer = await app.SignedInAsync("ada");
        await using var browser = new LiveBrowser(app, await app.CookieAsync("ada"), incident);
        await browser.ConnectAsync();
        // Seen live first, so the listener is known to be up before it's cut.
        await NoteAsync(writer, incident, Guid.NewGuid());
        await browser.WaitForAsync(2);

        for (var number = 3; number <= 5; number++)
        {
            await app.SqlAsync(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity " +
                $"WHERE datname = current_database() AND application_name = '{ChangeListener.ConnectionName}'");
            await NoteAsync(writer, incident, Guid.NewGuid());
            await browser.WaitForAsync(number);
        }

        Assert.Equal([2, 3, 4, 5], browser.Pushed);
    }

    [Fact]
    public async Task KillingACopyWhilePeopleWriteLosesNothingAndSavesNothingTwice()
    {
        const int notesEach = 40;
        string[] names = ["ada", "ben", "cleo", "dev"];
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        await using var setup = new TestApp(db);
        var ids = new List<Guid>();
        foreach (var name in names)
        {
            ids.Add(await setup.AddUserAsync(name));
        }
        var incident = await setup.OpenIncidentAsync(ids[0], [.. ids.Skip(1).Select(id => (id, Roles.Responder))]);
        var cookies = new List<string>();
        foreach (var name in names)
        {
            cookies.Add(await setup.CookieAsync(name));
        }
        await using var doomed = await RealServer.StartAsync(db);
        await using var survivor = await RealServer.StartAsync(db);
        await using var watchingDoomed = new LiveBrowser(doomed.For(cookies[0]), incident);
        await using var watchingSurvivor = new LiveBrowser(survivor.For(cookies[1]), incident);
        Assert.Equal(4, await watchingDoomed.ConnectAsync());
        Assert.Equal(4, await watchingSurvivor.ConnectAsync());

        // Everyone writes through the copy that dies. When it stops answering they can't know whether their last note
        // was saved, so they send it again to the other one with the same request id.
        var sent = new ConcurrentBag<Guid>();
        var resent = 0;
        var writing = Task.WhenAll(cookies.Select(cookie => Task.Run(async () =>
        {
            var server = doomed.Browser(cookie);
            for (var i = 0; i < notesEach; i++)
            {
                var requestId = Guid.NewGuid();
                try
                {
                    Assert.Equal(HttpStatusCode.OK, await NoteAsync(server, incident, requestId));
                }
                catch (HttpRequestException)
                {
                    Interlocked.Increment(ref resent);
                    server = survivor.Browser(cookie);
                    Assert.Equal(HttpStatusCode.OK, await NoteAsync(server, incident, requestId));
                }
                sent.Add(requestId);
            }
        }, Ct)));
        while (sent.Count < names.Length * notesEach / 3)
        {
            await Task.Delay(5, Ct);
        }
        doomed.Kill();
        await watchingDoomed.MoveToAsync(survivor.For(cookies[0]));
        await writing;

        // Otherwise the kill came too late to interrupt anyone, and this proved nothing.
        Assert.Equal(names.Length, resent);
        var all = Enumerable.Range(1, 4 + (names.Length * notesEach)).ToList();
        await watchingDoomed.WaitForAsync(all[^1]);
        await watchingSurvivor.WaitForAsync(all[^1]);
        Assert.Equal(all, watchingDoomed.Shown);
        Assert.Equal(all, watchingSurvivor.Shown);
        var saved = await survivor.Browser(cookies[0]).GetFromJsonAsync<JsonElement[]>(
            TestApp.Url($"/api/incidents/{incident}/events?after=4"), Ct);
        Assert.Equal(sent.Order(), saved!.Select(e => e.GetProperty("requestId").GetGuid()).Order());
    }
}
