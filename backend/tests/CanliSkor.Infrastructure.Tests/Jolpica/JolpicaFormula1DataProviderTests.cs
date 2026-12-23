using System.Net;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Jolpica;
using CanliSkor.Infrastructure.Tests.Espn;

namespace CanliSkor.Infrastructure.Tests.Jolpica;

/// <summary>Against real answers of the API, saved and shortened (data: Jolpica-F1, CC BY-NC-SA 4.0).</summary>
public class JolpicaFormula1DataProviderTests
{
    private readonly Api _api = new();
    private readonly JolpicaFormula1DataProvider _provider;

    public JolpicaFormula1DataProviderTests() => _provider = new JolpicaFormula1DataProvider(_api);

    [Fact]
    public async Task Races_have_their_circuit_and_the_weekend_in_order()
    {
        _api.Answers["2026/races.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-races-2026.json");

        var races = await _provider.GetRacesAsync(2026);

        Assert.Equal([1, 2], races.Select(r => r.Round));
        var australia = races[0];
        Assert.Equal(("Australian Grand Prix", "Albert Park Grand Prix Circuit", "Melbourne", "Australia"),
            (australia.Name, australia.Circuit, australia.Locality, australia.Country));
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero), australia.StartUtc);
        Assert.Equal(
            [F1SessionType.Practice1, F1SessionType.Practice2, F1SessionType.Practice3, F1SessionType.Qualifying],
            australia.Sessions.Select(s => s.Type));
        Assert.Null(australia.Sprint);

        Assert.Equal(
            [F1SessionType.Practice1, F1SessionType.SprintQualifying, F1SessionType.Sprint, F1SessionType.Qualifying],
            races[1].Sessions.Select(s => s.Type));
        Assert.Equal(new DateTimeOffset(2026, 3, 14, 3, 0, 0, TimeSpan.Zero), races[1].Sprint!.StartUtc);
    }

    [Fact]
    public async Task Old_races_have_a_day_but_no_time_and_no_sessions()
    {
        _api.Answers["1950/races.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-races-1950.json");

        var race = Assert.Single(await _provider.GetRacesAsync(1950));

        Assert.Equal(new DateOnly(1950, 5, 13), race.Date);
        Assert.Null(race.StartUtc);
        Assert.Empty(race.Sessions);
    }

    [Fact]
    public async Task Results_tell_finishers_lapped_retired_and_absent_drivers_apart()
    {
        _api.Answers["2026/1/results.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-results-2026-1.json");

        var results = (await _provider.GetRaceResultsAsync(2026, 1)).ToDictionary(r => r.Driver.FamilyName);

        var winner = results["Russell"];
        Assert.Equal((1, F1Outcome.Classified, 25m, "1:23:06.801", 0, 1), (winner.Position, winner.Outcome, winner.Points, winner.Time, winner.LapsBehind, winner.Grid));
        Assert.Equal("Mercedes", winner.Constructor!.Name);
        Assert.Equal("+2.974", results["Antonelli"].Time);
        Assert.Equal("Verstappen", Assert.Single(results.Values, r => r.FastestLap).Driver.FamilyName);
        Assert.Equal((F1Outcome.Classified, 1), (results["Bearman"].Outcome, results["Bearman"].LapsBehind));
        Assert.Equal((F1Outcome.Retired, null), (results["Bottas"].Outcome, results["Bottas"].Reason));
        Assert.Equal(F1Outcome.DidNotStart, results["Piastri"].Outcome);
    }

    /// <summary>In 1956 Fangio's car failed and he took over Musso's: he is in the list twice, once as a winner.</summary>
    [Fact]
    public async Task A_shared_car_gives_two_winners_and_a_driver_twice()
    {
        _api.Answers["1956/1/results.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-results-1956-1.json");

        var results = await _provider.GetRaceResultsAsync(1956, 1);

        Assert.Equal(["Fangio", "Musso"], results.Where(r => r.Position == 1).Select(r => r.Driver.FamilyName));
        var retired = results[^1];
        Assert.Equal(("Fangio", F1Outcome.Retired, "Fuel pump"), (retired.Driver.FamilyName, retired.Outcome, retired.Reason));
    }

    [Fact]
    public async Task Sprints_and_winners_are_read_from_lists_of_their_own()
    {
        _api.Answers["2026/2/sprint.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-sprint-2026-2.json");
        _api.Answers["1951/results/1.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-winners-1951.json");

        Assert.Equal((3, 8m), (await _provider.GetSprintResultsAsync(2026, 2) is var sprint ? sprint.Count : 0, sprint[0].Points));
        Assert.Equal(
            ["3 Farina", "4 Fangio", "4 Fagioli", "5 González"],
            (await _provider.GetWinnersAsync(1951)).Select(w => $"{w.Round} {w.Driver.FamilyName}"));
    }

    [Fact]
    public async Task Standings_keep_drivers_without_a_place()
    {
        _api.Answers["1956/driverstandings.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-driverstandings-1956.json");
        _api.Answers["2026/constructorstandings.json?limit=100&offset=0"] = FixtureLoader.ReadJson("jolpica-constructorstandings-2026.json");

        var drivers = await _provider.GetDriverStandingsAsync(1956);
        Assert.Equal([1, 2, 3, null], drivers.Select(d => d.Rank));
        Assert.Equal(("Fangio", 30m), (drivers[0].Driver.FamilyName, drivers[0].Points));
        Assert.Equal(2, drivers[3].Constructors.Count);

        var constructors = await _provider.GetConstructorStandingsAsync(2026);
        Assert.Equal((1, "Mercedes", 736m, 13), (constructors[0].Rank, constructors[0].Constructor.Name, constructors[0].Points, constructors[0].Wins));
    }

    /// <summary>1952 and 1953 have more than the 100 drivers the API gives at a time.</summary>
    [Fact]
    public async Task Long_lists_are_read_to_the_end()
    {
        static string Page(string id) => """
            {"MRData":{"total":"103","StandingsTable":{"StandingsLists":[{"DriverStandings":[
              {"points":"0.14","wins":"0","Driver":{"driverId":"ID","familyName":"ID"},"Constructors":[]}]}]}}}
            """.Replace("ID", id);
        _api.Answers["1952/driverstandings.json?limit=100&offset=0"] = Page("first");
        _api.Answers["1952/driverstandings.json?limit=100&offset=100"] = Page("last");

        var drivers = await _provider.GetDriverStandingsAsync(1952);

        Assert.Equal(["first", "last"], drivers.Select(d => d.Driver.Id));
        Assert.Equal(0.14m, drivers[0].Points);
    }

    [Fact]
    public async Task What_the_source_does_not_have_is_an_empty_list()
    {
        _api.Answers["2027/races.json?limit=100&offset=0"] = """{"MRData":{"total":"0","RaceTable":{"season":"2027","Races":[]}}}""";
        _api.Answers["1957/constructorstandings.json?limit=100&offset=0"] = """{"MRData":{"total":"0","StandingsTable":{"round":null,"StandingsLists":[]}}}""";

        Assert.Empty(await _provider.GetRacesAsync(2027));
        Assert.Empty(await _provider.GetConstructorStandingsAsync(1957));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"detail":"Request was throttled."}""")]
    [InlineData(HttpStatusCode.OK, "<html>not json</html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"MRData":{"total":"0"}}""")]
    public async Task Every_failure_is_a_provider_exception(HttpStatusCode status, string body)
    {
        _api.Status = status;
        _api.Answers["seasons.json?limit=100&offset=0"] = body;

        await Assert.ThrowsAsync<Formula1DataProviderException>(() => _provider.GetSeasonsAsync());
    }

    [Fact]
    public async Task Drivers_and_constructors_have_their_birthday_and_article()
    {
        _api.Answers["drivers/raikkonen.json?limit=100&offset=0"] = """
            {"MRData":{"total":"1","DriverTable":{"Drivers":[{"driverId":"raikkonen","code":"RAI","url":"http://en.wikipedia.org/wiki/Kimi_R%C3%A4ikk%C3%B6nen","givenName":"Kimi","familyName":"Räikkönen","dateOfBirth":"1979-10-17"}]}}}
            """;
        _api.Answers["constructors/x.json?limit=100&offset=0"] = """
            {"MRData":{"total":"1","ConstructorTable":{"Constructors":[{"constructorId":"x","url":"http://en.wikipedia.org/wiki/Some_race#Who_was_X","name":"X"}]}}}
            """;
        _api.Answers["drivers/nobody.json?limit=100&offset=0"] = """{"MRData":{"total":"0","DriverTable":{"Drivers":[]}}}""";

        var driver = Assert.Single(await _provider.GetDriverAsync("raikkonen"));
        Assert.Equal((new DateOnly(1979, 10, 17), "Kimi Räikkönen"), (driver.Born, driver.Article));
        // A part of an article is about something else.
        Assert.Null(Assert.Single(await _provider.GetConstructorAsync("x")).Article);
        Assert.Empty(await _provider.GetDriverAsync("nobody"));
    }

    private sealed class Api : HttpMessageHandler, IHttpClientFactory
    {
        public Dictionary<string, string> Answers { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://f1.test/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Answers[request.RequestUri!.PathAndQuery[1..]]) });
    }
}
