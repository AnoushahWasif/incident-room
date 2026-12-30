using IncidentRoom.Core.Database;
using IncidentRoom.Core.Incidents;
using IncidentRoom.Web.Accounts;
using IncidentRoom.Web.Incidents;
using IncidentRoom.Web.Live;
using IncidentRoom.Web.Page;
using IncidentRoom.Web.Security;
using Microsoft.AspNetCore.Http.Connections;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

if (args is ["migrate"])
{
    await using var connection = new NpgsqlConnection(Required("ConnectionStrings:Migrator"));
    await connection.OpenAsync();
    var applied = await MigrationRunner.ApplyAsync(connection, MigrationScripts.Embedded(), CancellationToken.None);
    Console.WriteLine(applied.Count == 0 ? "Up to date." : $"Applied {string.Join(", ", applied.Select(m => m.FileName))}.");
    return 0;
}

var database = new NpgsqlConnectionStringBuilder(Required("ConnectionStrings:App"));
if (!database.ContainsKey("Maximum Pool Size"))
{
    // Two copies of the server then fit in PostgreSQL's usual 100. Beyond this, requests wait for a free connection.
    database.MaxPoolSize = 40;
}
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database.ConnectionString));
builder.Services.AddSingleton<IncidentStore>();
builder.Services.AddSingleton<Users>();
builder.Services.AddSingleton<LiveFeed>();
builder.Services.AddHostedService<ChangeListener>();
// Browsers only ask to join and leave, which takes a few hundred bytes.
builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 4096);
builder.Services.AddProblemDetails();
builder.Services.AddSecurity(builder.Configuration);
// Nothing this API takes is larger.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);

await using var app = builder.Build();
if (args is ["add-user", ..])
{
    return await AddUserCommand.RunAsync(app.Services, args, Console.In, Console.Out, CancellationToken.None);
}
if (args is ["demo"])
{
    return await DemoCommand.RunAsync(app.Services, builder.Configuration["App:DemoPassword"], Console.Out, CancellationToken.None);
}

if (!Uri.TryCreate(Required("App:PublicUrl"), UriKind.Absolute, out var publicUrl) || publicUrl.Scheme != Uri.UriSchemeHttps)
{
    throw new InvalidOperationException("App:PublicUrl must be the https address people open the app at.");
}

// First, so that everything after it sees the real address.
app.UseTrustedProxies();
app.UseSafeHeaders();
app.UseExceptionHandler();
app.UseHsts();
app.UseStatusCodePages();
app.UsePageFiles();
app.UseSameOriginChanges(publicUrl);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/health/live", () => Results.Ok()).AllowAnonymous();
app.MapSessionEndpoints();
app.MapIncidentEndpoints();
app.MapHub<LiveHub>(LiveHub.Path, options =>
{
    options.Transports = HttpTransportType.WebSockets;
    // The cookie is only checked on connecting, so the connection ends when the cookie does.
    options.CloseOnAuthenticationExpiration = true;
});
app.MapPage();

await app.RunAsync();
return 0;

string Required(string name) =>
    builder.Configuration[name] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"{name} isn't set.");
