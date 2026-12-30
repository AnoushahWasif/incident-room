namespace IncidentRoom.Core.Incidents;

/// <summary>
/// Lets changes to the same incident wait in memory instead of in the database. They take turns there anyway, but
/// each would hold a connection while it waits, and one busy incident could use up all of them.
/// </summary>
internal sealed class Queues
{
    private readonly Dictionary<Guid, Queue> _queues = [];

    private sealed class Queue
    {
        public SemaphoreSlim Turn { get; } = new(1);

        /// <summary>How many are waiting or having their turn. The last one out clears the queue away.</summary>
        public int People { get; set; }
    }

    public async Task<T> InTurnAsync<T>(Guid incidentId, Func<Task<T>> change, CancellationToken cancellationToken)
    {
        Queue queue;
        lock (_queues)
        {
            if (!_queues.TryGetValue(incidentId, out queue!))
            {
                _queues[incidentId] = queue = new Queue();
            }
            queue.People++;
        }
        try
        {
            await queue.Turn.WaitAsync(cancellationToken);
            try
            {
                return await change();
            }
            finally
            {
                queue.Turn.Release();
            }
        }
        finally
        {
            lock (_queues)
            {
                if (--queue.People == 0)
                {
                    _queues.Remove(incidentId);
                }
            }
        }
    }
}
