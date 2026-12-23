using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public sealed class Formula1ServiceTests : IDisposable
{
    // Between round 1 (finished two weeks ago) and round 2 (in a week).
    private static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Provider _provider = new();
    private readonly Formula1Service _service;

    public Formula1ServiceTests() =>
        _service = new Formula1Service(_provider, _provider, _provider, _provider, new Store(), _time, NullLogger<Formula1Service>.Instance);

    public void Dispose() => _service.Dispose();

    [Fact]
    public async Task Calendar_has_the_winners_of_finished_races()
    {
        var calendar = (await _service.GetCalendarAsync(2026))!;

        Assert.Equal([F1RaceStatus.Finished, F1RaceStatus.Upcoming], calendar.Value.Select(e => e.Status));
        Assert.Equal("Russell", Assert.Single(calendar.Value[0].Winners).Driver.FamilyName);
        Assert.Empty(calendar.Value[1].Winners);
        Assert.False(calendar.Outdated);
    }

    [Fact]
    public async Task Calendar_is_shown_without_winners_if_only_those_fail()
    {
        _provider.Failing.Add("winners");

        var calendar = (await _service.GetCalendarAsync(2026))!;

        Assert.Equal(2, calendar.Value.Count);
        Assert.Empty(calendar.Value[0].Winners);
        Assert.True(calendar.Outdated);
    }

    [Fact]
    public async Task Fresh_data_is_not_asked_for_again_and_stale_data_is()
    {
        await _service.GetDriverStandingsAsync(2026);
        await _service.GetDriverStandingsAsync(2026);
        Assert.Equal(1, _provider.Count("drivers"));

        _time.Advance(Formula1Service.CurrentSeasonRefreshAfter);
        await _service.GetDriverStandingsAsync(2026);
        Assert.Equal(2, _provider.Count("drivers"));
    }

    [Fact]
    public async Task Past_seasons_are_kept_much_longer()
    {
        await _service.GetConstructorStandingsAsync(2025);
        _time.Advance(TimeSpan.FromDays(6));
        await _service.GetConstructorStandingsAsync(2025);

        Assert.Equal(1, _provider.Count("constructors"));
    }

    [Fact]
    public async Task Visitors_at_the_same_time_share_one_request()
    {
        var release = new TaskCompletionSource();
        _provider.Wait = release.Task;
        var visitors = Enumerable.Range(0, 10).Select(_ => _service.GetDriverStandingsAsync(2026)).ToList();
        release.SetResult();
        await Task.WhenAll(visitors);

        Assert.Equal(1, _provider.Count("drivers"));
    }

    [Fact]
    public async Task Last_known_data_is_served_and_marked_when_the_source_fails()
    {
        await _service.GetDriverStandingsAsync(2026);
        _time.Advance(TimeSpan.FromDays(1));
        _provider.Failing.Add("drivers");

        var standings = (await _service.GetDriverStandingsAsync(2026))!;

        Assert.True(standings.Outdated);
        Assert.Equal(Now, standings.FetchedAtUtc);
        Assert.Single(standings.Value);
    }

    [Fact]
    public async Task A_failure_is_not_repeated_for_every_visitor()
    {
        _provider.Failing.Add("drivers");
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<Formula1DataProviderException>(() => _service.GetDriverStandingsAsync(2026));
        }

        Assert.Equal(1, _provider.Count("drivers"));

        _provider.Failing.Clear();
        _time.Advance(Formula1Service.RetryFailedAfter);
        Assert.False((await _service.GetDriverStandingsAsync(2026))!.Outdated);
    }

    [Theory]
    [InlineData(1949)]
    [InlineData(2028)]
    [InlineData(-1)]
    public async Task Impossible_seasons_never_reach_the_source(int season)
    {
        Assert.Null(await _service.GetCalendarAsync(season));
        Assert.Null(await _service.GetDriverStandingsAsync(season));
        Assert.Null(await _service.GetConstructorStandingsAsync(season));
        Assert.Null(await _service.GetRaceAsync(season, 1));
        Assert.Empty(_provider.Requests);
    }

    [Fact]
    public async Task Results_are_only_asked_for_once_the_race_has_started()
    {
        Assert.Null(await _service.GetRaceAsync(2026, 99));
        var upcoming = (await _service.GetRaceAsync(2026, 2))!;
        Assert.Equal((F1RaceStatus.Upcoming, 0), (upcoming.Value.Status, upcoming.Value.Results.Count));
        Assert.Equal(0, _provider.Count("results"));

        var finished = (await _service.GetRaceAsync(2026, 1))!;
        Assert.Single(finished.Value.Results);
        Assert.Equal(1, _provider.Count("results"));
    }

    [Fact]
    public async Task An_awaited_result_is_asked_for_more_often_than_a_settled_one()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 3, 29, 9, 0, 0, TimeSpan.Zero));
        await _service.GetRaceAsync(2026, 1);
        await _service.GetRaceAsync(2026, 2);
        _time.Advance(Formula1Service.NewResultRefreshAfter);
        await _service.GetRaceAsync(2026, 1);
        await _service.GetRaceAsync(2026, 2);

        Assert.Equal(1, _provider.Count("results:1"));
        Assert.Equal(2, _provider.Count("results:2"));
    }

    [Fact]
    public async Task Only_races_with_a_sprint_have_a_sprint_result()
    {
        Assert.Null(await _service.GetSprintAsync(2026, 1));
        Assert.Empty((await _service.GetSprintAsync(2026, 2))!.Value.Results);
        Assert.Equal(0, _provider.Count("sprint"));

        // The day before the race.
        _time.SetUtcNow(new DateTimeOffset(2026, 3, 28, 6, 0, 0, TimeSpan.Zero));
        Assert.Single((await _service.GetSprintAsync(2026, 2))!.Value.Results);
    }

    [Theory]
    [InlineData("2026-03-29T04:59:00Z", F1RaceStatus.Upcoming)]
    [InlineData("2026-03-29T05:00:00Z", F1RaceStatus.InProgress)]
    [InlineData("2026-03-29T08:00:00Z", F1RaceStatus.Finished)]
    public void Status_goes_by_the_clock(string now, F1RaceStatus expected) =>
        Assert.Equal(expected, Provider.Races[1].StatusAt(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task A_profile_has_career_and_photo()
    {
        var profile = (await _service.GetDriverAsync("russell"))!;

        Assert.Equal(9, profile.Value.Career!.Totals.Wins);
        Assert.Equal(["suit:2026:russell:mercedes", "https://pictures.test/George Russell"], profile.Value.Pictures.Select(p => p.Url));
        Assert.False(profile.Outdated || profile.Value.CareerMissing);
    }

    [Theory]
    [InlineData("careers")]
    [InlineData("photos")]
    public async Task A_profile_is_shown_without_what_fails(string failing)
    {
        _provider.Failing.Add(failing);
        var profile = (await _service.GetDriverAsync("russell"))!;

        Assert.Equal("Russell", profile.Value.Driver.FamilyName);
        Assert.Equal(failing == "careers", profile.Value.CareerMissing);
        Assert.Equal(failing == "careers", profile.Value.Career is null);
        Assert.Equal(failing == "photos" ? 1 : 2, profile.Value.Pictures.Count);
    }

    [Fact]
    public async Task The_statistics_are_loaded_once_for_all_profiles()
    {
        await _service.GetDriverAsync("russell");
        var team = (await _service.GetConstructorAsync("mercedes"))!;
        Assert.Equal((null, false), (team.Value.Career, team.Value.CareerMissing));
        Assert.Equal(1, _provider.Count("careers"));
    }

    [Fact]
    public async Task Unknown_ids_are_asked_for_once_and_impossible_ones_never()
    {
        Assert.Null(await _service.GetDriverAsync("nobody"));
        Assert.Null(await _service.GetDriverAsync("nobody"));
        Assert.Equal(1, _provider.Count("driver"));

        Assert.Null(await _service.GetDriverAsync("../seasons"));
        Assert.Null(await _service.GetDriverAsync(new string('a', 61)));
        Assert.Null(await _service.GetConstructorAsync(""));
        Assert.Equal(1, _provider.Count("driver"));
        Assert.Equal(0, _provider.Count("constructor"));
    }

    [Fact]
    public async Task Pictures_for_the_standings_go_by_id()
    {
        var photos = (await _service.GetDriverPicturesAsync(2026))!;
        Assert.Equal(["suit:2026:russell:mercedes", "https://pictures.test/George Russell"], photos.Value["russell"].Select(p => p.Url));

        // The team has no article, so there is nothing to ask for.
        Assert.Equal("logo:2026:mercedes", Assert.Single((await _service.GetConstructorPicturesAsync(2026))!.Value["mercedes"]).Url);
        Assert.Equal(1, _provider.Count("photos"));
        Assert.Null(await _service.GetDriverPicturesAsync(1949));
    }

    [Fact]
    public async Task A_driver_who_changed_teams_wears_the_suit_of_the_last_race()
    {
        _provider.StandingsTeams = [new("mercedes", "Mercedes"), new("williams", "Williams")];
        Assert.Equal("suit:2026:russell:mercedes", (await _service.GetDriverAsync("russell"))!.Value.Pictures[0].Url);

        // Without its result, the last team of the season's list has to do.
        _provider.Failing.Add("results:1");
        _time.Advance(TimeSpan.FromDays(1));
        using var fresh = new Formula1Service(_provider, _provider, _provider, _provider, new Store(), _time, NullLogger<Formula1Service>.Instance);
        Assert.Equal("suit:2026:russell:williams", (await fresh.GetDriverAsync("russell"))!.Value.Pictures[0].Url);
    }

    [Fact]
    public async Task Until_the_new_season_begins_the_last_one_counts()
    {
        _provider.SeasonWithoutStandings = 2027;
        _time.SetUtcNow(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal("suit:2026:russell:mercedes", (await _service.GetDriverPicturesAsync(2026))!.Value["russell"][0].Url);
    }

    private sealed class Store : IFormula1Store
    {
        private readonly Dictionary<string, object> _entries = [];

        public Timestamped<T>? Get<T>(string key)
            where T : class => _entries.GetValueOrDefault(key) as Timestamped<T>;

        public void Set<T>(string key, Timestamped<T> entry, bool keep)
            where T : class => _entries[key] = entry;
    }

    private sealed class Provider : IFormula1DataProvider, IFormula1CareerProvider, IFormula1PictureProvider, IFormula1Careers, IFormula1OfficialPictures
    {
        private static readonly F1Driver Russell = new("russell", "George", "Russell", "RUS", Article: "George Russell");
        private static readonly F1Constructor Mercedes = new("mercedes", "Mercedes");
        private static readonly F1Result Win = new(1, F1Outcome.Classified, Russell, Mercedes, "63", 1, 58, 0, 25, "1:23:06.801", null, false);

        public static readonly IReadOnlyList<F1Race> Races =
        [
            Race(1, new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero)),
            Race(2, new DateTimeOffset(2026, 3, 29, 5, 0, 0, TimeSpan.Zero),
                new F1Session(F1SessionType.Sprint, new DateOnly(2026, 3, 28), new DateTimeOffset(2026, 3, 28, 5, 0, 0, TimeSpan.Zero))),
        ];

        public List<string> Requests { get; } = [];

        public HashSet<string> Failing { get; } = [];

        public IReadOnlyList<F1Constructor> StandingsTeams { get; set; } = [Mercedes];

        public int? SeasonWithoutStandings { get; set; }

        public F1Image Portrait(int season, F1Driver driver, F1Constructor team) => new($"suit:{season}:{driver.Id}:{team.Id}");

        public F1Image Logo(int season, F1Constructor team) => new($"logo:{season}:{team.Id}");

        public Task Wait { get; set; } = Task.CompletedTask;

        public int Count(string what) => Requests.Count(r => r == what || r.StartsWith(what + ":", StringComparison.Ordinal));

        public Task<IReadOnlyList<int>> GetSeasonsAsync(CancellationToken cancellationToken = default) => Answer("seasons", 1950, 2026);

        public Task<IReadOnlyList<F1Race>> GetRacesAsync(int season, CancellationToken cancellationToken = default) => Answer("races", [.. Races]);

        public Task<IReadOnlyList<F1Winner>> GetWinnersAsync(int season, CancellationToken cancellationToken = default) =>
            Answer("winners", new F1Winner(1, Russell, Mercedes));

        public Task<IReadOnlyList<F1Result>> GetRaceResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
            Answer($"results:{round}", Win);

        public Task<IReadOnlyList<F1Result>> GetSprintResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
            Answer("sprint", Win);

        public Task<IReadOnlyList<F1DriverStanding>> GetDriverStandingsAsync(int season, CancellationToken cancellationToken = default) =>
            season == SeasonWithoutStandings ? Answer<F1DriverStanding>("drivers") : Answer("drivers", new F1DriverStanding(1, Russell, StandingsTeams, 25, 1));

        public Task<IReadOnlyList<F1ConstructorStanding>> GetConstructorStandingsAsync(int season, CancellationToken cancellationToken = default) =>
            Answer("constructors", new F1ConstructorStanding(1, Mercedes, 43, 1));

        public Task<IReadOnlyList<F1Driver>> GetDriverAsync(string id, CancellationToken cancellationToken = default) =>
            id == Russell.Id ? Answer("driver", Russell) : Answer<F1Driver>("driver");

        public Task<IReadOnlyList<F1Constructor>> GetConstructorAsync(string id, CancellationToken cancellationToken = default) => Answer("constructor", Mercedes);

        public async Task<IFormula1Careers> GetCareersAsync(CancellationToken cancellationToken = default)
        {
            await Answer("careers", 0);
            return this;
        }

        public F1Career? Of(F1Driver driver) => new(
            "George Russell", "GB", null, null, new F1CareerTotals(0, 150, 9, 30, 9, 12, 1000, 1, 2, 1, 0, null), [], []);

        public F1Career? Of(F1Constructor constructor) => null;

        public async Task<IReadOnlyDictionary<string, F1Image>> GetPhotosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default)
        {
            await Answer("photos", 0);
            return articles.ToDictionary(a => a, a => new F1Image($"https://pictures.test/{a}", PageUrl: "https://pictures.test/about"));
        }

        public Task<IReadOnlyDictionary<string, F1Image>> GetLogosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default) =>
            GetPhotosAsync(articles, cancellationToken);

        private static F1Race Race(int round, DateTimeOffset start, params F1Session[] sessions) =>
            new(2026, round, $"Race {round}", "Circuit", null, null, DateOnly.FromDateTime(start.UtcDateTime), start, sessions);

        private async Task<IReadOnlyList<T>> Answer<T>(string what, params T[] answer)
        {
            Requests.Add(what);
            await Wait;
            return Failing.Contains(what) ? throw new Formula1DataProviderException("down") : answer;
        }
    }
}
