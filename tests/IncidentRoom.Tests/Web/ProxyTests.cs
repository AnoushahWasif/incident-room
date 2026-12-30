using System.Net;
using System.Net.Http.Json;
using IncidentRoom.Tests.Database;
using IncidentRoom.Web.Accounts;
using IncidentRoom.Web.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace IncidentRoom.Tests.Web;

public sealed class ProxyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ten wrong sign-ins from one address use up its limit. Then someone at another address tries.</summary>
    [Theory]
    [InlineData("10.0.0.0/24", HttpStatusCode.Unauthorized)]
    // Not our proxy, so what it claims about addresses isn't believed and everyone counts as one.
    [InlineData("10.9.9.0/24", HttpStatusCode.TooManyRequests)]
    [InlineData(null, HttpStatusCode.TooManyRequests)]
    public async Task OnlyATrustedProxyMaySayWhoIsAsking(string? trusted, HttpStatusCode expected)
    {
        await using var app = await TestApp.StartAsync(postgres);
        await using var behindProxy = app.WithWebHostBuilder(builder =>
        {
            if (trusted is not null)
            {
                builder.UseSetting($"{ProxyHeaders.Setting}:0", trusted);
            }
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter>(new FromAddress("10.0.0.7")));
        });
        using var browser = behindProxy.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri(TestApp.Origin) });
        async Task<HttpStatusCode> TryFromAsync(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, TestApp.Url("/api/session"))
            {
                Content = JsonContent.Create(new { email = "nobody@example.test", password = "wrong" }),
            };
            request.Headers.Add("Origin", TestApp.Origin);
            // The first part is what a client might write in itself. Only the last one is from the proxy.
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{Random.Shared.Next(255)}, {address}");
            using var response = await browser.SendAsync(request, Ct);
            return response.StatusCode;
        }

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await TryFromAsync("198.51.100.1"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await TryFromAsync("198.51.100.1"));
        Assert.Equal(expected, await TryFromAsync("198.51.100.2"));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("10.0.0.5")]
    [InlineData("the proxy")]
    [InlineData("")]
    public void AnythingButANetworkIsRefused(string entry) =>
        Assert.Throws<InvalidOperationException>(() => ProxyHeaders.Parse([entry]));

    [Fact]
    public async Task TheDemoCanBeSetUpTwice()
    {
        await using var app = await TestApp.StartAsync(postgres);
        using var output = new StringWriter();

        Assert.Equal(1, await DemoCommand.RunAsync(app.Services, "short", output, Ct));
        Assert.Equal(0, await DemoCommand.RunAsync(app.Services, TestApp.Password, output, Ct));
        Assert.Equal(0, await DemoCommand.RunAsync(app.Services, TestApp.Password, output, Ct));

        Assert.DoesNotContain(TestApp.Password, output.ToString(), StringComparison.Ordinal);
        using var browser = await app.SignedInAsync("cleo");
        var incident = Assert.Single((await TestApp.JsonAsync(browser, "/api/incidents")).EnumerateArray());
        Assert.Equal(("viewer", 7), (incident.GetProperty("myRole").GetString(), incident.GetProperty("lastEvent").GetInt32()));
    }

    private sealed class FromAddress(string address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(address);
                return following(context);
            });
            next(app);
        };
    }
}
