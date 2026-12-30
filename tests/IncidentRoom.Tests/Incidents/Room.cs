using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using Npgsql;

namespace IncidentRoom.Tests.Incidents;

/// <summary>A database of its own with some users in it, and the store as the app would use it.</summary>
internal sealed class Room : IAsyncDisposable
{
    private readonly NpgsqlDataSource _source;

    private Room(TestDatabase db, IReadOnlyList<Guid> users)
    {
        Db = db;
        Users = users;
        _source = NpgsqlDataSource.Create(db.AppConnectionString);
        Store = new IncidentStore(_source);
    }

    public TestDatabase Db { get; }

    public IReadOnlyList<Guid> Users { get; }

    public IncidentStore Store { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Room> CreateAsync(PostgresFixture postgres, int users = 2)
    {
        var db = await (await postgres.CreateDatabaseAsync()).MigrateAsync();
        var ids = Enumerable.Range(0, users).Select(_ => Guid.CreateVersion7()).ToList();
        await using var app = await db.OpenAsAppAsync();
        foreach (var id in ids)
        {
            await using var insert = new NpgsqlCommand(
                "INSERT INTO users (id, email, display_name) VALUES ($1, $2, 'Someone')", app);
            insert.Parameters.Add(new NpgsqlParameter { Value = id });
            insert.Parameters.Add(new NpgsqlParameter { Value = $"{id:N}@example.test" });
            await insert.ExecuteNonQueryAsync(Ct);
        }
        return new Room(db, ids);
    }

    /// <summary>The first user is lead and the others are responders.</summary>
    public async Task<Guid> OpenIncidentAsync()
    {
        var id = Guid.CreateVersion7();
        var opened = await Store.OpenAsync(id, Users[0], "Laptop stolen from a car", 2, Ct);
        Assert.Equal((ChangeOutcome.Added, 1), (opened.Outcome, opened.Saved!.Number));
        await using var app = await Db.OpenAsAppAsync();
        foreach (var user in Users.Skip(1))
        {
            // Straight into the table, so the timeline still holds one event.
            await using var insert = new NpgsqlCommand(
                "INSERT INTO incident_members (incident_id, user_id, role) VALUES ($1, $2, 'responder')", app);
            insert.Parameters.Add(new NpgsqlParameter { Value = id });
            insert.Parameters.Add(new NpgsqlParameter { Value = user });
            await insert.ExecuteNonQueryAsync(Ct);
        }
        return id;
    }

    public async Task<IReadOnlyList<IncidentEvent>> ReadAsync(
        Guid incident, int after, int limit, CancellationToken cancellationToken) =>
        (await Store.ReadAfterAsync(incident, Users[0], after, limit, cancellationToken))!;

    public async ValueTask DisposeAsync() => await _source.DisposeAsync();
}
