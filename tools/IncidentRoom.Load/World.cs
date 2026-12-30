using IncidentRoom.Core.Incidents;
using IncidentRoom.Web.Accounts;
using Npgsql;

namespace IncidentRoom.Load;

internal sealed record Person(Guid Id, string Cookie);

/// <summary>The made-up people and incidents, and the servers they use.</summary>
internal sealed class World(string program, string database) : IAsyncDisposable
{
    private readonly List<Server> _servers = [];
    private int _next;

    public NpgsqlDataSource Db { get; } = NpgsqlDataSource.Create(database);

    public IReadOnlyList<Person> People { get; private set; } = [];

    public IncidentStore Store => field ??= new IncidentStore(Db);

    public async Task<Server> StartServerAsync()
    {
        var server = await Server.StartAsync(program, database);
        lock (_servers)
        {
            _servers.Add(server);
        }
        return server;
    }

    /// <summary>Copies of the server take turns, as behind a load balancer that skips dead ones.</summary>
    public Server Pick()
    {
        lock (_servers)
        {
            var alive = _servers.Where(s => s.Alive).ToList();
            return alive[_next++ % alive.Count];
        }
    }

    public async Task AddPeopleAsync(int count)
    {
        var password = Guid.NewGuid().ToString();
        await new Users(Db).CreateAsync("first@example.test", "First", password, CancellationToken.None);
        // One password hash for everyone: making hundreds takes long and measures nothing.
        await using var copy = Db.CreateCommand("""
            INSERT INTO users (id, email, display_name, password_hash)
            SELECT gen_random_uuid(), 'person' || n || '@example.test', 'Person ' || n, password_hash
            FROM users, generate_series(1, $1) AS n WHERE email = 'first@example.test'
            RETURNING id, email
            """);
        copy.Parameters.Add(new NpgsqlParameter { Value = count });
        var added = new List<(Guid Id, string Email)>();
        await using (var reader = await copy.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                added.Add((reader.GetGuid(0), reader.GetString(1)));
            }
        }
        var people = new Person[count];
        await Parallel.ForEachAsync(Enumerable.Range(0, count), async (i, _) =>
            people[i] = new Person(added[i].Id, await Pick().SignInAsync(added[i].Email, password)));
        People = people;
    }

    public async Task<bool> IsSavedAsync(Guid requestId)
    {
        await using var command = Db.CreateCommand("SELECT EXISTS (SELECT 1 FROM incident_events WHERE request_id = $1)");
        command.Parameters.Add(new NpgsqlParameter { Value = requestId });
        return await command.ExecuteScalarAsync() is true;
    }

    /// <summary>The first person leads, and the rest are responders. Added straight to the table, so the timeline starts at 1.</summary>
    public async Task<Guid> OpenIncidentAsync(IEnumerable<Person> people)
    {
        var ids = people.Select(p => p.Id).ToArray();
        var incident = Guid.CreateVersion7();
        await Store.OpenAsync(incident, ids[0], "A made-up incident", 2, CancellationToken.None);
        await using var members = Db.CreateCommand(
            "INSERT INTO incident_members (incident_id, user_id, role) SELECT $1, unnest($2), 'responder'");
        members.Parameters.Add(new NpgsqlParameter { Value = incident });
        members.Parameters.Add(new NpgsqlParameter { Value = ids[1..] });
        await members.ExecuteNonQueryAsync();
        return incident;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
        await Db.DisposeAsync();
    }
}
