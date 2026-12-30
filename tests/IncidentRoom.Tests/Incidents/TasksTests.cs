using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Tests.Web;

namespace IncidentRoom.Tests.Incidents;

/// <summary>Two people changing the same thing: one is saved, and the other finds out.</summary>
public sealed class TasksTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IncidentEvent> AddTaskAsync(Room room, Guid incident, Guid? assignee = null)
    {
        var added = await room.Store.AddTaskAsync(incident, Guid.NewGuid(), room.Users[0], "Call the bank", assignee, Ct);
        Assert.Equal(ChangeOutcome.Added, added.Outcome);
        return added.Saved!;
    }

    [Fact]
    public async Task OfManyEditsAtOnceOneIsSavedAndTheRestAreTold()
    {
        await using var room = await Room.CreateAsync(postgres, 8);
        var id = await room.OpenIncidentAsync();
        var task = await AddTaskAsync(room, id);

        var results = await Task.WhenAll(room.Users.Select((user, i) => Task.Run(
            () => room.Store.ChangeTaskAsync(
                id, Guid.NewGuid(), user, task.RequestId, new TaskState($"Title {i}", user, false), task.Number, Ct), Ct)));

        var saved = Assert.Single(results, r => r.Outcome == ChangeOutcome.Added).Saved!;
        var refused = results.Where(r => r.Outcome != ChangeOutcome.Added).ToList();
        Assert.All(refused, r => Assert.Equal((ChangeOutcome.ChangedMeanwhile, saved.Number), (r.Outcome, r.ChangedAt)));
        Assert.Equal(3, (await room.ReadAsync(id, 0, 10, Ct)).Count);
        // Having seen it, one of them can still have it their way.
        var after = await room.Store.ChangeTaskAsync(
            id, Guid.NewGuid(), room.Users[1], task.RequestId, new TaskState("Mine after all", null, true), saved.Number, Ct);
        Assert.Equal(ChangeOutcome.Added, after.Outcome);
    }

    [Fact]
    public async Task TickingOffWhatSomeoneElseJustTickedOffIsNoDisagreement()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var task = await AddTaskAsync(room, id);
        var done = new TaskState("Call the bank", null, true);
        await room.Store.ChangeTaskAsync(id, Guid.NewGuid(), room.Users[0], task.RequestId, done, task.Number, Ct);

        var second = await room.Store.ChangeTaskAsync(id, Guid.NewGuid(), room.Users[1], task.RequestId, done, task.Number, Ct);

        Assert.Equal(ChangeOutcome.NothingToChange, second.Outcome);
    }

    [Fact]
    public async Task ARepeatIsARepeatEvenAfterSomeoneElseChangedTheTask()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var task = await AddTaskAsync(room, id);
        var request = Guid.NewGuid();
        Task<ChangeResult> SendAsync() => room.Store.ChangeTaskAsync(
            id, request, room.Users[0], task.RequestId, new TaskState("Call both banks", null, false), task.Number, Ct);
        var first = await SendAsync();
        await room.Store.ChangeTaskAsync(
            id, Guid.NewGuid(), room.Users[1], task.RequestId, new TaskState("Never mind", null, true), first.Saved!.Number, Ct);

        var again = await SendAsync();

        Assert.Equal((ChangeOutcome.Repeated, first.Saved), (again.Outcome, again.Saved));
    }

    [Fact]
    public async Task SomeoneWhoLeavesIsTakenOffTheirTasks()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var (lead, other) = (room.Users[0], room.Users[1]);
        var task = await AddTaskAsync(room, id, other);

        var removed = await room.Store.RemoveMemberAsync(id, Guid.NewGuid(), lead, other, Ct);
        var stale = await room.Store.ChangeTaskAsync(
            id, Guid.NewGuid(), lead, task.RequestId, new TaskState("Call the bank", other, true), task.Number, Ct);
        var backToThem = await room.Store.ChangeTaskAsync(
            id, Guid.NewGuid(), lead, task.RequestId, new TaskState("Call the bank", other, false), removed.Saved!.Number, Ct);

        // The removal is what changed the task last.
        Assert.Equal((ChangeOutcome.ChangedMeanwhile, removed.Saved.Number), (stale.Outcome, stale.ChangedAt));
        Assert.Equal(ChangeOutcome.CannotBeAssigned, backToThem.Outcome);
    }

    [Fact]
    public async Task ViewersAndOutsidersCannotBeGivenATask()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var (lead, viewer) = (room.Users[0], room.Users[1]);
        await room.Store.SetMemberAsync(id, Guid.NewGuid(), lead, viewer, Roles.Viewer, Ct);

        foreach (var assignee in new[] { viewer, Guid.NewGuid() })
        {
            var result = await room.Store.AddTaskAsync(id, Guid.NewGuid(), lead, "Call the bank", assignee, Ct);
            Assert.Equal(ChangeOutcome.CannotBeAssigned, result.Outcome);
        }
    }

    [Fact]
    public async Task ATaskIsOnlyFoundOnItsOwnIncident()
    {
        await using var room = await Room.CreateAsync(postgres);
        var (here, there) = (await room.OpenIncidentAsync(), await room.OpenIncidentAsync());
        var task = await AddTaskAsync(room, there);

        var change = await room.Store.ChangeTaskAsync(
            here, Guid.NewGuid(), room.Users[0], task.RequestId, new TaskState("Mine now", null, false), task.Number, Ct);
        var sameId = await room.Store.AddTaskAsync(here, task.RequestId, room.Users[0], "Same id", null, Ct);

        Assert.Equal((ChangeOutcome.NoSuchTask, ChangeOutcome.RequestIdReused), (change.Outcome, sameId.Outcome));
    }

    [Fact]
    public async Task TwoLeadsChangingTheSeverityAtOnce()
    {
        await using var app = await TestApp.StartAsync(postgres);
        var (ada, ben) = (await app.AddUserAsync("ada"), await app.AddUserAsync("ben"));
        var incident = await app.OpenIncidentAsync(ada, (ben, Roles.Lead));
        using var first = await app.SignedInAsync("ada");
        using var second = await app.SignedInAsync("ben");
        var path = TestApp.Url($"/api/incidents/{incident}/severity");

        using var saved = await first.PostAsJsonAsync(path, new { requestId = Guid.NewGuid(), severity = 3, basedOn = 1 }, Ct);
        using var refused = await second.PostAsJsonAsync(path, new { requestId = Guid.NewGuid(), severity = 2, basedOn = 1 }, Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Conflict), (saved.StatusCode, refused.StatusCode));
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Someone else changed this first", problem.GetProperty("title").GetString());
        Assert.Equal(3, problem.GetProperty("changedAt").GetInt32());
        Assert.Equal(3, (await TestApp.JsonAsync(second, $"/api/incidents/{incident}"))
            .GetProperty("incident").GetProperty("severity").GetInt32());
    }
}
