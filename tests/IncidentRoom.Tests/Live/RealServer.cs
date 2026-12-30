using System.Diagnostics;
using IncidentRoom.Tests.Database;
using IncidentRoom.Tests.Web;
using IncidentRoom.Web.Live;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace IncidentRoom.Tests.Live;

/// <summary>
/// The app as a program of its own, so that it can really be killed. Stopping the in-memory one closes everything
/// politely, which is not what a crash does.
/// </summary>
internal sealed class RealServer : IAsyncDisposable
{
    private const string Listening = "Now listening on: ";
    private readonly Process _process;
    private readonly List<HttpClient> _clients = [];

    private RealServer(Process process, Uri address)
    {
        _process = process;
        Address = address;
    }

    public Uri Address { get; }

    public static async Task<RealServer> StartAsync(TestDatabase db)
    {
        var start = new ProcessStartInfo("dotnet", [ProgramPath()]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // Port 0 lets the system pick a free one.
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["App__PublicUrl"] = TestApp.Origin;
        start.Environment["ConnectionStrings__App"] = db.AppConnectionString;
        var process = Process.Start(start)!;
        var address = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new List<string>();
        void Read(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null)
            {
                return;
            }
            lock (output)
            {
                output.Add(line.Data);
            }
            var at = line.Data.IndexOf(Listening, StringComparison.Ordinal);
            if (at >= 0)
            {
                address.TrySetResult(new Uri(line.Data[(at + Listening.Length)..].Trim()));
            }
        }
        process.OutputDataReceived += Read;
        process.ErrorDataReceived += Read;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            return new RealServer(
                process, await address.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        }
        catch (TimeoutException)
        {
            process.Kill();
            process.Dispose();
            lock (output)
            {
                throw new InvalidOperationException("The server didn't start:\n" + string.Join('\n', output));
            }
        }
    }

    /// <summary>No goodbye to anyone, like a crash or a power cut.</summary>
    public void Kill() => _process.Kill();

    public HttpClient Browser(string? cookie = null)
    {
        var http = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Add("Origin", TestApp.Origin);
        if (cookie is not null)
        {
            http.DefaultRequestHeaders.Add("Cookie", cookie);
        }
        _clients.Add(http);
        return http;
    }

    public ServerAddress For(string cookie) => new(Browser(cookie), () => new HubConnectionBuilder()
        .WithUrl(new Uri(Address, LiveHub.Path), options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.Headers["Cookie"] = cookie;
            options.Headers["Origin"] = TestApp.Origin;
        }).Build());

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        if (!_process.HasExited)
        {
            _process.Kill();
        }
        await _process.WaitForExitAsync(CancellationToken.None);
        _process.Dispose();
    }

    private static string ProgramPath()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "IncidentRoom.slnx")))
        {
            root = root.Parent;
        }
        var build = AppContext.BaseDirectory.Contains("Release", StringComparison.Ordinal) ? "Release" : "Debug";
        return Path.Combine(root!.FullName, "src", "IncidentRoom.Web", "bin", build, "net10.0", "IncidentRoom.Web.dll");
    }
}
