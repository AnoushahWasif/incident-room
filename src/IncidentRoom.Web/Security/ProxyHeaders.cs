using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace IncidentRoom.Web.Security;

/// <summary>
/// Behind a proxy every request seems to come from the proxy, so everyone would share one sign-in limit. The proxy
/// says who really asked in X-Forwarded-For, but anyone can send that header. So it's believed only when it comes from
/// the networks in App:TrustedProxies.
/// </summary>
internal static class ProxyHeaders
{
    public const string Setting = "App:TrustedProxies";

    public static void UseTrustedProxies(this WebApplication app)
    {
        var networks = Parse(app.Configuration.GetSection(Setting).Get<string[]>() ?? []);
        // With an empty list the middleware would believe everyone, so it's left out.
        if (networks.Count == 0)
        {
            return;
        }
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };
        // It trusts the machine itself unless told otherwise.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        networks.ForEach(options.KnownIPNetworks.Add);
        app.UseForwardedHeaders(options);
    }

    public static List<IPNetwork> Parse(IEnumerable<string> entries) => entries.Select(entry =>
    {
        // A /0 would be everyone on the internet.
        if (IPNetwork.TryParse(entry, out var network) && network.PrefixLength > 0)
        {
            return network;
        }
        throw new InvalidOperationException($"{Setting} takes networks such as 10.0.0.0/24, or 10.0.0.5/32 for one address. This isn't one: {entry}");
    }).ToList();
}
