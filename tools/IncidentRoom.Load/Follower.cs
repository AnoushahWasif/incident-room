using System.Diagnostics;
using System.Net.WebSockets;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace IncidentRoom.Load;

/// <summary>
/// One person looking at an incident, by the same rules as the page (web/src/live/follower.ts): show an event only if
/// it's the next number, fetch what's missing, reconnect when the connection is gone.
/// </summary>
/// <param name="pick">Which copy of the server to connect to, as a load balancer would.</param>
/// <param name="catchUp">False shows whatever arrives and never fetches: what a simple live page would do.</param>
internal sealed class Follower(string cookie, Guid incident, Func<Server> pick, bool catchUp = true) : IAsyncDisposable
{
    private readonly SemaphoreSlim _turn = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Seen> _shown = [];
    private readonly TaskCompletionSource _firstLive = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile HubConnection? _connection;
    private Task? _run;

    /// <summary>When each event arrived over the live connection, as a Stopwatch timestamp.</summary>
    public List<(Seen Event, long At)> Arrived { get; } = [];

    public TaskCompletionSource<long> ToldRemoved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Connections { get; private set; }

    public int Last
    {
        get
        {
            lock (_shown)
            {
                return _shown.Count == 0 ? 0 : _shown[^1].Number;
            }
        }
    }

    public List<Seen> Shown
    {
        get
        {
            lock (_shown)
            {
                return [.. _shown];
            }
        }
    }

    public Task StartAsync()
    {
        _run = RunAsync();
        return _firstLive.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    /// <summary>The connection drops. It comes back by itself.</summary>
    public async Task CutAsync()
    {
        if (_connection is { } connection)
        {
            await connection.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await CutAsync();
        if (_run is not null)
        {
            await _run;
        }
        _stop.Dispose();
        _turn.Dispose();
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await OneConnectionAsync(pick());
            }
            catch (Exception e) when (e is HttpRequestException or IOException or HubException or WebSocketException
                or InvalidOperationException or OperationCanceledException or TimeoutException or ObjectDisposedException)
            {
                // The server or the connection went away. Try again, as the page does.
            }
            if (ToldRemoved.Task.IsCompleted)
            {
                return;
            }
            // Not all at the same instant, or hundreds would keep knocking in step.
            await Task.Delay(Random.Shared.Next(50, 250));
        }
    }

    private async Task OneConnectionAsync(Server server)
    {
        await using var connection = server.Connection(cookie);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        connection.On<Guid>(LiveFeed.Removed, _ =>
        {
            ToldRemoved.TrySetResult(Stopwatch.GetTimestamp());
            closed.TrySetResult();
        });
        connection.On<Guid, List<Seen>>(LiveFeed.Events, async (_, events) =>
        {
            var now = Stopwatch.GetTimestamp();
            Arrived.AddRange(events.Select(e => (e, now)));
            try
            {
                await ShowAsync(server, events);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
            {
                // A gap that couldn't be filled. Start over, so that it doesn't stay.
                closed.TrySetResult();
            }
        });
        await connection.StartAsync(_stop.Token);
        _connection = connection;
        var newest = await connection.InvokeAsync<int?>("Join", incident, _stop.Token)
            ?? throw new HubException("Not on this incident.");
        if (catchUp)
        {
            await FetchUpToAsync(server, newest);
        }
        Connections++;
        _firstLive.TrySetResult();
        await closed.Task.WaitAsync(_stop.Token);
    }

    private async Task ShowAsync(Server server, List<Seen> events)
    {
        await _turn.WaitAsync(_stop.Token);
        try
        {
            foreach (var e in events)
            {
                if (e.Number == Last + 1 || (!catchUp && e.Number > Last))
                {
                    Add(e);
                }
                else if (e.Number > Last)
                {
                    await FetchAsync(server, e.Number);
                }
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task FetchUpToAsync(Server server, int number)
    {
        await _turn.WaitAsync(_stop.Token);
        try
        {
            await FetchAsync(server, number);
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task FetchAsync(Server server, int number)
    {
        while (Last < number)
        {
            foreach (var missed in await server.EventsAfterAsync(cookie, incident, Last))
            {
                Add(missed);
            }
        }
    }

    private void Add(Seen e)
    {
        lock (_shown)
        {
            _shown.Add(e);
        }
    }
}
