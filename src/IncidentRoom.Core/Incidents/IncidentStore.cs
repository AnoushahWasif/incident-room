using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace IncidentRoom.Core.Incidents;

/// <summary>
/// Saves changes to incidents as numbered events and reads them back. It doesn't check who may do what: that's the
/// caller's job.
/// </summary>
public sealed class IncidentStore(NpgsqlDataSource db)
{
    public const int MaxPage = 500;
    private const string Columns = "incident_id, number, request_id, author_id, kind, data::text, at";

    /// <summary>
    /// Opens an incident with its author as lead. The caller picks the id, which doubles as the request id, so
    /// sending it twice opens one incident.
    /// </summary>
    public async Task<AppendResult> OpenAsync(
        Guid incidentId, Guid authorId, string title, short severity, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var insert = new NpgsqlCommand(
            "INSERT INTO incidents (id, title, severity) VALUES ($1, $2, $3) ON CONFLICT (id) DO NOTHING",
            connection, transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter { Value = incidentId });
            insert.Parameters.Add(new NpgsqlParameter { Value = title });
            insert.Parameters.Add(new NpgsqlParameter { Value = severity });
            if (await insert.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                await using var lead = new NpgsqlCommand(
                    "INSERT INTO incident_members (incident_id, user_id, role) VALUES ($1, $2, 'lead')",
                    connection, transaction);
                lead.Parameters.Add(new NpgsqlParameter { Value = incidentId });
                lead.Parameters.Add(new NpgsqlParameter { Value = authorId });
                await lead.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        var draft = new EventDraft(
            incidentId, authorId, EventKinds.Opened, JsonSerializer.Serialize(new { title, severity }));
        return await AppendAndCommitAsync(connection, transaction, incidentId, draft, cancellationToken);
    }

    public Task<AppendResult> AddNoteAsync(
        Guid incidentId, Guid requestId, Guid authorId, string text, CancellationToken cancellationToken) =>
        AppendAsync(
            incidentId, new EventDraft(requestId, authorId, EventKinds.Note, JsonSerializer.Serialize(new { text })),
            cancellationToken);

    public async Task<AppendResult> AppendAsync(
        Guid incidentId, EventDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        return await AppendAndCommitAsync(connection, transaction, incidentId, draft, cancellationToken);
    }

    /// <summary>The events after a number, oldest first: how a browser catches up on what it missed.</summary>
    public async Task<IReadOnlyList<IncidentEvent>> ReadAfterAsync(
        Guid incidentId, int after, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPage);

        await using var command = db.CreateCommand(
            $"SELECT {Columns} FROM incident_events WHERE incident_id = $1 AND number > $2 ORDER BY number LIMIT $3");
        command.Parameters.Add(new NpgsqlParameter { Value = incidentId });
        command.Parameters.Add(new NpgsqlParameter { Value = after });
        command.Parameters.Add(new NpgsqlParameter { Value = limit });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var events = new List<IncidentEvent>();
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(Read(reader));
        }
        return events;
    }

    private static async Task<AppendResult> AppendAndCommitAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, EventDraft draft,
        CancellationToken cancellationToken)
    {
        // Locked before looking for an earlier copy of the request, or two copies arriving together would both find none.
        await using (var incident = new NpgsqlCommand(
            "SELECT 1 FROM incidents WHERE id = $1 FOR UPDATE", connection, transaction))
        {
            incident.Parameters.Add(new NpgsqlParameter { Value = incidentId });
            if (await incident.ExecuteScalarAsync(cancellationToken) is null)
            {
                return new AppendResult(AppendOutcome.NoSuchIncident, null);
            }
        }
        if (await FindEarlierAsync(connection, transaction, incidentId, draft, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        await using var insert = new NpgsqlCommand(
            $"INSERT INTO incident_events (incident_id, request_id, author_id, kind, data) VALUES ($1, $2, $3, $4, $5) RETURNING {Columns}",
            connection, transaction);
        AddParameters(insert, incidentId, draft);
        IncidentEvent saved;
        await using (var reader = await insert.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            saved = Read(reader);
        }
        await transaction.CommitAsync(cancellationToken);
        return new AppendResult(AppendOutcome.Added, saved);
    }

    private static async Task<AppendResult?> FindEarlierAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid incidentId, EventDraft draft,
        CancellationToken cancellationToken)
    {
        // PostgreSQL compares the data, so spacing and key order don't make a repeat look different.
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns}, author_id = $3 AND kind = $4 AND data = $5 FROM incident_events WHERE incident_id = $1 AND request_id = $2",
            connection, transaction);
        AddParameters(command, incidentId, draft);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }
        return reader.GetBoolean(7)
            ? new AppendResult(AppendOutcome.Repeated, Read(reader))
            : new AppendResult(AppendOutcome.RequestIdReused, null);
    }

    private static void AddParameters(NpgsqlCommand command, Guid incidentId, EventDraft draft)
    {
        command.Parameters.Add(new NpgsqlParameter { Value = incidentId });
        command.Parameters.Add(new NpgsqlParameter { Value = draft.RequestId });
        command.Parameters.Add(new NpgsqlParameter { Value = draft.AuthorId });
        command.Parameters.Add(new NpgsqlParameter { Value = draft.Kind });
        command.Parameters.Add(new NpgsqlParameter { Value = draft.Data, NpgsqlDbType = NpgsqlDbType.Jsonb });
    }

    private static IncidentEvent Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetInt32(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4),
        reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6));
}
