using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.F1Db;

namespace CanliSkor.Infrastructure.Tests.F1Db;

/// <summary>Against a small file in F1DB's format (its real figures: F1DB, CC BY 4.0).</summary>
public class F1DbCareerProviderTests
{
    private readonly Site _site = new();
    private readonly F1DbCareerProvider _provider;

    public F1DbCareerProviderTests() => _provider = new F1DbCareerProvider(_site);

    [Fact]
    public async Task A_driver_has_totals_titles_and_seasons()
    {
        var career = (await _provider.GetCareersAsync()).Of(new F1Driver("michael_schumacher", "Michael", "Schumacher", "MSC", new DateOnly(1969, 1, 3)))!;

        Assert.Equal((7, 91, 155, 68, 77), (career.Totals.Titles, career.Totals.Wins, career.Totals.Podiums, career.Totals.Poles, career.Totals.FastestLaps));
        Assert.Equal("DE", career.CountryCode);
        Assert.Equal([1994], career.TitleYears);
        Assert.Equal([1995, 1994], career.Seasons.Select(s => s.Year));
        // Leading the championship isn't winning it, and a test drive isn't racing for a team.
        Assert.Equal((1, false), (career.Seasons[0].Position, career.Seasons[0].Champion));
        Assert.Equal(["Benetton"], career.Seasons[1].Teams);
    }

    [Theory]
    [InlineData("Jac", "Nelleman", "1944-04-19", "Jac Nellemann")]
    [InlineData("Carlos", "Sainz", "1994-09-01", "Carlos Sainz Jr.")]
    [InlineData("Jyrki", "Järvilehto", "1966-01-31", "JJ Lehto")]
    // The birthday is wrong in one of the sources.
    [InlineData("Michael", "Schumacher", "1969-01-04", "Michael Schumacher")]
    // Born on the same day as somebody else.
    [InlineData("David", "Clapham", "1931-05-18", null)]
    [InlineData("Geoff", "Duke", "1923-03-29", null)]
    public async Task Drivers_are_found_under_other_spellings_but_never_mixed_up(string given, string family, string born, string? expected)
    {
        var driver = new F1Driver("id", given, family, null, DateOnly.Parse(born, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, (await _provider.GetCareersAsync()).Of(driver)?.Name);
    }

    [Theory]
    [InlineData("red_bull", "Red Bull", "Red Bull")]
    [InlineData("lotus-climax", "Lotus-Climax", "Lotus")]
    [InlineData("team_lotus", "Team Lotus", "Lotus")]
    [InlineData("alfa", "Alfa Romeo", "Alfa Romeo")]
    [InlineData("milano", "Milano", null)]
    public async Task Constructors_are_found_by_id_name_or_chassis(string id, string name, string? expected) =>
        Assert.Equal(expected, (await _provider.GetCareersAsync()).Of(new F1Constructor(id, name))?.Name);

    [Fact]
    public async Task A_renamed_team_is_counted_together()
    {
        var career = (await _provider.GetCareersAsync()).Of(new F1Constructor("rb", "RB F1 Team"))!;

        Assert.Equal(("Racing Bulls", 71, 1, 254m), (career.Name, career.Totals.Starts, career.Totals.Podiums, career.Totals.Points));
        Assert.Equal((5, 3), (career.Totals.BestChampionshipPosition, career.Totals.BestResult));
        Assert.Equal([2025, 2024], career.Seasons.Select(s => s.Year));
    }

    [Fact]
    public async Task The_file_is_only_read_again_when_there_is_a_new_release()
    {
        var first = await _provider.GetCareersAsync();
        Assert.Same(first, await _provider.GetCareersAsync());

        _site.Version = "\"2\"";
        Assert.NotSame(first, await _provider.GetCareersAsync());
    }

    [Fact]
    public async Task Failures_and_broken_files_are_the_providers_failure()
    {
        _site.Status = HttpStatusCode.BadGateway;
        await Assert.ThrowsAsync<Formula1DataProviderException>(() => _provider.GetCareersAsync());

        _site.Status = HttpStatusCode.OK;
        _site.File = Encoding.UTF8.GetBytes("<html>");
        await Assert.ThrowsAsync<Formula1DataProviderException>(() => _provider.GetCareersAsync());

        _site.File = Site.Zip(("f1db-countries.json", """[{"id":"italy","alpha2Code":"IT"}]"""));
        await Assert.ThrowsAsync<Formula1DataProviderException>(() => _provider.GetCareersAsync());
    }

    private sealed class Site : HttpMessageHandler, IHttpClientFactory
    {
        private const string Zeros = """
            "totalChampionshipWins":0,"totalRaceStarts":1,"totalRaceWins":0,"totalPodiums":0,"totalPoints":0,"totalPolePositions":0,"totalFastestLaps":0,"totalSprintRaceWins":0,"totalGrandSlams":0,"total1And2Finishes":0
            """;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Version { get; set; } = "\"1\"";

        public byte[] File { get; set; } = Zip(
            ("f1db-countries.json", """[{"id":"germany","alpha2Code":"DE"}]"""),
            ("f1db-drivers.json", $$"""
                [
                  {"id":"michael-schumacher","name":"Michael Schumacher","firstName":"Michael","lastName":"Schumacher","dateOfBirth":"1969-01-03","dateOfDeath":null,"nationalityCountryId":"germany",
                   "bestChampionshipPosition":1,"bestRaceResult":1,"totalChampionshipWins":7,"totalRaceStarts":306,"totalRaceWins":91,"totalPodiums":155,"totalPoints":1566,
                   "totalPolePositions":68,"totalFastestLaps":77,"totalSprintRaceWins":0,"totalGrandSlams":5},
                  {"id":"a","name":"Jac Nellemann","firstName":"Jac","lastName":"Nellemann","dateOfBirth":"1944-04-19",{{Zeros}}},
                  {"id":"b","name":"Carlos Sainz Jr.","firstName":"Carlos","lastName":"Sainz","dateOfBirth":"1994-09-01",{{Zeros}}},
                  {"id":"c","name":"JJ Lehto","firstName":"JJ","lastName":"Lehto","dateOfBirth":"1966-01-31",{{Zeros}}},
                  {"id":"d","name":"Bruce Halford","firstName":"Bruce","lastName":"Halford","dateOfBirth":"1931-05-18",{{Zeros}}}
                ]
                """),
            ("f1db-seasons-drivers.json", """
                [
                  {"year":1990,"driverId":"michael-schumacher","positionNumber":null,"totalRaceStarts":0,"totalRaceWins":0,"totalPodiums":0,"totalPoints":0,"totalPolePositions":0,"totalFastestLaps":0},
                  {"year":1994,"driverId":"michael-schumacher","positionNumber":1,"totalRaceStarts":14,"totalRaceWins":8,"totalPodiums":10,"totalPoints":92,"totalPolePositions":6,"totalFastestLaps":8},
                  {"year":1995,"driverId":"michael-schumacher","positionNumber":1,"totalRaceStarts":3,"totalRaceWins":2,"totalPodiums":2,"totalPoints":24,"totalPolePositions":0,"totalFastestLaps":2}
                ]
                """),
            ("f1db-seasons-driver-standings.json", """
                [{"year":1994,"driverId":"michael-schumacher","championshipWon":true},{"year":1995,"driverId":"michael-schumacher","championshipWon":false}]
                """),
            ("f1db-seasons-entrants-drivers.json", """
                [
                  {"year":1994,"driverId":"michael-schumacher","constructorId":"benetton","testDriver":false},
                  {"year":1994,"driverId":"michael-schumacher","constructorId":"lotus","testDriver":true}
                ]
                """),
            ("f1db-constructors.json", $$"""
                [
                  {"id":"benetton","name":"Benetton",{{Zeros}}},{"id":"red-bull","name":"Red Bull",{{Zeros}}},{"id":"lotus","name":"Lotus",{{Zeros}}},{"id":"alfa-romeo","name":"Alfa Romeo",{{Zeros}}},
                  {"id":"rb","name":"RB","bestChampionshipPosition":8,"bestRaceResult":7,"totalChampionshipWins":0,"totalRaceStarts":24,"totalRaceWins":0,"totalPodiums":0,"totalPoints":46,
                   "totalPolePositions":0,"totalFastestLaps":1,"totalSprintRaceWins":0,"total1And2Finishes":0},
                  {"id":"racing-bulls","name":"Racing Bulls","bestChampionshipPosition":5,"bestRaceResult":3,"totalChampionshipWins":0,"totalRaceStarts":47,"totalRaceWins":0,"totalPodiums":1,"totalPoints":208,
                   "totalPolePositions":0,"totalFastestLaps":1,"totalSprintRaceWins":0,"total1And2Finishes":0}
                ]
                """),
            ("f1db-seasons-constructors.json", """
                [
                  {"year":2024,"constructorId":"rb","positionNumber":8,"totalRaceStarts":24,"totalRaceWins":0,"totalPodiums":0,"totalPoints":46,"totalPolePositions":0,"totalFastestLaps":1},
                  {"year":2025,"constructorId":"racing-bulls","positionNumber":6,"totalRaceStarts":24,"totalRaceWins":0,"totalPodiums":1,"totalPoints":92,"totalPolePositions":0,"totalFastestLaps":0}
                ]
                """),
            ("f1db-seasons-constructor-standings.json", """[{"year":2024,"constructorId":"rb","championshipWon":false}]"""));

        public static byte[] Zip(params (string Name, string Text)[] files)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var (name, text) in files)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
            }

            return stream.ToArray();
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(F1DbCareerProvider.Url, request.RequestUri!.ToString());
            var known = request.Headers.IfNoneMatch.Any(v => v.Tag == Version);
            var response = new HttpResponseMessage(known ? HttpStatusCode.NotModified : Status) { Content = new ByteArrayContent(known ? [] : File) };
            response.Headers.ETag = new EntityTagHeaderValue(Version);
            return Task.FromResult(response);
        }
    }
}
