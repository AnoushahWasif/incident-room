using System.Collections.Concurrent;
using System.Diagnostics;
using IncidentRoom.Core.Incidents;
using Npgsql;

namespace IncidentRoom.Load;

internal static class Scenarios
{
    /// <summary>One person writes, everyone else watches. Time from sending a change to its arrival on each screen.</summary>
    public static async Task SpeedAsync(World world, Report report, IReadOnlyList<int> crowds)
    {
        report.Line("## Speed");
        report.Line();
        report.Line("| People connected | Changes | Arrivals timed | Middle | Slowest 5% start at | Slowest |");
        report.Line("|---|---|---|---|---|---|");
        foreach (var crowd in crowds)
        {
            const int changes = 150;
            var people = world.People.Take(crowd).ToList();
            var incident = await world.OpenIncidentAsync(people);
            var followers = await FollowAsync(people, incident, world.Pick);
            var sentAt = new ConcurrentDictionary<Guid, long>();
            for (var i = 0; i < changes; i++)
            {
                var requestId = Guid.NewGuid();
                sentAt[requestId] = Stopwatch.GetTimestamp();
                await world.Pick().PostAsync(
                    people[0].Cookie, $"/api/incidents/{incident}/notes", new { requestId, text = $"Note {i}" });
                await Task.Delay(100);
            }
            await WaitUntilAsync(() => followers.TrueForAll(f => f.Last == changes + 1));

            var times = followers.SelectMany(f => f.Arrived)
                .Select(a => Stopwatch.GetElapsedTime(sentAt[a.Event.RequestId], a.At).TotalMilliseconds).Order().ToList();
            report.Expect(times.Count == crowd * changes, $"With {crowd} people, {times.Count} of {crowd * changes} updates arrived live.");
            report.Line($"| {crowd} | {changes} | {times.Count} | {Report.Ms(Report.At(times, 0.5))} | {Report.Ms(Report.At(times, 0.95))} | {Report.Ms(times[^1])} |");
            await StopAsync(followers);
        }
        report.Line();
    }

    /// <summary>People write while connections drop and one copy of the server is killed. Then every screen is checked.</summary>
    public static async Task FaultsAsync(World world, Report report, bool catchUp)
    {
        const int watchers = 100;
        const int writers = 20;
        const int notesEach = 60;
        const int burstSize = 200;
        var people = world.People.Take(watchers).ToList();
        var incident = await world.OpenIncidentAsync(people);
        var doomed = await world.StartServerAsync();
        var followers = await FollowAsync(people, incident, world.Pick, catchUp);

        using var writingDone = new CancellationTokenSource();
        var cuts = 0;
        var cutting = Task.Run(async () =>
        {
            while (!writingDone.IsCancellationRequested)
            {
                await followers[Random.Shared.Next(watchers)].CutAsync();
                cuts++;
                await Task.Delay(40);
            }
        });
        var sent = new ConcurrentBag<Guid>();
        var unanswered = new ConcurrentBag<Guid>();
        var savedUnanswered = 0;
        var errors = 0;
        async Task WriteAsync(Person person, Server server)
        {
            var requestId = Guid.NewGuid();
            while (true)
            {
                try
                {
                    await server.PostAsync(
                        person.Cookie, $"/api/incidents/{incident}/notes", new { requestId, text = "note" });
                    break;
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
                {
                    if (e is HttpRequestException { StatusCode: not null })
                    {
                        Interlocked.Increment(ref errors);
                        await Task.Delay(500);
                    }
                    else
                    {
                        unanswered.Add(requestId);
                        if (await world.IsSavedAsync(requestId))
                        {
                            Interlocked.Increment(ref savedUnanswered);
                        }
                    }
                    server = world.Pick();
                }
            }
            sent.Add(requestId);
        }
        var writing = Task.WhenAll(people.Take(writers).Select(async person =>
        {
            for (var i = 0; i < notesEach; i++)
            {
                await WriteAsync(person, world.Pick());
                await Task.Delay(Random.Shared.Next(50, 250));
            }
        }));
        await WaitUntilAsync(() => sent.Count >= writers * notesEach / 2);
        // A save takes a few milliseconds, so a kill at any old moment interrupts nobody. This one lands in a burst.
        var before = sent.Count;
        var burst = Enumerable.Range(0, burstSize).Select(i => WriteAsync(people[i % writers], doomed)).ToList();
        await WaitUntilAsync(() => sent.Count >= before + (burstSize / 10));
        doomed.Kill();
        await Task.WhenAll(burst);
        await Task.Delay(1000);
        await world.StartServerAsync();
        await writing;
        await writingDone.CancelAsync();
        await cutting;

        var saved = new List<Seen>();
        while (await world.Pick().EventsAfterAsync(people[0].Cookie, incident, saved.Count) is { Count: > 0 } page)
        {
            saved.AddRange(page);
        }
        if (catchUp)
        {
            await WaitUntilAsync(() => followers.TrueForAll(f => f.Last == saved.Count));
        }
        else
        {
            await Task.Delay(3000);
        }
        var missed = 0;
        var wrong = 0;
        var incomplete = 0;
        foreach (var follower in followers)
        {
            var numbers = follower.Shown.Select(e => e.Number).ToList();
            // Without catching up, what was there before someone came isn't counted as missed. The first event is all of it.
            var gone = saved.Skip(1).Select(e => e.Number).Except(numbers).Count();
            missed += gone;
            incomplete += gone > 0 ? 1 : 0;
            wrong += numbers.Count - numbers.Distinct().Count() + numbers.Zip(numbers.Skip(1)).Count(p => p.First > p.Second);
        }
        var notes = saved.Skip(1).Select(e => e.RequestId).ToList();
        var lost = sent.Except(notes).Count();
        var twice = notes.Count - notes.Distinct().Count();
        report.Line($"| {(catchUp ? "On" : "Off")} | {sent.Count} | {cuts} | {unanswered.Count}, {savedUnanswered} of them already saved | {errors} | {lost} | {twice} | {missed} on {incomplete} of {watchers} screens | {wrong} |");
        report.Expect(lost == 0 && twice == 0, $"{lost} changes were lost and {twice} saved twice.");
        report.Expect(errors == 0, $"A server answered {errors} saves with an error.");
        report.Expect(!unanswered.IsEmpty, "Killing the server interrupted nobody, so the run proves nothing about it.");
        report.Expect(wrong == 0, $"{wrong} events were shown twice or out of order.");
        report.Expect(catchUp == (missed == 0), catchUp
            ? $"{missed} updates were missed."
            : "Nothing was missed with catching up off, so this test can't find a miss.");
        await StopAsync(followers);
    }

    /// <summary>People are removed one by one while others keep writing.</summary>
    public static async Task RemovalAsync(World world, Report report)
    {
        const int removals = 50;
        var people = world.People.Take(removals + 2).ToList();
        var incident = await world.OpenIncidentAsync(people);
        var followers = await FollowAsync(people, incident, world.Pick);
        using var done = new CancellationTokenSource();
        var writing = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                await world.Pick().PostAsync(
                    people[1].Cookie, $"/api/incidents/{incident}/notes", new { requestId = Guid.NewGuid(), text = "note" });
                await Task.Delay(10);
            }
        });
        var times = new List<double>();
        var after = 0;
        for (var i = 2; i < people.Count; i++)
        {
            var requestId = Guid.NewGuid();
            var started = Stopwatch.GetTimestamp();
            await world.Pick().PostAsync(
                people[0].Cookie, $"/api/incidents/{incident}/members/{people[i].Id}/remove", new { requestId });
            times.Add(Stopwatch.GetElapsedTime(started, await followers[i].ToldRemoved.Task.WaitAsync(TimeSpan.FromSeconds(20))).TotalMilliseconds);
            await Task.Delay(50);
            var removedAt = (await world.Pick().EventsAfterAsync(people[0].Cookie, incident, followers[i].Last))
                .First(e => e.RequestId == requestId).Number;
            after += followers[i].Arrived.Count(a => a.Event.Number >= removedAt);
        }
        await done.CancelAsync();
        await writing;
        times.Sort();
        report.Line("## After someone is removed");
        report.Line();
        report.Line($"{removals} people were removed one at a time while someone else kept writing. Updates they received from the removal on: **{after}**. " +
            $"Time from pressing Remove to their screen saying so: middle {Report.Ms(Report.At(times, 0.5))}, slowest {Report.Ms(times[^1])}.");
        report.Line();
        report.Expect(after == 0, $"{after} updates reached people who had been removed.");
        await StopAsync(followers);
    }

    /// <summary>What taking turns costs, straight against the database.</summary>
    public static async Task TurnsAsync(World world, Report report, string migrator)
    {
        const int writers = 32;
        var many = new List<Guid>();
        for (var i = 0; i < writers; i++)
        {
            many.Add(await world.OpenIncidentAsync(world.People.Take(1)));
        }
        report.Line("## What taking turns costs");
        report.Line();
        report.Line($"{writers} writers saving notes as fast as they can for 8 seconds, with no servers or browsers in between.");
        report.Line();
        report.Line("| | Changes saved per second |");
        report.Line("|---|---|");
        report.Line($"| All on one incident | {await SavesPerSecondAsync(world, [many[0]], writers)} |");
        report.Line($"| Each on their own incident | {await SavesPerSecondAsync(world, many, writers)} |");

        await using var owner = new NpgsqlConnection(migrator);
        await owner.OpenAsync();
        await using var read = new NpgsqlCommand("SELECT pg_get_functiondef('number_incident_event'::regproc)", owner);
        var original = (string)(await read.ExecuteScalarAsync())!;
        const string announce = "PERFORM pg_notify('incident_events', NEW.incident_id::text);";
        report.Expect(original.Contains(announce, StringComparison.Ordinal), "The line that announces events wasn't found.");
        await ReplaceAsync(owner, original.Replace(announce, "", StringComparison.Ordinal));
        try
        {
            report.Line($"| Each on their own incident, without announcing to the servers | {await SavesPerSecondAsync(world, many, writers)} |");
        }
        finally
        {
            await ReplaceAsync(owner, original);
        }
        report.Line();
    }

    private static async Task ReplaceAsync(NpgsqlConnection owner, string function)
    {
        await using var command = new NpgsqlCommand(function, owner);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> SavesPerSecondAsync(World world, List<Guid> incidents, int writers)
    {
        var saved = 0;
        var clock = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, writers).Select(i => Task.Run(async () =>
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(8))
            {
                var result = await world.Store.AddNoteAsync(
                    incidents[i % incidents.Count], Guid.NewGuid(), world.People[0].Id, "note", CancellationToken.None);
                if (result.Outcome == ChangeOutcome.Added)
                {
                    Interlocked.Increment(ref saved);
                }
            }
        })));
        return (int)(saved / clock.Elapsed.TotalSeconds);
    }

    private static async Task<List<Follower>> FollowAsync(
        List<Person> people, Guid incident, Func<Server> pick, bool catchUp = true)
    {
        var followers = people.ConvertAll(p => new Follower(p.Cookie, incident, pick, catchUp));
        await Task.WhenAll(followers.Select(f => f.StartAsync()));
        return followers;
    }

    private static Task StopAsync(List<Follower> followers) =>
        Task.WhenAll(followers.Select(f => f.DisposeAsync().AsTask()));

    /// <summary>Gives up quietly after 40 seconds. What was checked afterwards then says what's wrong.</summary>
    private static async Task WaitUntilAsync(Func<bool> holds)
    {
        var clock = Stopwatch.StartNew();
        while (!holds() && clock.Elapsed < TimeSpan.FromSeconds(40))
        {
            await Task.Delay(5);
        }
    }
}
