using System.Net.Http.Json;
using System.Text.Json;
using IncidentRoom.Tests.Web;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace IncidentRoom.Tests.Live;

/// <summary>Where a copy of the server is, for one signed-in person.</summary>
internal sealed record ServerAddress(HttpClient Http, Func<HubConnection> Connect);

/// <summary>
/// Follows an incident the way the page will: shows an event only if it's the next number, and fetches when one is
/// missing or after reconnecting.
/// </summary>
internal sealed class LiveBrowser(ServerAddress server, Guid incident) : IAsyncDisposable
{
    private readonly SemaphoreSlim _oneAtATime = new(1);
    private readonly List<int> _shown = [];
    private readonly List<int> _pushed = [];
    private ServerAddress _server = server;
    private HubConnection? _connection;

    public LiveBrowser(TestApp app, string cookie, Guid incident)
        : this(new ServerAddress(Http(app, cookie), () => Connection(app, cookie)), incident)
    {
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Event numbers on the screen, in the order they appeared.</summary>
    public IReadOnlyList<int> Shown
    {
        get
        {
            lock (_shown)
            {
                return [.. _shown];
            }
        }
    }

    private int LastShown
    {
        get
        {
            lock (_shown)
            {
                return _shown.Count == 0 ? 0 : _shown[^1];
            }
        }
    }

    /// <summary>Event numbers that arrived over the live connection.</summary>
    public IReadOnlyList<int> Pushed
    {
        get
        {
            lock (_pushed)
            {
                return [.. _pushed];
            }
        }
    }

    public TaskCompletionSource ToldRemoved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static HubConnection Connection(TestApp app, string? cookie, string? origin = TestApp.Origin) =>
        new HubConnectionBuilder().WithUrl($"{TestApp.Origin}{LiveHub.Path}", options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.WebSocketFactory = async (context, cancellationToken) =>
            {
                var client = app.Server.CreateWebSocketClient();
                client.ConfigureRequest = request =>
                {
                    if (cookie is not null)
                    {
                        request.Headers.Cookie = cookie;
                    }
                    if (origin is not null)
                    {
                        request.Headers.Origin = origin;
                    }
                };
                return await client.ConnectAsync(context.Uri, cancellationToken);
            };
        }).Build();

    public async Task<int?> ConnectAsync()
    {
        var connection = _connection = _server.Connect();
        connection.On<Guid, JsonElement[]>(LiveFeed.Events, async (id, events) =>
        {
            Assert.Equal(incident, id);
            var numbers = events.Select(e => e.GetProperty("number").GetInt32()).ToList();
            lock (_pushed)
            {
                _pushed.AddRange(numbers);
            }
            await ShowAsync(numbers);
        });
        connection.On<Guid>(LiveFeed.Removed, _ => ToldRemoved.TrySetResult());
        await connection.StartAsync(Ct);
        var newest = await connection.InvokeAsync<int?>("Join", incident, Ct);
        if (newest is not null)
        {
            await ShowAsync([newest.Value]);
        }
        return newest;
    }

    /// <summary>What a load balancer does when a copy of the server is gone.</summary>
    public async Task<int?> MoveToAsync(ServerAddress server)
    {
        await DropAsync();
        _server = server;
        return await ConnectAsync();
    }

    public async Task DropAsync() => await _connection!.DisposeAsync();

    /// <summary>Waits until the screen shows everything up to a number, or gives up after 20 seconds.</summary>
    public async Task WaitForAsync(int number)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        giveUp.CancelAfter(TimeSpan.FromSeconds(20));
        while (LastShown < number)
        {
            await Task.Delay(20, giveUp.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
        _oneAtATime.Dispose();
    }

    private async Task ShowAsync(List<int> numbers)
    {
        await _oneAtATime.WaitAsync(Ct);
        try
        {
            foreach (var number in numbers)
            {
                var last = LastShown;
                if (number == last + 1)
                {
                    Show(number);
                }
                else if (number > last)
                {
                    foreach (var missed in await _server.Http.GetFromJsonAsync<JsonElement[]>(
                        TestApp.Url($"/api/incidents/{incident}/events?after={last}"), Ct) ?? [])
                    {
                        Show(missed.GetProperty("number").GetInt32());
                    }
                }
            }
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private void Show(int number)
    {
        lock (_shown)
        {
            _shown.Add(number);
        }
    }

    private static HttpClient Http(TestApp app, string cookie)
    {
        var http = app.Browser();
        http.DefaultRequestHeaders.Add("Cookie", cookie);
        return http;
    }
}
