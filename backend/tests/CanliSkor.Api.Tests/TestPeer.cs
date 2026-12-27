using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace CanliSkor.Api.Tests;

/// <summary>
/// Gives a request the connection address named in <see cref="Header"/>, before anything of ours sees it: the address
/// of whoever is connected, which on Render is a proxy.
/// </summary>
internal sealed class TestPeer : IStartupFilter
{
    public const string Header = "X-Test-Peer";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextStep) =>
        {
            if (IPAddress.TryParse(context.Request.Headers[Header], out var peer))
            {
                context.Connection.RemoteIpAddress = peer;
            }

            return nextStep();
        });
        next(app);
    };

    /// <summary>An address nobody else in the tests has, so tests don't use up each other's limits.</summary>
    public static string Someone()
    {
        Span<byte> address = stackalloc byte[4];
        Random.Shared.NextBytes(address);
        address[0] = 203;
        return new IPAddress(address).ToString();
    }
}
