using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Tests.Incidents;
using IncidentRoom.Web.Incidents;
using IncidentRoom.Web.Live;
using Microsoft.Extensions.Logging.Abstractions;

namespace IncidentRoom.Tests.Live;

public sealed class LiveFeedTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AStuckConnectionIsCutAndHoldsNobodyUp()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var feed = new LiveFeed(room.Store, NullLogger<LiveFeed>.Instance);
        var never = new TaskCompletionSource();
        var cut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var got = new List<int>();
        var stuck = new Watcher(room.Users[0], 1, _ => never.Task, () => cut.TrySetResult());
        var healthy = new Watcher(room.Users[1], 1, message =>
        {
            got.AddRange(((IEnumerable<EventView>)message.Arguments[1]!).Select(e => e.Number));
            return Task.CompletedTask;
        }, () => Assert.Fail("The healthy one was cut."));
        Assert.True(feed.Connect(stuck) && feed.Connect(healthy));
        await feed.JoinAsync(id, stuck, Ct);
        await feed.JoinAsync(id, healthy, Ct);

        // Joining sends what's new, so every round is a message of its own.
        var rounds = Watcher.QueueLength + 5;
        for (var i = 0; i < rounds; i++)
        {
            await room.Store.AddNoteAsync(id, Guid.NewGuid(), room.Users[0], "note", Ct);
            await feed.JoinAsync(id, healthy, Ct);
        }

        await cut.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        feed.Disconnect(stuck);
        for (var i = 0; i < 100 && got.Count < rounds; i++)
        {
            await Task.Delay(20, Ct);
        }
        Assert.Equal(Enumerable.Range(2, rounds), got);
        feed.Disconnect(healthy);
    }

    [Fact]
    public async Task AnOutsiderAskingWhileSomethingNewIsSentIsToldNothing()
    {
        await using var room = await Room.CreateAsync(postgres);
        var id = await room.OpenIncidentAsync();
        var feed = new LiveFeed(room.Store, NullLogger<LiveFeed>.Instance);
        var told = new List<string>();
        var member = new Watcher(room.Users[0], 1, _ => Task.CompletedTask, () => { });
        var outsider = new Watcher(Guid.NewGuid(), 1, message =>
        {
            told.Add(message.Method);
            return Task.CompletedTask;
        }, () => { });
        Assert.True(feed.Connect(member) && feed.Connect(outsider));
        await feed.JoinAsync(id, member, Ct);
        // Saved but not sent yet, so the outsider's own question is what sends it.
        await room.Store.AddNoteAsync(id, Guid.NewGuid(), room.Users[0], "note", Ct);

        Assert.Null(await feed.JoinAsync(id, outsider, Ct));
        await Task.Delay(100, Ct);

        // Even "you were removed" would give away that the incident exists.
        Assert.Empty(told);
        feed.Disconnect(member);
        feed.Disconnect(outsider);
    }

    [Fact]
    public async Task OneConnectionCanOnlyFollowSoManyIncidents()
    {
        await using var room = await Room.CreateAsync(postgres);
        var feed = new LiveFeed(room.Store, NullLogger<LiveFeed>.Instance);
        var watcher = new Watcher(room.Users[0], 1, _ => Task.CompletedTask, () => { });
        Assert.True(feed.Connect(watcher));
        var ids = new List<Guid>();
        for (var i = 0; i <= LiveFeed.IncidentsPerConnection; i++)
        {
            ids.Add(await room.OpenIncidentAsync());
        }

        foreach (var id in ids.SkipLast(1))
        {
            Assert.Equal(1, await feed.JoinAsync(id, watcher, Ct));
        }
        Assert.Null(await feed.JoinAsync(ids[^1], watcher, Ct));
        // Asking again about one it already follows is fine.
        Assert.Equal(1, await feed.JoinAsync(ids[0], watcher, Ct));
        feed.Leave(ids[0], watcher);
        Assert.Equal(1, await feed.JoinAsync(ids[^1], watcher, Ct));
        feed.Disconnect(watcher);
    }
}
