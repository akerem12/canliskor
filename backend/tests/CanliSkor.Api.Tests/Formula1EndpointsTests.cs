using System.Net;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Api.Tests;

/// <summary>The clock stands at 9 October 2026, 20:20 in Istanbul: after round 1 and before round 2 of the stub's season.</summary>
public class Formula1EndpointsTests(MatchEndpointsTests.Factory factory) : IClassFixture<MatchEndpointsTests.Factory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Seasons_are_listed_newest_first()
    {
        using var json = await GetJson("/api/f1/seasons");

        Assert.Equal([2026, 2025, 1950], json.RootElement.GetProperty("seasons").EnumerateArray().Select(s => s.GetInt32()));
        Assert.False(json.RootElement.GetProperty("outdated").GetBoolean());
    }

    [Fact]
    public async Task Calendar_has_istanbul_times_status_and_winner()
    {
        using var json = await GetJson("/api/f1/seasons/2026/races");
        var races = json.RootElement.GetProperty("races").EnumerateArray().ToList();

        Assert.Equal("Australian Grand Prix", races[0].GetProperty("raceName").GetString());
        Assert.Equal("Finished", races[0].GetProperty("status").GetString());
        Assert.Equal("2026-03-08", races[0].GetProperty("date").GetString());
        Assert.Equal("2026-03-08T07:00:00+03:00", races[0].GetProperty("start").GetString());
        var winner = Assert.Single(races[0].GetProperty("winners").EnumerateArray());
        Assert.Equal("Russell", winner.GetProperty("driver").GetProperty("familyName").GetString());
        Assert.Equal("Mercedes", winner.GetProperty("team").GetString());

        Assert.Equal("Upcoming", races[1].GetProperty("status").GetString());
        Assert.Equal("Sprint", Assert.Single(races[1].GetProperty("sessions").EnumerateArray()).GetProperty("type").GetString());
        Assert.Empty(races[1].GetProperty("winners").EnumerateArray());
    }

    [Fact]
    public async Task Race_has_its_result()
    {
        using var json = await GetJson("/api/f1/seasons/2026/races/1");
        var row = Assert.Single(json.RootElement.GetProperty("results").EnumerateArray());

        Assert.Equal(1, row.GetProperty("position").GetInt32());
        Assert.Equal("Classified", row.GetProperty("outcome").GetString());
        Assert.Equal("RUS", row.GetProperty("driver").GetProperty("abbreviation").GetString());
        Assert.Equal(25, row.GetProperty("points").GetDecimal());
        Assert.Equal("1:23:06.801", row.GetProperty("time").GetString());
    }

    [Fact]
    public async Task Standings_are_served_for_drivers_and_constructors()
    {
        using var drivers = await GetJson("/api/f1/seasons/2026/standings/drivers");
        var driver = Assert.Single(drivers.RootElement.GetProperty("rows").EnumerateArray());
        Assert.Equal("Mercedes", Assert.Single(driver.GetProperty("teams").EnumerateArray()).GetString());

        using var constructors = await GetJson("/api/f1/seasons/2026/standings/constructors");
        Assert.Equal("Mercedes", Assert.Single(constructors.RootElement.GetProperty("rows").EnumerateArray()).GetProperty("team").GetString());
    }

    [Fact]
    public async Task Pictures_are_served_by_id()
    {
        using var json = await GetJson("/api/f1/seasons/2026/pictures/drivers");
        var images = json.RootElement.GetProperty("pictures").GetProperty("russell").EnumerateArray().Select(i => i.GetProperty("url").GetString()!).ToList();
        Assert.Equal(2, images.Count);
        Assert.EndsWith("/2026/mercedes/georus01/2026mercedesgeorus01right.webp", images[0]);
        Assert.Equal("https://pictures.test/russell.jpg", images[1]);
    }

    [Fact]
    public async Task Profiles_have_the_career_and_the_credit_of_the_picture()
    {
        using var driver = await GetJson("/api/f1/drivers/russell");
        Assert.Equal("Russell", driver.RootElement.GetProperty("driver").GetProperty("familyName").GetString());
        Assert.Equal("GB", driver.RootElement.GetProperty("countryCode").GetString());
        Assert.Equal("https://pictures.test/about", driver.RootElement.GetProperty("pictures")[1].GetProperty("pageUrl").GetString());
        var career = driver.RootElement.GetProperty("career");
        Assert.Equal(12, career.GetProperty("totals").GetProperty("fastestLaps").GetInt32());
        Assert.Equal(2025, Assert.Single(career.GetProperty("seasons").EnumerateArray()).GetProperty("year").GetInt32());

        using var team = await GetJson("/api/f1/constructors/mercedes");
        Assert.Equal("Mercedes", team.RootElement.GetProperty("team").GetString());
        Assert.Equal(JsonValueKind.Null, team.RootElement.GetProperty("career").ValueKind);
        Assert.False(team.RootElement.GetProperty("careerMissing").GetBoolean());
    }

    [Theory]
    [InlineData("/api/f1/seasons/1949/races")]
    [InlineData("/api/f1/seasons/2099/standings/drivers")]
    [InlineData("/api/f1/seasons/2026/races/99")]
    [InlineData("/api/f1/seasons/2026/races/1/sprint")]
    [InlineData("/api/f1/seasons/abc/races")]
    [InlineData("/api/f1/seasons/1949/pictures/drivers")]
    [InlineData("/api/f1/drivers/nobody")]
    [InlineData("/api/f1/constructors/No%20Id")]
    public async Task What_does_not_exist_is_404(string url) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url)).StatusCode);

    [Theory]
    [InlineData("/api/f1/seasons/2025/races")]
    [InlineData("/api/f1/seasons/2025/standings/drivers")]
    [InlineData("/api/f1/seasons/2025/races/1")]
    public async Task A_failing_source_is_503_and_football_carries_on(string url)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/matches")).StatusCode);
    }

    private async Task<JsonDocument> GetJson(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
}

/// <summary>A season of two races. Everything about 2025 fails.</summary>
internal sealed class StubFormula1DataProvider : IFormula1DataProvider
{
    private static readonly F1Driver Russell = new("russell", "George", "Russell", "RUS", Article: "George Russell");
    private static readonly F1Constructor Mercedes = new("mercedes", "Mercedes");

    public Task<IReadOnlyList<int>> GetSeasonsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<int>>([1950, 2025, 2026]);

    public Task<IReadOnlyList<F1Race>> GetRacesAsync(int season, CancellationToken cancellationToken = default) => Answer(
        season,
        new F1Race(season, 1, "Australian Grand Prix", "Albert Park", "Melbourne", "Australia",
            new DateOnly(2026, 3, 8), new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero), []),
        new F1Race(season, 2, "Singapore Grand Prix", "Marina Bay", null, "Singapore",
            new DateOnly(2026, 10, 11), new DateTimeOffset(2026, 10, 11, 12, 0, 0, TimeSpan.Zero),
            [new F1Session(F1SessionType.Sprint, new DateOnly(2026, 10, 10), new DateTimeOffset(2026, 10, 10, 9, 0, 0, TimeSpan.Zero))]));

    public Task<IReadOnlyList<F1Winner>> GetWinnersAsync(int season, CancellationToken cancellationToken = default) =>
        Answer(season, new F1Winner(1, Russell, Mercedes));

    public Task<IReadOnlyList<F1Result>> GetRaceResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
        Answer(season, new F1Result(1, F1Outcome.Classified, Russell, Mercedes, "63", 1, 58, 0, 25, "1:23:06.801", null, FastestLap: false));

    public Task<IReadOnlyList<F1Result>> GetSprintResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
        GetRaceResultsAsync(season, round, cancellationToken);

    public Task<IReadOnlyList<F1DriverStanding>> GetDriverStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        Answer(season, new F1DriverStanding(1, Russell, [Mercedes], 25, 1));

    public Task<IReadOnlyList<F1ConstructorStanding>> GetConstructorStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        Answer(season, new F1ConstructorStanding(1, Mercedes, 43, 1));

    public Task<IReadOnlyList<F1Driver>> GetDriverAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<F1Driver>>(id == Russell.Id ? [Russell] : []);

    public Task<IReadOnlyList<F1Constructor>> GetConstructorAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<F1Constructor>>(id == Mercedes.Id ? [Mercedes] : []);

    private static Task<IReadOnlyList<T>> Answer<T>(int season, params T[] answer) => season == 2025
        ? Task.FromException<IReadOnlyList<T>>(new Formula1DataProviderException("down"))
        : Task.FromResult<IReadOnlyList<T>>(answer);
}

/// <summary>One career for every driver, and a photo.</summary>
internal sealed class StubFormula1Extras : IFormula1CareerProvider, IFormula1PictureProvider, IFormula1Careers
{
    public Task<IFormula1Careers> GetCareersAsync(CancellationToken cancellationToken = default) => Task.FromResult<IFormula1Careers>(this);

    public F1Career? Of(F1Driver driver) => new(
        "George Russell", "GB", new DateOnly(1998, 2, 15), null, new F1CareerTotals(0, 150, 9, 30, 9, 12, 1000, 1, 2, 1, 0, null), [],
        [new F1CareerSeason(2025, 4, false, ["Mercedes"], 24, 2, 9, 2, 2, 319)]);

    public F1Career? Of(F1Constructor constructor) => null;

    public Task<IReadOnlyDictionary<string, F1Image>> GetPhotosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, F1Image>>(
            articles.ToDictionary(a => a, _ => new F1Image("https://pictures.test/russell.jpg", PageUrl: "https://pictures.test/about")));

    public Task<IReadOnlyDictionary<string, F1Image>> GetLogosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default) =>
        GetPhotosAsync(articles, cancellationToken);
}
