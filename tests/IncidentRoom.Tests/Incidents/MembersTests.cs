using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;

namespace IncidentRoom.Tests.Incidents;

/// <summary>Who is on an incident, and what happens when that changes at a bad moment.</summary>
public sealed class MembersTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoLeadsSteppingDownAtOnceLeaveOne()
    {
        await using var room = await Room.CreateAsync(postgres);
        var (first, second) = (room.Users[0], room.Users[1]);
        for (var round = 0; round < 10; round++)
        {
            var id = await room.OpenIncidentAsync();
            await room.Store.SetMemberAsync(id, Guid.NewGuid(), first, second, Roles.Lead, Ct);

            // Each asks to remove the other, so whoever comes second is no longer on the incident.
            var results = await Task.WhenAll(
                Task.Run(() => room.Store.RemoveMemberAsync(id, Guid.NewGuid(), first, second, Ct), Ct),
                Task.Run(() => room.Store.RemoveMemberAsync(id, Guid.NewGuid(), second, first, Ct), Ct));

            Assert.Equal([ChangeOutcome.Added, ChangeOutcome.NoSuchIncident], results.Select(r => r.Outcome).Order());
        }
    }

    [Fact]
    public async Task TheLastLeadCannotLeaveOrStepDown()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var lead = room.Users[0];

        var leave = await room.Store.RemoveMemberAsync(id, Guid.NewGuid(), lead, lead, Ct);
        var stepDown = await room.Store.SetMemberAsync(id, Guid.NewGuid(), lead, lead, Roles.Viewer, Ct);

        Assert.Equal((ChangeOutcome.LastLead, ChangeOutcome.LastLead), (leave.Outcome, stepDown.Outcome));
        Assert.Single(await room.ReadAsync(id, 0, 10, Ct));
    }

    [Fact]
    public async Task SomeoneRemovedCanNeitherWriteNorRead()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var (lead, other) = (room.Users[0], room.Users[1]);
        var request = Guid.NewGuid();
        await room.Store.AddNoteAsync(id, request, other, "before", Ct);

        await room.Store.RemoveMemberAsync(id, Guid.NewGuid(), lead, other, Ct);

        // Even a repeat of what they sent before says nothing about the incident.
        Assert.Equal(ChangeOutcome.NoSuchIncident, (await room.Store.AddNoteAsync(id, request, other, "before", Ct)).Outcome);
        Assert.Null(await room.Store.ReadAfterAsync(id, other, 0, 10, Ct));
        Assert.Null(await room.Store.GetAsync(id, other, Ct));
        Assert.Empty(await room.Store.ListAsync(other, Ct));
    }

    [Fact]
    public async Task TheTimelineStillNamesSomeoneWhoWasRemoved()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var (lead, other) = (room.Users[0], room.Users[1]);
        await room.Store.RemoveMemberAsync(id, Guid.NewGuid(), lead, other, Ct);

        var details = await room.Store.GetAsync(id, lead, Ct);

        Assert.Equal(lead, Assert.Single(details!.Members).UserId);
        Assert.Equal(new[] { lead, other }.Order(), details.People.Select(p => p.Id).Order());
    }

    [Fact]
    public async Task AClosedIncidentTakesNoMoreChangesButClosingAgainIsARepeat()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var lead = room.Users[0];
        var request = Guid.NewGuid();

        var close = await room.Store.CloseAsync(id, request, lead, Ct);
        var again = await room.Store.CloseAsync(id, request, lead, Ct);
        var note = await room.Store.AddNoteAsync(id, Guid.NewGuid(), lead, "one more thing", Ct);

        Assert.Equal(
            [ChangeOutcome.Added, ChangeOutcome.Repeated, ChangeOutcome.IncidentClosed],
            new[] { close, again, note }.Select(r => r.Outcome));
        Assert.Equal(close.Saved, again.Saved);
        var details = await room.Store.GetAsync(id, lead, Ct);
        Assert.Equal(("closed", 2), (details!.Incident.Status, details.Incident.LastEvent));
    }

    [Fact]
    public async Task ChangesThatChangeNothingAreNotEvents()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var (lead, other) = (room.Users[0], room.Users[1]);

        var same = await room.Store.SetMemberAsync(id, Guid.NewGuid(), lead, other, Roles.Responder, Ct);
        var stranger = await room.Store.RemoveMemberAsync(id, Guid.NewGuid(), lead, Guid.NewGuid(), Ct);
        var nobody = await room.Store.SetMemberAsync(id, Guid.NewGuid(), lead, Guid.NewGuid(), Roles.Viewer, Ct);

        Assert.Equal(
            [ChangeOutcome.NothingToChange, ChangeOutcome.NothingToChange, ChangeOutcome.NoSuchUser],
            new[] { same, stranger, nobody }.Select(r => r.Outcome));
        Assert.Single(await room.ReadAsync(id, 0, 10, Ct));
    }
}
