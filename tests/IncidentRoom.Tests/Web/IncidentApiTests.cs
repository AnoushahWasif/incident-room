using System.Net;
using System.Net.Http.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;

namespace IncidentRoom.Tests.Web;

public sealed class IncidentApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpStatusCode> PostAsync(HttpClient browser, string path, object body)
    {
        using var response = await browser.PostAsJsonAsync(TestApp.Url(path), body, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task AnIncidentFromOpeningToClosing()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ada = await app.AddUserAsync("ada");
        var ben = await app.AddUserAsync("ben");
        using var browser = await app.SignedInAsync("ada");
        var id = Guid.CreateVersion7();
        var incident = $"/api/incidents/{id}";

        Assert.Equal(HttpStatusCode.OK, await PostAsync(browser, "/api/incidents", new { id, title = " Leaked key ", severity = 1 }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(browser, incident + "/members", new { requestId = Guid.NewGuid(), email = "BEN@example.test", role = "responder" }));
        // The author in the body is ignored: it's always whoever is signed in.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(browser, incident + "/notes", new { requestId = Guid.NewGuid(), text = "Key revoked\r\n<b>now</b> — تم", authorId = ben }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(browser, incident + "/close", new { requestId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(browser, incident + "/notes", new { requestId = Guid.NewGuid(), text = "late" }));

        var events = (await TestApp.JsonAsync(browser, incident + "/events?after=1")).EnumerateArray().ToList();
        Assert.Equal([2, 3, 4], events.Select(e => e.GetProperty("number").GetInt32()));
        Assert.Equal(["member.set", "note.added", "incident.closed"], events.Select(e => e.GetProperty("kind").GetString()));
        Assert.All(events, e => Assert.Equal(ada, e.GetProperty("authorId").GetGuid()));
        Assert.Equal("Key revoked\n<b>now</b> — تم", events[1].GetProperty("data").GetProperty("text").GetString());

        var details = await TestApp.JsonAsync(browser, incident);
        Assert.Equal("Leaked key", details.GetProperty("incident").GetProperty("title").GetString());
        Assert.Equal("closed", details.GetProperty("incident").GetProperty("status").GetString());
        Assert.Equal(["ada", "ben"], details.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        Assert.Equal(["ada", "ben"], details.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(id, Assert.Single((await TestApp.JsonAsync(browser, "/api/incidents")).EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task BadInputIsExplainedAndNeverAServerError()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ada = await app.AddUserAsync("ada");
        using var browser = await app.SignedInAsync("ada");
        var incident = $"/api/incidents/{await app.OpenIncidentAsync(ada)}";
        var (id, requestId) = (Guid.NewGuid(), Guid.NewGuid());

        (string Path, object Body)[] bad =
        [
            ("/api/incidents", new { }),
            ("/api/incidents", new { id = Guid.Empty, title = "x", severity = 1 }),
            ("/api/incidents", new { id, title = "  ", severity = 1 }),
            ("/api/incidents", new { id, title = new string('x', 201), severity = 1 }),
            ("/api/incidents", new { id, title = "two\nlines", severity = 1 }),
            ("/api/incidents", new { id, title = "x", severity = 0 }),
            ("/api/incidents", new { id, title = "x", severity = 99999 }),
            ("/api/incidents", new { id = "not an id", title = "x", severity = 1 }),
            (incident + "/notes", new { text = "no request id" }),
            (incident + "/notes", new { requestId, text = "" }),
            (incident + "/notes", new { requestId, text = new string('x', 4001) }),
            (incident + "/notes", new { requestId, text = "null \0 character" }),
            (incident + "/members", new { requestId, email = TestApp.EmailOf("nobody"), role = "viewer" }),
            (incident + "/members", new { requestId, email = "a\0@example.test", role = "viewer" }),
            (incident + "/members", new { requestId, email = TestApp.EmailOf("ada"), role = "owner" }),
            (incident + "/close", new { }),
            (incident + "/severity", new { requestId, severity = 5, basedOn = 1 }),
            (incident + "/severity", new { requestId, severity = 2 }),
            (incident + "/tasks", new { requestId, title = "" }),
            (incident + "/tasks", new { requestId, title = "x", assigneeId = Guid.NewGuid() }),
            (incident + $"/tasks/{Guid.NewGuid()}", new { requestId, title = "x", basedOn = 1 }),
            (incident + $"/tasks/{Guid.NewGuid()}", new { requestId, title = "x", done = true }),
        ];
        foreach (var (path, body) in bad)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(browser, path, body));
        }

        Assert.Equal(HttpStatusCode.BadRequest, await TestApp.StatusAsync(browser, incident + "/events?after=-1"));
        Assert.Equal(HttpStatusCode.BadRequest, await TestApp.StatusAsync(browser, incident + "/events?after=x"));
        // The longest note allowed, in letters that take the most room, still fits.
        Assert.Equal(HttpStatusCode.OK, await PostAsync(browser, incident + "/notes", new { requestId, text = new string('漢', 4000) }));
    }

    [Fact]
    public async Task AFloodOfChangesFromOnePersonIsSlowedDownForThemOnly()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ada = await app.AddUserAsync("ada");
        var ben = await app.AddUserAsync("ben");
        using var flooding = await app.SignedInAsync("ada");
        using var other = await app.SignedInAsync("ben");
        var notes = $"/api/incidents/{await app.OpenIncidentAsync(ada, (ben, Roles.Responder))}/notes";

        var statuses = await Task.WhenAll(Enumerable.Range(0, 260).Select(_ => PostAsync(flooding, notes, new { })));

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(other, notes, new { requestId = Guid.NewGuid(), text = "still here" }));
    }
}
