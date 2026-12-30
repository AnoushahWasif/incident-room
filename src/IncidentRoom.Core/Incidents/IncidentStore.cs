using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace IncidentRoom.Core.Incidents;

/// <summary>
/// Saves changes to incidents as numbered events. Every change checks the author's role under the same lock it is
/// saved with, so someone removed a moment ago can't slip one in.
/// </summary>
public sealed class IncidentStore(NpgsqlDataSource db)
{
    public const int MaxPage = 500;
    private readonly Queues _queues = new();
    private const string Columns = "incident_id, number, request_id, author_id, kind, data::text, at";
    private const string SummaryColumns = "i.id, i.title, i.severity, i.status, i.last_event, i.opened_at, m.role";

    /// <summary>Makes the change itself. Anything but Added undoes it all.</summary>
    /// <param name="number">The number the event will get.</param>
    private delegate Task<Applied> Apply(
        NpgsqlConnection connection, NpgsqlTransaction transaction, int number, CancellationToken cancellationToken);

    private readonly record struct Applied(ChangeOutcome Outcome, int? ChangedAt = null)
    {
        public static implicit operator Applied(ChangeOutcome outcome) => new(outcome);
    }

    /// <summary>
    /// Opens an incident with its author as lead. The caller picks the id, which doubles as the request id, so
    /// sending it twice opens one incident.
    /// </summary>
    public Task<ChangeResult> OpenAsync(
        Guid incidentId, Guid authorId, string title, short severity, CancellationToken cancellationToken) =>
        _queues.InTurnAsync(
            incidentId, () => OpenNowAsync(incidentId, authorId, title, severity, cancellationToken), cancellationToken);

    private async Task<ChangeResult> OpenNowAsync(
        Guid incidentId, Guid authorId, string title, short severity, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await ExecuteAsync(connection, transaction,
            "INSERT INTO incidents (id, title, severity) VALUES ($1, $2, $3) ON CONFLICT (id) DO NOTHING",
            cancellationToken, incidentId, title, severity) == 1)
        {
            await ExecuteAsync(connection, transaction,
                "INSERT INTO incident_members (incident_id, user_id, role) VALUES ($1, $2, 'lead')",
                cancellationToken, incidentId, authorId);
        }
        var draft = new EventDraft(
            incidentId, authorId, EventKinds.Opened, JsonSerializer.Serialize(new { title, severity }));
        return await SaveAsync(connection, transaction, incidentId, draft, neededRole: null, apply: null, cancellationToken);
    }

    public Task<ChangeResult> AddNoteAsync(
        Guid incidentId, Guid requestId, Guid authorId, string text, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId, new EventDraft(requestId, authorId, EventKinds.Note, JsonSerializer.Serialize(new { text })),
            Roles.Responder, apply: null, cancellationToken);

    public Task<ChangeResult> CloseAsync(
        Guid incidentId, Guid requestId, Guid authorId, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId, new EventDraft(requestId, authorId, EventKinds.Closed, "{}"), Roles.Lead,
            async (connection, transaction, number, ct) =>
            {
                await ExecuteAsync(
                    connection, transaction, "UPDATE incidents SET status = 'closed' WHERE id = $1", ct, incidentId);
                return ChangeOutcome.Added;
            },
            cancellationToken);

    /// <summary>Puts someone on the incident, or changes their role on it.</summary>
    public Task<ChangeResult> SetMemberAsync(
        Guid incidentId, Guid requestId, Guid authorId, Guid userId, string role, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId,
            new EventDraft(requestId, authorId, EventKinds.MemberSet, JsonSerializer.Serialize(new { userId, role })),
            Roles.Lead,
            async (connection, transaction, number, ct) =>
            {
                if (await ScalarAsync(connection, transaction, "SELECT 1 FROM users WHERE id = $1", ct, userId) is null)
                {
                    return ChangeOutcome.NoSuchUser;
                }
                var before = await RoleAsync(connection, transaction, incidentId, userId, ct);
                if (before == role)
                {
                    return ChangeOutcome.NothingToChange;
                }
                if (before == Roles.Lead && await IsOnlyLeadAsync(connection, transaction, incidentId, ct))
                {
                    return ChangeOutcome.LastLead;
                }
                await ExecuteAsync(connection, transaction,
                    "INSERT INTO incident_members (incident_id, user_id, role) VALUES ($1, $2, $3) " +
                    "ON CONFLICT (incident_id, user_id) DO UPDATE SET role = EXCLUDED.role",
                    ct, incidentId, userId, role);
                return ChangeOutcome.Added;
            },
            cancellationToken);

    public Task<ChangeResult> RemoveMemberAsync(
        Guid incidentId, Guid requestId, Guid authorId, Guid userId, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId,
            new EventDraft(requestId, authorId, EventKinds.MemberRemoved, JsonSerializer.Serialize(new { userId })),
            Roles.Lead,
            async (connection, transaction, number, ct) =>
            {
                var before = await RoleAsync(connection, transaction, incidentId, userId, ct);
                if (before is null)
                {
                    return ChangeOutcome.NothingToChange;
                }
                if (before == Roles.Lead && await IsOnlyLeadAsync(connection, transaction, incidentId, ct))
                {
                    return ChangeOutcome.LastLead;
                }
                await ExecuteAsync(connection, transaction,
                    "DELETE FROM incident_members WHERE incident_id = $1 AND user_id = $2", ct, incidentId, userId);
                // Or the task would look taken care of when nobody is on it.
                await ExecuteAsync(connection, transaction,
                    "UPDATE tasks SET assignee_id = NULL, changed_at = $3 WHERE incident_id = $1 AND assignee_id = $2",
                    ct, incidentId, userId, number);
                return ChangeOutcome.Added;
            },
            cancellationToken);

    /// <param name="basedOn">The number of the event that set the severity the author was looking at.</param>
    public Task<ChangeResult> SetSeverityAsync(
        Guid incidentId, Guid requestId, Guid authorId, short severity, int basedOn, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId,
            new EventDraft(requestId, authorId, EventKinds.SeverityChanged, JsonSerializer.Serialize(new { severity })),
            Roles.Lead,
            async (connection, transaction, number, ct) =>
            {
                await using var current = new NpgsqlCommand(
                    "SELECT severity, severity_changed_at FROM incidents WHERE id = $1", connection, transaction);
                Add(current, incidentId);
                await using (var reader = await current.ExecuteReaderAsync(ct))
                {
                    await reader.ReadAsync(ct);
                    if (reader.GetInt16(0) == severity)
                    {
                        return ChangeOutcome.NothingToChange;
                    }
                    if (reader.GetInt32(1) != basedOn)
                    {
                        return new Applied(ChangeOutcome.ChangedMeanwhile, reader.GetInt32(1));
                    }
                }
                await ExecuteAsync(connection, transaction,
                    "UPDATE incidents SET severity = $2, severity_changed_at = $3 WHERE id = $1",
                    ct, incidentId, severity, number);
                return ChangeOutcome.Added;
            },
            cancellationToken);

    /// <summary>The request id becomes the task's id.</summary>
    public Task<ChangeResult> AddTaskAsync(
        Guid incidentId, Guid requestId, Guid authorId, string title, Guid? assigneeId, CancellationToken cancellationToken) =>
        ChangeAsync(
            incidentId,
            new EventDraft(requestId, authorId, EventKinds.TaskAdded,
                JsonSerializer.Serialize(new { taskId = requestId, title, assigneeId })),
            Roles.Responder,
            async (connection, transaction, number, ct) =>
            {
                if (!await MayBeAssignedAsync(connection, transaction, incidentId, assigneeId, ct))
                {
                    return ChangeOutcome.CannotBeAssigned;
                }
                // The id is the sender's to choose, so it may be taken by a task on another incident.
                return await ExecuteAsync(connection, transaction,
                    "INSERT INTO tasks (id, incident_id, title, assignee_id, changed_at) VALUES ($1, $2, $3, $4, $5) " +
                    "ON CONFLICT (id) DO NOTHING",
                    ct, requestId, incidentId, title, OrNull(assigneeId), number) == 1
                    ? ChangeOutcome.Added
                    : ChangeOutcome.RequestIdReused;
            },
            cancellationToken);

    /// <param name="basedOn">The number of the event that last changed the task the author was looking at.</param>
    public Task<ChangeResult> ChangeTaskAsync(
        Guid incidentId, Guid requestId, Guid authorId, Guid taskId, TaskState wanted, int basedOn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return ChangeAsync(
            incidentId,
            new EventDraft(requestId, authorId, EventKinds.TaskChanged, JsonSerializer.Serialize(
                new { taskId, title = wanted.Title, assigneeId = wanted.AssigneeId, done = wanted.Done })),
            Roles.Responder,
            async (connection, transaction, number, ct) =>
            {
                TaskState now;
                int changedAt;
                await using (var current = new NpgsqlCommand(
                    "SELECT title, assignee_id, done, changed_at FROM tasks WHERE id = $1 AND incident_id = $2",
                    connection, transaction))
                {
                    Add(current, taskId, incidentId);
                    await using var reader = await current.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct))
                    {
                        return ChangeOutcome.NoSuchTask;
                    }
                    now = new TaskState(
                        reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetBoolean(2));
                    changedAt = reader.GetInt32(3);
                }
                // First, so that two people ticking the same task off aren't told they disagree.
                if (now == wanted)
                {
                    return ChangeOutcome.NothingToChange;
                }
                if (changedAt != basedOn)
                {
                    return new Applied(ChangeOutcome.ChangedMeanwhile, changedAt);
                }
                if (wanted.AssigneeId != now.AssigneeId
                    && !await MayBeAssignedAsync(connection, transaction, incidentId, wanted.AssigneeId, ct))
                {
                    return ChangeOutcome.CannotBeAssigned;
                }
                await ExecuteAsync(connection, transaction,
                    "UPDATE tasks SET title = $2, assignee_id = $3, done = $4, changed_at = $5 WHERE id = $1",
                    ct, taskId, wanted.Title, OrNull(wanted.AssigneeId), wanted.Done, number);
                return ChangeOutcome.Added;
            },
            cancellationToken);
    }

    /// <summary>The incidents someone is on: open ones first, then the worst, then the newest.</summary>
    public async Task<IReadOnlyList<IncidentSummary>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand(
            $"SELECT {SummaryColumns} FROM incidents i JOIN incident_members m ON m.incident_id = i.id " +
            "WHERE m.user_id = $1 ORDER BY i.status = 'closed', i.severity, i.opened_at DESC, i.id LIMIT 200");
        Add(command, userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var incidents = new List<IncidentSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            incidents.Add(ReadSummary(reader));
        }
        return incidents;
    }

    /// <summary>Null if there is no such incident or this person isn't on it.</summary>
    public async Task<IncidentDetails?> GetAsync(Guid incidentId, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        // All three reads see the same moment, so the people listed are the ones there were at LastEvent.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        IncidentSummary summary;
        await using (var command = new NpgsqlCommand(
            $"SELECT {SummaryColumns} FROM incidents i JOIN incident_members m ON m.incident_id = i.id " +
            "WHERE i.id = $1 AND m.user_id = $2", connection, transaction))
        {
            Add(command, incidentId, userId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }
            summary = ReadSummary(reader);
        }
        var members = new List<IncidentMember>();
        await using (var command = new NpgsqlCommand(
            "SELECT u.id, u.display_name, u.email, m.role FROM incident_members m JOIN users u ON u.id = m.user_id " +
            "WHERE m.incident_id = $1 ORDER BY u.display_name, u.id", connection, transaction))
        {
            Add(command, incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                members.Add(new IncidentMember(
                    reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
        }
        var people = new List<Person>();
        await using (var command = new NpgsqlCommand(
            "SELECT id, display_name FROM users WHERE id IN (" +
            "SELECT author_id FROM incident_events WHERE incident_id = $1 UNION " +
            "SELECT (data->>'userId')::uuid FROM incident_events WHERE incident_id = $1 AND kind LIKE 'member.%') " +
            "ORDER BY display_name, id", connection, transaction))
        {
            Add(command, incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                people.Add(new Person(reader.GetGuid(0), reader.GetString(1)));
            }
        }
        return new IncidentDetails(summary, members, people);
    }

    /// <summary>
    /// The events after a number, oldest first: how a browser catches up on what it missed. Null if there is no such
    /// incident or this person isn't on it.
    /// </summary>
    public async Task<IReadOnlyList<IncidentEvent>?> ReadAfterAsync(
        Guid incidentId, Guid userId, int after, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPage);

        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        if (await RoleAsync(connection, null, incidentId, userId, cancellationToken) is null)
        {
            return null;
        }
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM incident_events WHERE incident_id = $1 AND number > $2 ORDER BY number LIMIT $3",
            connection);
        Add(command, incidentId, after, limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var events = new List<IncidentEvent>();
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(ReadEvent(reader));
        }
        return events;
    }

    /// <summary>
    /// New events together with who may see them, from the same moment. Null if there is no such incident.
    /// </summary>
    /// <param name="after">Null reads no events, only the number of the newest.</param>
    public async Task<LiveSlice?> LiveSliceAsync(
        Guid incidentId, int? after, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        if (await ScalarAsync(connection, transaction,
            "SELECT last_event FROM incidents WHERE id = $1", cancellationToken, incidentId) is not int lastEvent)
        {
            return null;
        }
        var events = new List<IncidentEvent>();
        if (after < lastEvent)
        {
            await using var command = new NpgsqlCommand(
                $"SELECT {Columns} FROM incident_events WHERE incident_id = $1 AND number > $2 ORDER BY number LIMIT $3",
                connection, transaction);
            Add(command, incidentId, after.Value, limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                events.Add(ReadEvent(reader));
            }
        }
        var sessionVersions = new Dictionary<Guid, int>();
        await using (var command = new NpgsqlCommand(
            "SELECT u.id, u.session_version FROM incident_members m JOIN users u ON u.id = m.user_id " +
            "WHERE m.incident_id = $1 AND u.disabled_at IS NULL", connection, transaction))
        {
            Add(command, incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                sessionVersions[reader.GetGuid(0)] = reader.GetInt32(1);
            }
        }
        return new LiveSlice(lastEvent, events, sessionVersions);
    }

    private Task<ChangeResult> ChangeAsync(
        Guid incidentId, EventDraft draft, string neededRole, Apply? apply, CancellationToken cancellationToken) =>
        _queues.InTurnAsync(incidentId, async () =>
        {
            await using var connection = await db.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            return await SaveAsync(connection, transaction, incidentId, draft, neededRole, apply, cancellationToken);
        }, cancellationToken);

    /// <param name="neededRole">Null only for opening an incident, which anyone may do.</param>
    private static async Task<ChangeResult> SaveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, EventDraft draft,
        string? neededRole, Apply? apply, CancellationToken cancellationToken)
    {
        // Locked before looking for an earlier copy of the request, or two copies arriving together would both find none.
        string status;
        int number;
        await using (var command = new NpgsqlCommand(
            "SELECT status, last_event + 1 FROM incidents WHERE id = $1 FOR UPDATE", connection, transaction))
        {
            Add(command, incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return Refused(ChangeOutcome.NoSuchIncident);
            }
            (status, number) = (reader.GetString(0), reader.GetInt32(1));
        }
        if (neededRole is not null)
        {
            var role = await RoleAsync(connection, transaction, incidentId, draft.AuthorId, cancellationToken);
            if (role is null)
            {
                return Refused(ChangeOutcome.NoSuchIncident);
            }
            if (!Roles.Covers(role, neededRole))
            {
                return Refused(ChangeOutcome.RoleTooLow);
            }
        }
        // Before the check for closed, so that closing it twice is a repeat and not an error.
        if (await FindEarlierAsync(connection, transaction, incidentId, draft, cancellationToken) is { } earlier)
        {
            return earlier;
        }
        if (status == "closed")
        {
            return Refused(ChangeOutcome.IncidentClosed);
        }
        if (apply is not null)
        {
            var applied = await apply(connection, transaction, number, cancellationToken);
            if (applied.Outcome != ChangeOutcome.Added)
            {
                return new ChangeResult(applied.Outcome, null, applied.ChangedAt);
            }
        }

        IncidentEvent saved;
        await using (var insert = new NpgsqlCommand(
            $"INSERT INTO incident_events (incident_id, request_id, author_id, kind, data) VALUES ($1, $2, $3, $4, $5) RETURNING {Columns}",
            connection, transaction))
        {
            AddDraft(insert, incidentId, draft);
            await using var reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            saved = ReadEvent(reader);
        }
        await transaction.CommitAsync(cancellationToken);
        return new ChangeResult(ChangeOutcome.Added, saved);
    }

    private static ChangeResult Refused(ChangeOutcome outcome) => new(outcome, null);

    private static async Task<ChangeResult?> FindEarlierAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, EventDraft draft,
        CancellationToken cancellationToken)
    {
        // PostgreSQL compares the data, so spacing and key order don't make a repeat look different.
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns}, author_id = $3 AND kind = $4 AND data = $5 FROM incident_events WHERE incident_id = $1 AND request_id = $2",
            connection, transaction);
        AddDraft(command, incidentId, draft);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }
        return reader.GetBoolean(7)
            ? new ChangeResult(ChangeOutcome.Repeated, ReadEvent(reader))
            : Refused(ChangeOutcome.RequestIdReused);
    }

    private static async Task<string?> RoleAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid incidentId, Guid userId,
        CancellationToken cancellationToken) =>
        (string?)await ScalarAsync(connection, transaction,
            "SELECT role FROM incident_members WHERE incident_id = $1 AND user_id = $2", cancellationToken, incidentId, userId);

    private static async Task<bool> MayBeAssignedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, Guid? assigneeId,
        CancellationToken cancellationToken) =>
        assigneeId is not { } id
        || (await RoleAsync(connection, transaction, incidentId, id, cancellationToken) is { } role
            && Roles.Covers(role, Roles.Responder));

    private static object OrNull(Guid? id) => id is { } value ? value : DBNull.Value;

    private static async Task<bool> IsOnlyLeadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, CancellationToken cancellationToken) =>
        await ScalarAsync(connection, transaction,
            "SELECT count(*) FROM incident_members WHERE incident_id = $1 AND role = 'lead'", cancellationToken, incidentId) is 1L;

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken,
        params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        Add(command, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<object?> ScalarAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken,
        params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        Add(command, values);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static void Add(NpgsqlCommand command, params object[] values)
    {
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }
    }

    private static void AddDraft(NpgsqlCommand command, Guid incidentId, EventDraft draft)
    {
        Add(command, incidentId, draft.RequestId, draft.AuthorId, draft.Kind);
        command.Parameters.Add(new NpgsqlParameter { Value = draft.Data, NpgsqlDbType = NpgsqlDbType.Jsonb });
    }

    private static IncidentEvent ReadEvent(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetInt32(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4),
        reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6));

    private static IncidentSummary ReadSummary(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt16(2), reader.GetString(3), reader.GetInt32(4),
        reader.GetFieldValue<DateTimeOffset>(5), reader.GetString(6));
}
