using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Tests.Database;
using IncidentRoom.Web.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IncidentRoom.Tests.Web;

/// <summary>The real app on a migrated test database.</summary>
public sealed class TestApp(TestDatabase db) : WebApplicationFactory<Program>
{
    public const string Origin = "https://room.example.test";
    public const string Password = "violet tractor under nine moons";

    /// <summary>What the page's build would leave, in miniature.</summary>
    private static readonly Lazy<string> PageFolder = new(() =>
    {
        var folder = Directory.CreateTempSubdirectory("incident-room-page-").FullName;
        Directory.CreateDirectory(Path.Combine(folder, "assets"));
        File.WriteAllText(Path.Combine(folder, "index.html"), "<!doctype html><title>Incident room</title>");
        File.WriteAllText(Path.Combine(folder, "assets", "index-abc123.js"), "export {};");
        return folder;
    });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TestApp> StartAsync(PostgresFixture postgres) =>
        new(await (await postgres.CreateDatabaseAsync()).MigrateAsync());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseWebRoot(PageFolder.Value);
        builder.UseSetting("App:PublicUrl", Origin);
        builder.UseSetting("ConnectionStrings:App", db.AppConnectionString);
    }

    /// <summary>A browser on the app's own page: it keeps cookies and says where it is.</summary>
    public HttpClient Browser(string? origin = Origin)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin), AllowAutoRedirect = false });
        if (origin is not null)
        {
            client.DefaultRequestHeaders.Add("Origin", origin);
        }
        return client;
    }

    public async Task<Guid> AddUserAsync(string name) =>
        (await Services.GetRequiredService<Users>().CreateAsync(EmailOf(name), name, Password, Ct))!.Value;

    /// <summary>The session cookie of someone who just signed in, for a live connection.</summary>
    public async Task<string> CookieAsync(string name)
    {
        using var browser = Browser();
        using var response = await SignInAsync(browser, name, Password);
        return Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
    }

    public async Task<HttpClient> SignedInAsync(string name)
    {
        var browser = Browser();
        using var response = await SignInAsync(browser, name, Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return browser;
    }

    public static Task<HttpResponseMessage> SignInAsync(HttpClient browser, string name, string password) =>
        browser.PostAsJsonAsync(Url("/api/session"), new { email = EmailOf(name), password }, Ct);

    public static async Task<HttpStatusCode> StatusAsync(HttpClient browser, string path = "/api/session")
    {
        using var response = await browser.GetAsync(Url(path), Ct);
        return response.StatusCode;
    }

    public static async Task<JsonElement> JsonAsync(HttpClient browser, string path) =>
        await browser.GetFromJsonAsync<JsonElement>(Url(path), Ct);

    /// <summary>An incident led by the first person, with others on it in the roles given.</summary>
    public async Task<Guid> OpenIncidentAsync(Guid lead, params (Guid User, string Role)[] others)
    {
        var store = Services.GetRequiredService<IncidentStore>();
        var id = Guid.CreateVersion7();
        await store.OpenAsync(id, lead, "Leaked key", 1, Ct);
        foreach (var (user, role) in others)
        {
            Assert.Equal(ChangeOutcome.Added, (await store.SetMemberAsync(id, Guid.NewGuid(), lead, user, role, Ct)).Outcome);
        }
        return id;
    }

    public async Task SqlAsync(string sql)
    {
        await using var app = await db.OpenAsAppAsync();
        await using var command = new NpgsqlCommand(sql, app);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public static string EmailOf(string name) => $"{name}@example.test";

    public static Uri Url(string path) => new(path, UriKind.Relative);
}
