using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Npgsql;

namespace IncidentRoom.Web.Live;

/// <summary>
/// Hears from PostgreSQL when any copy of the server saves an event. A notification can get lost, when this copy's
/// connection drops for example, so it also looks at every open incident after connecting and then every 10 seconds.
/// </summary>
internal sealed partial class ChangeListener(NpgsqlDataSource db, LiveFeed feed, ILogger<ChangeListener> logger)
    : BackgroundService
{
    /// <summary>What the connection calls itself, to find it in pg_stat_activity.</summary>
    public const string ConnectionName = "incident-room-listener";

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    // A field for the [LoggerMessage] method below to find.
    private readonly ILogger<ChangeListener> _logger = logger;

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Whatever went wrong, the answer is to connect again. Ending here would stop live updates for good.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                LogLost(e);
            }
            try
            {
                await Task.Delay(RetryAfter, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenConnectionAsync(cancellationToken);
        connection.Notification += (_, message) =>
        {
            if (Guid.TryParse(message.Payload, out var incidentId))
            {
                feed.Changed(incidentId);
            }
        };
        await ExecuteAsync(
            connection, $"SET application_name = '{ConnectionName}'; LISTEN incident_events", cancellationToken);
        // Only once listening, or something saved in between would be missed by both.
        feed.AllMayHaveChanged();
        var sinceLook = Stopwatch.StartNew();
        while (true)
        {
            var left = LookEvery - sinceLook.Elapsed;
            if (left > TimeSpan.Zero)
            {
                await connection.WaitAsync(left, cancellationToken);
                continue;
            }
            // A connection cut without a word looks just like a quiet one until it's used.
            await ExecuteAsync(connection, "SELECT 1", cancellationToken);
            feed.AllMayHaveChanged();
            sinceLook.Restart();
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Only called with constants from this class.")]
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Lost the connection that hears about new events. Connecting again; nothing is missed, only later")]
    private partial void LogLost(Exception exception);
}
