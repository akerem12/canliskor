using System.Text.Json.Serialization;
using CanliSkor.Api;
using CanliSkor.Api.Endpoints;
using CanliSkor.Api.Hubs;
using CanliSkor.Api.Logging;
using CanliSkor.Api.Security;
using CanliSkor.Api.Workers;
using CanliSkor.Core;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure;
using CanliSkor.Infrastructure.Storage;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);

// "dotnet CanliSkor.Api.dll migrate up": the database's tables instead of the site.
if (args is [MigrationCommand.Name, .. var migration])
{
    return await MigrationCommand.RunAsync(migration, builder.Configuration, builder.Environment.IsProduction(), Console.Out);
}

builder.Services
    .AddCore(builder.Configuration)
    .AddInfrastructure(builder.Configuration, builder.Environment.IsProduction());

builder.Services.AddHostedService<ScoreboardPollingWorker>();
builder.Services.AddHostedService<PushSubscriberStorageWorker>();
builder.Services.AddHostedService<MatchNotificationWorker>();
builder.Services.AddHostedService<PlayerRatingNotificationWorker>();
builder.Services.AddHostedService<CleanUpWorker>();
if (builder.Services.Any(service => service.ServiceType == typeof(IEmailSender)))
{
    builder.Services.AddHostedService<EmailWorker>();
}

if (builder.Services.Any(service => service.ServiceType == typeof(IMatchRatings)))
{
    builder.Services.AddHostedService<MatchRatingsWorker>();
}

builder.Services.AddKeepAlive(builder.Configuration);

// Enums as strings ("Live", not 1): readable, and reordering the enum can't break clients.
// Same setting for REST and SignalR, so both deliver identical match JSON.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services
    .AddSignalR(o =>
    {
        // A call is a league or a match id; nothing longer has any business here.
        o.MaximumReceiveMessageSize = 4 * 1024;
        o.AddFilter<HubCallLimit>();
    })
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<HubCallLimit>();
builder.Services.AddSingleton<IMatchUpdatePublisher, SignalRMatchUpdatePublisher>();
builder.Services.AddSingleton<AccountConnections>();
if (builder.Services.Any(service => service.ServiceType == typeof(IAccountStore)))
{
    builder.Services.AddSingleton<AccountEvents>();
    builder.Services.AddSingleton<ISignOutListener>(services => services.GetRequiredService<AccountEvents>());
}

builder.Services.AddHealthChecks();
builder.Logging.AddSampler<RepeatedLogSampler>();
builder.AddApiHardening();
builder.Services.AddVisitorAddress(builder.Configuration);
builder.Services.AddSiteAccess(builder.Environment);
builder.Services.AddSecurityHeaders();
builder.Services.AddRateLimits();

var app = builder.Build();

app.UseVisitorAddress();
app.UseExceptionHandler();
app.UseKnownHosts();
app.UseSecurityHeaders();
// Before the compression, which would compress a second time what is compressed already.
app.UseStaticFrontend();
app.UseResponseCompression();
app.UseCors();
app.UseOriginCheck();
app.UseRateLimiter();

app.MapHealthEndpoints();
app.MapLeagueEndpoints();
app.MapMatchEndpoints();
app.MapPushEndpoints();
app.MapFormula1Endpoints();
app.MapAuthEndpoints();
app.MapMeEndpoints();
app.MapHub<LiveScoresHub>(LiveScoresHub.Path).RequireHubCors().RequireRateLimiting(RateLimits.Hub);

app.WarnIfSubscribersAreLost();
app.WarnIfThereAreNoAccounts();
app.WarnIfRatingsLackTheirKey();
app.Run();
return 0;

// Exposes Program to WebApplicationFactory in integration tests.
public partial class Program;
