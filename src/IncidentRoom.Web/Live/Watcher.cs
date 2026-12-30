using System.Threading.Channels;

namespace IncidentRoom.Web.Live;

internal sealed record LiveMessage(string Method, params object?[] Arguments);

/// <summary>
/// One live connection, with a queue of its own. Without it, a phone on a bad network would hold up everyone else on
/// the incident. When its queue is full the connection is cut, and the browser reconnects and catches up.
/// </summary>
internal sealed class Watcher
{
    public const int QueueLength = 100;

    private readonly Channel<LiveMessage> _queue = Channel.CreateBounded<LiveMessage>(
        new BoundedChannelOptions(QueueLength) { SingleReader = true });
    private readonly Func<LiveMessage, Task> _send;
    private readonly Action _cut;

    public Watcher(Guid userId, int sessionVersion, Func<LiveMessage, Task> send, Action cut)
    {
        UserId = userId;
        SessionVersion = sessionVersion;
        _send = send;
        _cut = cut;
        _ = SendAllAsync();
    }

    public Guid UserId { get; }

    public int SessionVersion { get; }

    public void Tell(LiveMessage message)
    {
        if (!_queue.Writer.TryWrite(message))
        {
            _cut();
        }
    }

    public void Stop() => _queue.Writer.TryComplete();

    private async Task SendAllAsync()
    {
        try
        {
            await foreach (var message in _queue.Reader.ReadAllAsync())
            {
                await _send(message);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever went wrong, a message may be lost. Cut, so the browser notices and catches up.
            _cut();
        }
    }
}
