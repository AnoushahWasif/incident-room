using System.Diagnostics.CodeAnalysis;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Web.Incidents;

namespace IncidentRoom.Web.Live;

/// <summary>
/// Sends new events to the people looking at an incident, in order. Who gets them is read from the database together
/// with the events, every time, so someone removed or disabled is left out from the next event on.
/// </summary>
internal sealed partial class LiveFeed(IncidentStore store, ILogger<LiveFeed> logger)
{
    public const string Events = "events";
    public const string Removed = "removed";
    public const int ConnectionsPerPerson = 10;
    public const int IncidentsPerConnection = 20;
    private const int Page = 100;

    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, Room> _rooms = [];
    private readonly Dictionary<Guid, int> _connections = [];
    // A field for the [LoggerMessage] method below to find.
    private readonly ILogger<LiveFeed> _logger = logger;

    private sealed class Room(Guid incidentId)
    {
        public Guid IncidentId { get; } = incidentId;

        /// <summary>
        /// Whether each has been let in yet. Until then they're only waiting for an answer, and must not be told
        /// anything that shows the incident exists. Used only while holding the feed's lock.
        /// </summary>
        public Dictionary<Watcher, bool> Watchers { get; } = [];

        /// <summary>Held while reading and sending, so events go out one batch after another.</summary>
        public SemaphoreSlim Turn { get; } = new(1);

        /// <summary>The last event sent, or null before the first look.</summary>
        public int? SentUpTo { get; set; }

        /// <summary>1 while a look is waiting for its turn. It will see every event saved until then.</summary>
        public int LookDue;
    }

    /// <summary>False if this person has too many connections already.</summary>
    public bool Connect(Watcher watcher)
    {
        lock (_sync)
        {
            var now = _connections.GetValueOrDefault(watcher.UserId);
            if (now >= ConnectionsPerPerson)
            {
                return false;
            }
            _connections[watcher.UserId] = now + 1;
            return true;
        }
    }

    public void Disconnect(Watcher watcher)
    {
        watcher.Stop();
        lock (_sync)
        {
            foreach (var room in _rooms.Values.Where(r => r.Watchers.ContainsKey(watcher)).ToList())
            {
                Remove(room, watcher);
            }
            if (--_connections[watcher.UserId] == 0)
            {
                _connections.Remove(watcher.UserId);
            }
        }
    }

    /// <summary>
    /// Starts sending an incident's events. Returns the number of its newest one: everything up to there is for the
    /// browser to fetch, and everything after it will be sent. Null if there is no such incident or they aren't on it.
    /// </summary>
    public async Task<int?> JoinAsync(Guid incidentId, Watcher watcher, CancellationToken cancellationToken)
    {
        Room room;
        lock (_sync)
        {
            if (_rooms.Values.Count(r => r.IncidentId != incidentId && r.Watchers.ContainsKey(watcher)) >= IncidentsPerConnection)
            {
                return null;
            }
            if (!_rooms.TryGetValue(incidentId, out room!))
            {
                _rooms[incidentId] = room = new Room(incidentId);
            }
            // Before looking up the newest event, so nothing saved in between is missed. It gives nothing away early:
            // every send checks who may have it.
            room.Watchers.TryAdd(watcher, false);
        }
        var joined = false;
        try
        {
            await room.Turn.WaitAsync(cancellationToken);
            try
            {
                var slice = await SendNewAsync(room, cancellationToken);
                if (!MayWatch(watcher, slice))
                {
                    return null;
                }
                lock (_sync)
                {
                    // Not if the connection closed while this was waiting: nobody would take it out again.
                    if (room.Watchers.ContainsKey(watcher))
                    {
                        room.Watchers[watcher] = true;
                        joined = true;
                    }
                }
                return joined ? slice!.LastEvent : null;
            }
            finally
            {
                room.Turn.Release();
            }
        }
        finally
        {
            if (!joined)
            {
                Leave(incidentId, watcher);
            }
        }
    }

    public void Leave(Guid incidentId, Watcher watcher)
    {
        lock (_sync)
        {
            if (_rooms.TryGetValue(incidentId, out var room))
            {
                Remove(room, watcher);
            }
        }
    }

    /// <summary>For when notifications may have been lost. Looks at every incident someone here is following.</summary>
    public void AllMayHaveChanged()
    {
        List<Guid> incidents;
        lock (_sync)
        {
            incidents = [.. _rooms.Keys];
        }
        incidents.ForEach(Changed);
    }

    /// <summary>Something was saved, by this copy of the server or another. Returns at once.</summary>
    public void Changed(Guid incidentId)
    {
        Room? room;
        lock (_sync)
        {
            _rooms.TryGetValue(incidentId, out room);
        }
        if (room is not null && Interlocked.Exchange(ref room.LookDue, 1) == 0)
        {
            _ = Task.Run(() => LookAsync(room));
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Nobody waits for this task. The next look, at most 10 seconds later, sends what this one couldn't.")]
    private async Task LookAsync(Room room)
    {
        await room.Turn.WaitAsync();
        try
        {
            // First, so that something saved from here on asks for another look.
            Volatile.Write(ref room.LookDue, 0);
            await SendNewAsync(room, CancellationToken.None);
        }
        catch (Exception e)
        {
            LogFailed(e, room.IncidentId);
        }
        finally
        {
            room.Turn.Release();
        }
    }

    /// <summary>Call it holding the room's turn. Returns the last look, or null if there is no such incident.</summary>
    private async Task<LiveSlice?> SendNewAsync(Room room, CancellationToken cancellationToken)
    {
        while (true)
        {
            var slice = await store.LiveSliceAsync(room.IncidentId, room.SentUpTo, Page, cancellationToken);
            if (slice is null)
            {
                return null;
            }
            if (slice.Events.Count > 0)
            {
                KeyValuePair<Watcher, bool>[] watchers;
                lock (_sync)
                {
                    watchers = [.. room.Watchers];
                }
                var events = new LiveMessage(Events, room.IncidentId, slice.Events.Select(EventView.From).ToList());
                foreach (var (watcher, letIn) in watchers)
                {
                    if (MayWatch(watcher, slice))
                    {
                        watcher.Tell(events);
                    }
                    else if (letIn)
                    {
                        Leave(room.IncidentId, watcher);
                        watcher.Tell(new LiveMessage(Removed, room.IncidentId));
                    }
                }
            }
            room.SentUpTo = slice.Events.Count > 0 ? slice.Events[^1].Number : slice.LastEvent;
            if (room.SentUpTo >= slice.LastEvent)
            {
                return slice;
            }
        }
    }

    private static bool MayWatch(Watcher watcher, LiveSlice? slice) =>
        slice is not null && slice.SessionVersions.TryGetValue(watcher.UserId, out var version)
        && version == watcher.SessionVersion;

    /// <summary>Call it holding the feed's lock.</summary>
    private void Remove(Room room, Watcher watcher)
    {
        room.Watchers.Remove(watcher);
        if (room.Watchers.Count == 0)
        {
            _rooms.Remove(room.IncidentId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending the new events of incident {IncidentId} failed")]
    private partial void LogFailed(Exception exception, Guid incidentId);
}
