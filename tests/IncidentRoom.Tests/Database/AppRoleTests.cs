using IncidentRoom.Tests.Incidents;
using Npgsql;

namespace IncidentRoom.Tests.Database;

/// <summary>What the app's own database login can't do, even if someone gets hold of it.</summary>
public sealed class AppRoleTests(PostgresFixture postgres)
{
    private const string InsufficientPrivilege = "42501";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("UPDATE incident_events SET data = '{}'")]
    [InlineData("DELETE FROM incident_events")]
    [InlineData("TRUNCATE incident_events")]
    [InlineData("INSERT INTO incident_events (incident_id, number, request_id, author_id, kind, data) SELECT incident_id, 99, gen_random_uuid(), author_id, kind, data FROM incident_events")]
    [InlineData("INSERT INTO incident_events (incident_id, at, request_id, author_id, kind, data) SELECT incident_id, now() - interval '1 day', gen_random_uuid(), author_id, kind, data FROM incident_events")]
    [InlineData("UPDATE incidents SET last_event = 0")]
    [InlineData("DELETE FROM incidents")]
    [InlineData("ALTER TABLE incident_events DISABLE TRIGGER incident_events_number")]
    [InlineData("DROP TRIGGER incident_events_number ON incident_events")]
    [InlineData("CREATE TABLE extra (id int)")]
    [InlineData("INSERT INTO schema_migrations (version, name, sha256) VALUES (99, 'x', 'x')")]
    public async Task TheTimelineCannotBeRewritten(string sql)
    {
        await using var room = await Room.CreateAsync(postgres);
        await room.OpenIncidentAsync();
        await using var app = await room.Db.OpenAsAppAsync();
        await using var command = new NpgsqlCommand(sql, app);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));

        Assert.Equal(InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task EveryTableHasExactlyTheRightsWrittenHere()
    {
        // As the owner, because information_schema hides tables the asking role can't touch. A new table fails this
        // until someone decides what the app may do with it.
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        await using var owner = await db.OpenAsMigratorAsync();
        await using var command = new NpgsqlCommand("""
            SELECT t.table_name || ': ' || COALESCE(string_agg(DISTINCT p.privilege_type || '(' || p.columns || ')', ' '), 'nothing')
            FROM information_schema.tables t
            LEFT JOIN (
                SELECT table_name, privilege_type, string_agg(column_name, ',' ORDER BY column_name) AS columns
                FROM information_schema.column_privileges
                WHERE grantee = 'incident_room_app' AND table_schema = 'public' AND privilege_type IN ('INSERT', 'UPDATE')
                GROUP BY table_name, privilege_type
            ) p ON p.table_name = t.table_name
            WHERE t.table_schema = 'public'
            GROUP BY t.table_name ORDER BY t.table_name
            """, owner);
        var actual = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            actual.Add(reader.GetString(0));
        }

        string[] expected =
        [
            "data_protection_keys: INSERT(created_at,friendly_name,id,xml)",
            "incident_events: INSERT(author_id,data,incident_id,kind,request_id)",
            "incident_members: INSERT(incident_id,role,user_id) UPDATE(role)",
            "incidents: INSERT(id,severity,title) UPDATE(severity,severity_changed_at,status,title)",
            "schema_migrations: nothing",
            "tasks: INSERT(assignee_id,changed_at,id,incident_id,title) UPDATE(assignee_id,changed_at,done,title)",
            "users: INSERT(created_at,disabled_at,display_name,email,id,locked_until,password_hash,session_version,sign_in_tries) " +
                "UPDATE(disabled_at,locked_until,password_hash,session_version,sign_in_tries)",
        ];
        Assert.Equal(expected, actual);
    }
}
