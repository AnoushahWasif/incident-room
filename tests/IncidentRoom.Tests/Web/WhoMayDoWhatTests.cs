using System.Net.Http.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IncidentRoom.Tests.Web;

/// <summary>Every endpoint, tried as every kind of person. A new endpoint without a line here fails the last test.</summary>
public sealed class WhoMayDoWhatTests(PostgresFixture postgres)
{
    private sealed record Row(string Endpoint, int Nobody, int Disabled, int Outsider, int Viewer, int Responder, int Lead);

    // An outsider is signed in but not on the incident, and gets the same 404 as for one that doesn't exist.
    private static readonly Row[] Rows =
    [
        //                                                        nobody disabled outsider viewer responder lead
        new("GET /health/live",                                      200, 200, 200, 200, 200, 200),
        new("GET /api/session",                                      401, 401, 200, 200, 200, 200),
        new("GET /api/incidents",                                    401, 401, 200, 200, 200, 200),
        new("POST /api/incidents",                                   401, 401, 200, 200, 200, 200),
        new("GET /api/incidents/{id:guid}",                          401, 401, 404, 200, 200, 200),
        new("GET /api/incidents/{id:guid}/events",                   401, 401, 404, 200, 200, 200),
        new("POST /api/incidents/{id:guid}/notes",                   401, 401, 404, 403, 200, 200),
        new("POST /api/incidents/{id:guid}/tasks",                   401, 401, 404, 403, 200, 200),
        new("POST /api/incidents/{id:guid}/tasks/{taskId:guid}",     401, 401, 404, 403, 200, 200),
        new("POST /api/incidents/{id:guid}/severity",                401, 401, 404, 403, 403, 200),
        new("POST /api/incidents/{id:guid}/members",                 401, 401, 404, 403, 403, 200),
        new("POST /api/incidents/{id:guid}/members/{userId:guid}/remove", 401, 401, 404, 403, 403, 200),
        new("POST /api/incidents/{id:guid}/close",                   401, 401, 404, 403, 403, 200),
        // Last, because it ends the session. Signing in has its own tests.
        new("DELETE /api/session",                                   401, 401, 204, 204, 204, 204),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("nobody")]
    [InlineData("disabled")]
    [InlineData("outsider")]
    [InlineData("viewer")]
    [InlineData("responder")]
    [InlineData("lead")]
    public async Task EachPersonGetsExactlyWhatTheTableSays(string who)
    {
        await using var app = await TestApp.StartAsync(postgres);
        var ids = new Dictionary<string, Guid>();
        foreach (var name in new[] { "lead", "responder", "viewer", "outsider", "disabled", "extra", "newcomer" })
        {
            ids[name] = await app.AddUserAsync(name);
        }
        var incident = await app.OpenIncidentAsync(
            ids["lead"], (ids["responder"], Roles.Responder), (ids["viewer"], Roles.Viewer), (ids["disabled"], Roles.Lead),
            (ids["extra"], Roles.Viewer));
        var task = await app.Services.GetRequiredService<IncidentStore>().AddTaskAsync(
            incident, Guid.NewGuid(), ids["lead"], "Call the bank", null, Ct);
        using var browser = who == "nobody" ? app.Browser() : await app.SignedInAsync(who);
        await app.SqlAsync("UPDATE users SET disabled_at = now() WHERE display_name = 'disabled'");

        var actual = new List<string>();
        foreach (var row in Rows)
        {
            using var request = Request(row.Endpoint, incident, ids["extra"], task.Saved!);
            using var response = await browser.SendAsync(request, Ct);
            actual.Add($"{row.Endpoint} {(int)response.StatusCode}");
        }

        Assert.Equal(Rows.Select(r => $"{r.Endpoint} {Expected(r, who)}"), actual);
    }

    [Fact]
    public async Task EveryEndpointIsInTheTable()
    {
        await using var app = await TestApp.StartAsync(postgres);

        // The live connection and the page have their own tests, in LiveTests and PageTests.
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => !e.RoutePattern.RawText!.StartsWith(LiveHub.Path, StringComparison.Ordinal)
                && e.RoutePattern.RawText != "{*path:nonfile}")
            .Select(e => $"{Assert.Single(e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods)} /{e.RoutePattern.RawText!.Trim('/')}");

        Assert.Equal(Rows.Select(r => r.Endpoint).Append("POST /api/session").Order(), endpoints.Order());
    }

    private static int Expected(Row row, string who) => who switch
    {
        "nobody" => row.Nobody,
        "disabled" => row.Disabled,
        "outsider" => row.Outsider,
        "viewer" => row.Viewer,
        "responder" => row.Responder,
        _ => row.Lead,
    };

    private static HttpRequestMessage Request(string endpoint, Guid incident, Guid member, IncidentEvent task)
    {
        var (method, route) = (endpoint.Split(' ')[0], endpoint.Split(' ')[1]);
        var request = new HttpRequestMessage(new HttpMethod(method), TestApp.Url(route
            .Replace("{id:guid}", incident.ToString(), StringComparison.Ordinal)
            .Replace("{taskId:guid}", task.RequestId.ToString(), StringComparison.Ordinal)
            .Replace("{userId:guid}", member.ToString(), StringComparison.Ordinal)));
        if (method == "POST")
        {
            // Enough to be valid for each of them.
            request.Content = JsonContent.Create(new
            {
                id = Guid.NewGuid(),
                requestId = Guid.NewGuid(),
                title = "Another one",
                severity = 3,
                text = "A note",
                email = TestApp.EmailOf("newcomer"),
                role = Roles.Viewer,
                done = true,
                // The severity was set by the first event, and the task by the one that added it.
                basedOn = endpoint.EndsWith("severity", StringComparison.Ordinal) ? 1 : task.Number,
            });
        }
        return request;
    }
}
