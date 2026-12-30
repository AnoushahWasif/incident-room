using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace IncidentRoom.Web.Accounts;

internal sealed record SignedInUser(Guid Id, string Name, string Email, int SessionVersion);

/// <summary>Who can sign in. Passwords are hashed by ASP.NET Core Identity's hasher.</summary>
internal sealed class Users(NpgsqlDataSource db)
{
    public const int MinPassword = 12;
    public const int MaxPassword = 128;
    public const int TriesBeforeLock = 5;

    private static readonly PasswordHasher<Users> Hasher = new();

    // Checked when there's no real one to check, so an unknown email takes as long as a wrong password.
    private static readonly string NobodysHash = Hasher.HashPassword(null!, Guid.NewGuid().ToString());

    /// <summary>Null if the email is taken.</summary>
    public async Task<Guid?> CreateAsync(string email, string name, string password, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand(
            "INSERT INTO users (id, email, display_name, password_hash) VALUES ($1, $2, $3, $4) " +
            "ON CONFLICT (lower(email)) DO NOTHING RETURNING id");
        command.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
        command.Parameters.Add(new NpgsqlParameter { Value = email });
        command.Parameters.Add(new NpgsqlParameter { Value = name });
        command.Parameters.Add(new NpgsqlParameter { Value = Hasher.HashPassword(null!, password) });
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>Null for an unknown email, a wrong password, and someone locked out or disabled alike.</summary>
    public async Task<SignedInUser?> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        // Counted before the password is checked. Counting afterwards would let many guesses sent at once all go
        // through before the first of them is counted. A lock that has run out starts the count again.
        await using var claim = db.CreateCommand($"""
            UPDATE users SET
                sign_in_tries = CASE WHEN locked_until IS NULL THEN sign_in_tries + 1 ELSE 1 END,
                locked_until = CASE WHEN locked_until IS NULL AND sign_in_tries + 1 >= {TriesBeforeLock}
                    THEN now() + interval '15 minutes' END
            WHERE lower(email) = lower($1) AND (locked_until IS NULL OR locked_until <= now())
            RETURNING id, display_name, email, session_version, password_hash, disabled_at IS NOT NULL
            """);
        claim.Parameters.Add(new NpgsqlParameter { Value = email });
        SignedInUser? user = null;
        string? hash = null;
        await using (var reader = await claim.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken) && !reader.IsDBNull(4) && !reader.GetBoolean(5))
            {
                user = new SignedInUser(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3));
                hash = reader.GetString(4);
            }
        }
        var right = Hasher.VerifyHashedPassword(null!, hash ?? NobodysHash, password) != PasswordVerificationResult.Failed;
        if (user is null || !right)
        {
            return null;
        }
        await using var reset = db.CreateCommand(
            "UPDATE users SET sign_in_tries = 0, locked_until = NULL WHERE id = $1");
        reset.Parameters.Add(new NpgsqlParameter { Value = user.Id });
        await reset.ExecuteNonQueryAsync(cancellationToken);
        return user;
    }

    /// <summary>Whether a session made earlier still counts. Asked on every request.</summary>
    public async Task<bool> IsCurrentAsync(Guid id, int sessionVersion, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand(
            "SELECT 1 FROM users WHERE id = $1 AND session_version = $2 AND disabled_at IS NULL");
        command.Parameters.Add(new NpgsqlParameter { Value = id });
        command.Parameters.Add(new NpgsqlParameter { Value = sessionVersion });
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<Guid?> FindAsync(string email, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand(
            "SELECT id FROM users WHERE lower(email) = lower($1) AND disabled_at IS NULL");
        command.Parameters.Add(new NpgsqlParameter { Value = email });
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }
}
