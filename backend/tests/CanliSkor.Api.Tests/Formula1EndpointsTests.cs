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

    [Theory]
    [InlineData("/api/f1/seasons/1949/races")]
    [InlineData("/api/f1/seasons/2099/standings/drivers")]
    [InlineData("/api/f1/seasons/2026/races/99")]
    [InlineData("/api/f1/seasons/2026/races/1/sprint")]
    [InlineData("/api/f1/seasons/abc/races")]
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
    private static readonly F1Driver Russell = new("russell", "George", "Russell", "RUS");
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

    private static Task<IReadOnlyList<T>> Answer<T>(int season, params T[] answer) => season == 2025
        ? Task.FromException<IReadOnlyList<T>>(new Formula1DataProviderException("down"))
        : Task.FromResult<IReadOnlyList<T>>(answer);
}
