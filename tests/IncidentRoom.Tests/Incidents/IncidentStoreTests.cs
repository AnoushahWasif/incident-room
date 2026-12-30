using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using Npgsql;

namespace IncidentRoom.Tests.Incidents;

/// <summary>Numbers run 1, 2, 3 with none missing or repeated, whoever writes at once and whatever fails halfway.</summary>
public sealed class IncidentStoreTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<int> Numbers(IEnumerable<IncidentEvent> events) => events.Select(e => e.Number);

    [Fact]
    public async Task OpeningMakesTheFirstEventAndTheAuthorLead()
    {
        await using var room = await Room.CreateAsync(postgres);

        var id = await room.OpenIncidentAsync();

        var opened = Assert.Single(await room.ReadAsync(id, 0, 10, Ct));
        Assert.Equal((EventKinds.Opened, room.Users[0], 1), (opened.Kind, opened.AuthorId, opened.Number));
        Assert.Equal("""{"title": "Laptop stolen from a car", "severity": 2}""", opened.Data);
        await using var app = await room.Db.OpenAsAppAsync();
        await using var role = new NpgsqlCommand("SELECT user_id, role FROM incident_members WHERE role = 'lead'", app);
        await using var reader = await role.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal((room.Users[0], "lead"), (reader.GetGuid(0), reader.GetString(1)));
        Assert.False(await reader.ReadAsync(Ct));
    }

    [Fact]
    public async Task ManyWritersAtOnceLeaveNoGapAndNoRepeat()
    {
        const int writers = 20;
        const int notesEach = 10;
        await using var room = await Room.CreateAsync(postgres, writers);
        Guid[] incidents = [await room.OpenIncidentAsync(), await room.OpenIncidentAsync()];

        var results = await Task.WhenAll(room.Users.Select(author => Task.Run(async () =>
        {
            var mine = new List<ChangeResult>();
            for (var i = 0; i < notesEach; i++)
            {
                mine.Add(await room.Store.AddNoteAsync(incidents[i % 2], Guid.NewGuid(), author, $"note {i}", Ct));
            }
            return mine;
        }, Ct)));

        Assert.All(results.SelectMany(r => r), r => Assert.Equal(ChangeOutcome.Added, r.Outcome));
        foreach (var incident in incidents)
        {
            var saved = await room.ReadAsync(incident, 0, IncidentStore.MaxPage, Ct);
            Assert.Equal(Enumerable.Range(1, 1 + (writers * notesEach / 2)), Numbers(saved));
            Assert.Equal(saved.OrderBy(e => e.At), saved);
            // What each writer was told is what everyone else will read.
            var told = results.SelectMany(r => r).Select(r => r.Saved!).Where(e => e.IncidentId == incident);
            Assert.Equal(saved.Skip(1), told.OrderBy(e => e.Number));
        }
    }

    [Fact]
    public async Task AStuckIncidentDoesNotTakeTheConnectionsOfTheOthers()
    {
        await using var room = await Room.CreateAsync(postgres);
        var (stuck, other) = (await room.OpenIncidentAsync(), await room.OpenIncidentAsync());
        await using var few = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(room.Db.AppConnectionString)
        {
            Pooling = true,
            MaxPoolSize = 3,
            Timeout = 5,
        });
        var store = new IncidentStore(few);
        await using var holder = await room.Db.OpenAsAppAsync();
        await using var holding = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM incidents WHERE id = $1 FOR UPDATE", holder, holding))
        {
            hold.Parameters.Add(new NpgsqlParameter { Value = stuck });
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var waiting = Enumerable.Range(0, 10)
            .Select(_ => store.AddNoteAsync(stuck, Guid.NewGuid(), room.Users[0], "waiting", Ct)).ToList();
        await Task.Delay(200, Ct);
        var elsewhere = await store.AddNoteAsync(other, Guid.NewGuid(), room.Users[0], "not affected", Ct);
        Assert.DoesNotContain(waiting, w => w.IsCompleted);
        await holding.RollbackAsync(Ct);

        Assert.Equal(ChangeOutcome.Added, elsewhere.Outcome);
        Assert.All(await Task.WhenAll(waiting), w => Assert.Equal(ChangeOutcome.Added, w.Outcome));
    }

    [Fact]
    public async Task SomeoneReadingMeanwhileNeverSeesALaterEventBeforeAnEarlierOne()
    {
        await using var room = await Room.CreateAsync(postgres, 8);
        var id = await room.OpenIncidentAsync();
        var writing = Task.WhenAll(room.Users.Select(author => Task.Run(async () =>
        {
            for (var i = 0; i < 15; i++)
            {
                await room.Store.AddNoteAsync(id, Guid.NewGuid(), author, "note", Ct);
            }
        }, Ct)));

        // Keeps only what's new each time, as a browser does. A number that turned up late would be lost for good.
        var seen = new List<int>();
        while (true)
        {
            var done = writing.IsCompleted;
            seen.AddRange(Numbers(await room.ReadAsync(id, seen.LastOrDefault(), IncidentStore.MaxPage, Ct)));
            if (done)
            {
                break;
            }
        }

        await writing;
        Assert.Equal(Enumerable.Range(1, 1 + (8 * 15)), seen);
    }

    [Fact]
    public async Task AChangeThatFailsGivesItsNumberBack()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();

        // The trigger has already handed out number 2 when the table refuses a note this long.
        await Assert.ThrowsAsync<PostgresException>(
            () => room.Store.AddNoteAsync(id, Guid.NewGuid(), room.Users[1], new string('x', 25_000), Ct));
        var next = await room.Store.AddNoteAsync(id, Guid.NewGuid(), room.Users[1], "still here", Ct);

        Assert.Equal(2, next.Saved!.Number);
    }

    [Fact]
    public async Task TheSameRequestSentManyTimesIsSavedOnce()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var request = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(
            () => room.Store.AddNoteAsync(id, request, room.Users[1], "Called the bank", Ct), Ct)));

        Assert.Single(results, r => r.Outcome == ChangeOutcome.Added);
        Assert.Equal(11, results.Count(r => r.Outcome == ChangeOutcome.Repeated));
        // Everyone gets the saved event, so a sender whose first answer was lost still learns its number.
        Assert.Single(results.Select(r => r.Saved).Distinct());
        Assert.Equal([1, 2], Numbers(await room.ReadAsync(id, 0, 10, Ct)));
    }

    [Fact]
    public async Task OpeningTheSameIncidentTwiceAtOnceOpensOne()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = Guid.CreateVersion7();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () => room.Store.OpenAsync(id, room.Users[0], "Leaked key", 1, Ct), Ct)));

        Assert.Single(results, r => r.Outcome == ChangeOutcome.Added);
        Assert.Equal(7, results.Count(r => r.Outcome == ChangeOutcome.Repeated));
        Assert.Single(await room.ReadAsync(id, 0, 10, Ct));
    }

    [Fact]
    public async Task ARequestIdUsedForSomethingElseIsRefused()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var request = Guid.NewGuid();
        await room.Store.AddNoteAsync(id, request, room.Users[0], "first", Ct);

        var otherText = await room.Store.AddNoteAsync(id, request, room.Users[0], "second", Ct);
        var otherAuthor = await room.Store.AddNoteAsync(id, request, room.Users[1], "first", Ct);
        var otherTitle = await room.Store.OpenAsync(id, room.Users[0], "Something else", 2, Ct);

        // And it doesn't hand over what the first one saved.
        var refused = new ChangeResult(ChangeOutcome.RequestIdReused, null);
        Assert.Equal([refused, refused, refused], new[] { otherText, otherAuthor, otherTitle });
        Assert.Equal([1, 2], Numbers(await room.ReadAsync(id, 0, 10, Ct)));
    }

    [Fact]
    public async Task AnUnknownIncidentIsSaidSo()
    {
        await using var room = await Room.CreateAsync(postgres);

        var result = await room.Store.AddNoteAsync(Guid.NewGuid(), Guid.NewGuid(), room.Users[0], "hello?", Ct);

        Assert.Equal(new ChangeResult(ChangeOutcome.NoSuchIncident, null), result);
        Assert.Null(await room.Store.ReadAfterAsync(Guid.NewGuid(), room.Users[0], 0, 10, Ct));
    }

    [Fact]
    public async Task CatchingUpGoesPageByPage()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        for (var i = 0; i < 4; i++)
        {
            await room.Store.AddNoteAsync(id, Guid.NewGuid(), room.Users[0], $"note {i}", Ct);
        }

        Assert.Equal([3, 4], Numbers(await room.ReadAsync(id, 2, 2, Ct)));
        Assert.Equal([5], Numbers(await room.ReadAsync(id, 4, 2, Ct)));
        Assert.Empty(await room.ReadAsync(id, 5, 2, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => room.ReadAsync(id, -1, 2, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => room.ReadAsync(id, 0, 0, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => room.ReadAsync(id, 0, IncidentStore.MaxPage + 1, Ct));
    }
}
