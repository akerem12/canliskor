using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Infrastructure.Http;

/// <summary>What every HTTP client of ours has in common: where it may go, how much it may ask and how much it takes.</summary>
internal static class HttpClientProtection
{
    /// <summary>The first handler, so a retry isn't counted again. Must be added before any other.</summary>
    public static IHttpClientBuilder AddBudget(this IHttpClientBuilder builder, int perMinute, int livePerMinute = 0)
    {
        builder.Services.AddKeyedSingleton(builder.Name, (sp, _) => new RequestBudget(sp.GetRequiredService<TimeProvider>(), perMinute, livePerMinute));
        return builder.AddHttpMessageHandler(sp => new RequestBudgetHandler(sp.GetRequiredKeyedService<RequestBudget>(builder.Name)));
    }

    /// <summary>
    /// The last handler, right before the network. Must be added after every other. Also asks for compressed answers:
    /// a scoreboard of ESPN's is 45 kB as text and 5 kB compressed, and the free host watches how much a server fetches.
    /// </summary>
    /// <param name="maxAnswerBytes">An answer beyond this is given up on instead of filling the memory.</param>
    public static IHttpClientBuilder AllowOnly(this IHttpClientBuilder builder, AllowedHosts hosts, long maxAnswerBytes, int maxRedirects = 5) =>
        builder
            .ConfigureHttpClient(client => client.MaxResponseContentBufferSize = maxAnswerBytes)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
            .AddHttpMessageHandler(() => new AllowedHostsHandler(hosts, maxRedirects));
}
