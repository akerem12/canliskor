using CanliSkor.Core;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Time;
using CanliSkor.Infrastructure.ApiFootball;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

/// <summary>
/// The app's own registration with a made-up key, a clock to turn and <see cref="FakeApiFootball"/> in place of the
/// network. Two teams' players are ready: the match is Trabzonspor against Konyaspor unless a test says otherwise.
/// </summary>
internal sealed class RatingsApp : IAsyncDisposable, ILoggerProvider, ILogger
{
    /// <summary>Not a key of anybody's.</summary>
    public const string Key = "madeupkeyfortests0000000000000000";

    public static readonly DateTimeOffset Kickoff = new(2026, 12, 27, 14, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services;

    public RatingsApp(FakeTimeProvider? time = null, FakeApiFootball? site = null, params (string Key, string? Value)[] settings)
    {
        Time = time ?? new FakeTimeProvider(Kickoff);
        Site = site ?? new FakeApiFootball(Time);
        _services = Services([
            ("ApiFootball:Enabled", "true"), ("ApiFootball:Leagues:0", "tur.1"), (ApiFootballOptions.KeySettingName, Key), .. settings,
        ]);
    }

    public FakeTimeProvider Time { get; }

    public FakeApiFootball Site { get; }

    public List<string> Log { get; } = [];

    public IMatchRatings Ratings => _services.GetRequiredService<IMatchRatings>();

    public ApiFootballQuota Quota => _services.GetRequiredService<ApiFootballQuota>();

    public ApiFootballClient Client => _services.GetRequiredService<ApiFootballClient>();

    public MatchViewerRegistry Viewers => _services.GetRequiredService<MatchViewerRegistry>();

    public AwaitedRatings Awaited => _services.GetRequiredService<AwaitedRatings>();

    public IHttpClientFactory Http => _services.GetRequiredService<IHttpClientFactory>();

    public static Match Match(string id = "1", string league = "tur.1", DateTimeOffset? kickoff = null, MatchStatus status = MatchStatus.Live, Team? home = null, Team? away = null) => new(
        id, league, kickoff ?? Kickoff, status, null,
        home ?? new Team("997", "Trabzonspor", "Trabzonspor", null), away ?? new Team("7648", "Konyaspor", "Konyaspor", null), new Score(0, 0));

    public static MatchLineups Lineups(string prefix = "") => new(
        Team(Player($"{prefix}h1", "Işık Çağlayan", "1"), Player($"{prefix}h2", "Gökhan Öztürk", "10"), Player($"{prefix}h3", "Umut Şahin", "17")),
        Team(Player($"{prefix}a1", "João Exemplo", "1"), Player($"{prefix}a2", "Ali Örnek", "10")));

    public static TeamLineup Team(params LineupPlayer[] players) => new("4-4-2", null, [players[..^1]], [players[^1]]);

    public static LineupPlayer Player(string id, string name, string? number) => new(id, name, name, number, null, null, null, new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

    /// <summary>The site knows the match as well, with everybody's rating.</summary>
    public void Offer(int fixture = 501, decimal rating = 7.1m, DateTimeOffset? kickoff = null, int offset = 0)
    {
        Site.Fixtures.Add(FakeApiFootball.Fixture(fixture, (998, "Trabzonspor"), (607, "Konyaspor"), kickoff ?? Kickoff));
        Rate(fixture, rating, offset);
    }

    public void Rate(int fixture, decimal rating, int offset = 0)
    {
        var text = rating.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Site.Teams[fixture] =
        [
            FakeApiFootball.Team(998,
                FakeApiFootball.Player(offset + 11, "I. Caglayan", 1, text), FakeApiFootball.Player(offset + 12, "Gokhan Ozturk", 10, text), FakeApiFootball.Player(offset + 13, "U. Şahin", 17, "0", minutes: null)),
            FakeApiFootball.Team(607,
                FakeApiFootball.Player(offset + 21, "Joao Exemplo", 1, text), FakeApiFootball.Player(offset + 22, "A. Örnek", 10, text)),
        ];
    }

    /// <summary>What the scoreboards say now, today's and yesterday's.</summary>
    public async Task KnowAsync(params Match[] matches)
    {
        var store = _services.GetRequiredService<IMatchStore>();
        foreach (var day in matches.GroupBy(match => (match.LeagueCode, Date: IstanbulTime.DateOf(match.KickoffUtc))))
        {
            await store.SetAsync(new ScoreboardSnapshot(new LeagueScoreboard(new League(day.Key.LeagueCode, "x"), day.Key.Date, [.. day]), Time.GetUtcNow()));
        }
    }

    public async Task LineUpAsync(Match match, MatchLineups? lineups) =>
        await _services.GetRequiredService<IMatchStore>().SetDetailAsync(new MatchDetailSnapshot(new MatchDetail(match, [], [], lineups), Time.GetUtcNow()));

    /// <summary>In play, with line-ups, and one page of it open.</summary>
    public async Task<Match> OpenAsync(Match? match = null, MatchLineups? lineups = null)
    {
        match ??= Match();
        await KnowAsync(match);
        await LineUpAsync(match, lineups ?? Lineups());
        Viewers.Watch($"visitor-{match.Id}", match.LeagueCode, match.Id);
        return match;
    }

    /// <summary>Lets time pass the way the worker does.</summary>
    public async Task PassAsync(TimeSpan time)
    {
        for (var end = Time.GetUtcNow() + time; Time.GetUtcNow() < end;)
        {
            await Ratings.RefreshAsync();
            Time.Advance(TimeSpan.FromSeconds(15));
        }

        await Ratings.RefreshAsync();
    }

    public ServiceProvider Services(params (string Key, string? Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Football:Leagues:0", "tur.1")])
            .AddInMemoryCollection(settings.GroupBy(s => s.Key).Select(s => new KeyValuePair<string, string?>(s.Key, s.Last().Value)))
            .Build();
        var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(this))
            .AddCore(configuration)
            .AddInfrastructure(configuration, isProduction: true);
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Time));
        services.PostConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = Site));
        return services.BuildServiceProvider();
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    ILogger ILoggerProvider.CreateLogger(string categoryName) => this;

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Log.Add($"{logLevel}: {formatter(state, exception)} {exception}");

    void IDisposable.Dispose()
    {
    }
}
