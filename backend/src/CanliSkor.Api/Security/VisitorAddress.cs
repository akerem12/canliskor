using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace CanliSkor.Api.Security;

/// <summary>
/// Finds out who is asking. On Render a request passes Cloudflare and Render's own proxy, so the connection is always
/// a proxy's. Cloudflare puts the visitor's address in <c>CF-Connecting-IP</c> and overwrites what the visitor sent
/// there. The header is only believed where it can't be made up: on Render (which sets <c>RENDER</c>), and only on a
/// connection from inside its network. Everywhere else, and when in doubt, the connection's own address counts.
/// <para><c>X-Forwarded-For</c> is never used: visitors can write into it.</para>
/// </summary>
public static partial class VisitorAddress
{
    private const string Header = "CF-Connecting-IP";

    /// <summary>More networks to take a proxy's word from, as "address/bits"; for a host with public proxy addresses.</summary>
    private const string MoreNetworksSetting = "Proxy:KnownNetworks";

    // Addresses that don't exist on the internet: who connects from one is inside the hosting company's network.
    private static readonly IPNetwork[] InternalNetworks =
    [
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("::1/128"), IPNetwork.Parse("fc00::/7"), IPNetwork.Parse("fe80::/10"),
    ];

    public static IServiceCollection AddVisitorAddress(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            // Only whether the visitor came by https, from the proxy right in front of us.
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in KnownNetworks(configuration))
            {
                options.KnownIPNetworks.Add(network);
            }
        });

    /// <summary>From here on <c>Connection.RemoteIpAddress</c> is the visitor's.</summary>
    public static WebApplication UseVisitorAddress(this WebApplication app)
    {
        app.UseForwardedHeaders();
        if (!app.Configuration.GetValue("RENDER", false))
        {
            return app;
        }

        var networks = KnownNetworks(app.Configuration);
        app.Use((context, next) =>
        {
            var header = context.Request.Headers[Header];
            if (header.Count == 0)
            {
                return next();
            }

            if (!IsIn(networks, context.Connection.RemoteIpAddress))
            {
                LogUnknownProxy(app.Logger, NetworkOf(context.Connection.RemoteIpAddress), MoreNetworksSetting.Replace(":", "__", StringComparison.Ordinal));
            }
            else if (header.Count == 1 && IPAddress.TryParse(header[0], out var visitor))
            {
                context.Connection.RemoteIpAddress = visitor;
            }

            return next();
        });

        return app;
    }

    /// <summary>What the limits count by: the address, or for IPv6 its /64, all of which one household can use.</summary>
    public static string LimitKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
            : address.ToString();
    }

    private static List<IPNetwork> KnownNetworks(IConfiguration configuration) =>
        [.. InternalNetworks, .. (configuration.GetSection(MoreNetworksSetting).Get<string[]>() ?? []).Select(IPNetwork.Parse)];

    private static bool IsIn(List<IPNetwork> networks, IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return networks.Exists(network => network.Contains(plain));
    }

    /// <summary>Enough to recognise a proxy's network by, not a visitor.</summary>
    private static string NetworkOf(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var bytes = plain.GetAddressBytes();
        Array.Clear(bytes, bytes.Length / 2, bytes.Length - (bytes.Length / 2));
        return $"{new IPAddress(bytes)}/{bytes.Length * 4}";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A proxy header came from {Network}, which isn't a known proxy network, so it was ignored and visitors behind it share their limits. If that is the host's own proxy, add it to {Setting}")]
    private static partial void LogUnknownProxy(ILogger logger, string network, string setting);
}
