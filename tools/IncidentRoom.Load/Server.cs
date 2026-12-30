using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace IncidentRoom.Load;

/// <summary>One copy of the server, as a program of its own so that it can be killed.</summary>
internal sealed class Server : IAsyncDisposable
{
    private const string Origin = "https://room.example.test";
    private const string Listening = "Now listening on: ";
    private readonly Process _process;
    private readonly HttpClient _http;

    private Server(Process process, Uri address)
    {
        _process = process;
        // Cookies are passed by hand, because one client speaks for hundreds of people.
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.Add("Origin", Origin);
    }

    public bool Alive { get; private set; } = true;

    /// <summary>What the servers said went wrong, and how often.</summary>
    public static ConcurrentDictionary<string, int> Errors { get; } = new();

    public static async Task<Server> StartAsync(string program, string database)
    {
        var start = new ProcessStartInfo("dotnet", [program])
        {
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(program),
        };
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["App__PublicUrl"] = Origin;
        start.Environment["ConnectionStrings__App"] = database;
        // Everyone comes from one address here, and a few people write as much as a crowd.
        start.Environment["App__SignInsPerMinute"] = "100000";
        start.Environment["App__ChangesPerMinute"] = "100000";
        var process = Process.Start(start)!;
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            var at = line.IndexOf(Listening, StringComparison.Ordinal);
            if (at >= 0)
            {
                var address = new Uri(line[(at + Listening.Length)..].Trim());
                // Keep reading, or the server would stop once the pipe is full.
                _ = ReadErrorsAsync(process.StandardOutput);
                return new Server(process, address);
            }
        }
        throw new InvalidOperationException("The server ended before it was listening.");
    }

    public async Task<string> SignInAsync(string email, string password)
    {
        using var response = await _http.PostAsJsonAsync(Url("/api/session"), new { email, password });
        response.EnsureSuccessStatusCode();
        return response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    }

    public async Task PostAsync(string cookie, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(path)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", cookie);
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    public async Task<List<Seen>> EventsAfterAsync(string cookie, Guid incident, int after)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url($"/api/incidents/{incident}/events?after={after}"));
        request.Headers.Add("Cookie", cookie);
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<List<Seen>>())!;
    }

    public HubConnection Connection(string cookie) => new HubConnectionBuilder()
        .WithUrl(new Uri(_http.BaseAddress!, LiveHub.Path), options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.Headers["Cookie"] = cookie;
            options.Headers["Origin"] = Origin;
        }).Build();

    public void Kill()
    {
        Alive = false;
        _process.Kill();
    }

    public async ValueTask DisposeAsync()
    {
        Alive = false;
        if (!_process.HasExited)
        {
            _process.Kill();
        }
        await _process.WaitForExitAsync();
        _process.Dispose();
        _http.Dispose();
    }

    private static async Task ReadErrorsAsync(StreamReader output)
    {
        while (await output.ReadLineAsync() is { } line)
        {
            // The first line of each exception, without the stack under it.
            if (line.Contains("Exception", StringComparison.Ordinal) && !line.TrimStart().StartsWith("at ", StringComparison.Ordinal))
            {
                Errors.AddOrUpdate(line.Trim(), 1, (_, count) => count + 1);
            }
        }
    }

    private static Uri Url(string path) => new(path, UriKind.Relative);
}

internal sealed record Seen(int Number, Guid RequestId, string Kind);
