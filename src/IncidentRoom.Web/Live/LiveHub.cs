using IncidentRoom.Web.Accounts;
using Microsoft.AspNetCore.SignalR;

namespace IncidentRoom.Web.Live;

/// <summary>
/// The live connection. It only sends out: changes go over HTTP. The browser joins an incident, fetches everything up
/// to the number it gets back, and is sent whatever comes after. When a number is missing, it fetches again.
/// </summary>
internal sealed class LiveHub(LiveFeed feed, IHubContext<LiveHub> hub) : Hub
{
    public const string Path = "/live";

    private Watcher Watcher => (Watcher)Context.Items[typeof(Watcher)]!;

    public override async Task OnConnectedAsync()
    {
        // This object is gone once the call returns, so the watcher holds on to the connection's own parts.
        var client = hub.Clients.Client(Context.ConnectionId);
        var context = Context;
        var watcher = new Watcher(
            Context.User!.Id(), Context.User!.SessionVersion(),
            message => client.SendCoreAsync(message.Method, message.Arguments), context.Abort);
        if (!feed.Connect(watcher))
        {
            watcher.Stop();
            Context.Abort();
            return;
        }
        Context.Items[typeof(Watcher)] = watcher;
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.ContainsKey(typeof(Watcher)))
        {
            feed.Disconnect(Watcher);
        }
        return base.OnDisconnectedAsync(exception);
    }

    public Task<int?> Join(Guid incidentId) => feed.JoinAsync(incidentId, Watcher, Context.ConnectionAborted);

    public void Leave(Guid incidentId) => feed.Leave(incidentId, Watcher);
}
