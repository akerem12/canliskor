using CanliSkor.Core;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Infrastructure.Tests.Jolpica;

/// <summary>
/// The check against the real API: skipped unless F1_LIVE_TESTS is 1 (see "Formula 1" in the README). Goes through the
/// app's own registration, so the client, the pace and the pause are the real ones.
/// </summary>
public class JolpicaLiveTests
{
    [LiveFact]
    public async Task Real_api_delivers_schedule_results_standings_and_history()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Football:Leagues:0"] = "tur.1" })
            .Build();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddCore(configuration)
            .AddInfrastructure(configuration, isProduction: false)
            .BuildServiceProvider();
        var f1 = services.GetRequiredService<IFormula1DataProvider>();

        var seasons = await f1.GetSeasonsAsync();
        Assert.Equal(1950, seasons[0]);
        Assert.True(seasons[^1] >= 2026);

        var races = await f1.GetRacesAsync(seasons[^1]);
        Assert.InRange(races.Count, 10, 30);
        Assert.All(races, r => Assert.NotNull(r.StartUtc));

        // Finished seasons, whose facts no longer change.
        var results = await f1.GetRaceResultsAsync(2023, 1);
        Assert.Equal((20, "Verstappen"), (results.Count, results[0].Driver.FamilyName));
        Assert.Equal(8m, (await f1.GetSprintResultsAsync(2023, 4))[0].Points);
        Assert.Equal(22, (await f1.GetWinnersAsync(2023)).Count);

        var champion = (await f1.GetDriverStandingsAsync(2023))[0];
        Assert.Equal((1, "Verstappen", 575m, 19), (champion.Rank, champion.Driver.FamilyName, champion.Points, champion.Wins));
        Assert.Equal((1, "Red Bull", 860m), (await f1.GetConstructorStandingsAsync(2023))[0] is var team ? (team.Rank, team.Constructor.Name, team.Points) : default);

        // Two pages, and no constructors' championship yet.
        Assert.True((await f1.GetDriverStandingsAsync(1952)).Count > 100);
        Assert.Empty(await f1.GetConstructorStandingsAsync(1957));
        Assert.Equal(F1Outcome.Classified, (await f1.GetRaceResultsAsync(1950, 1))[0].Outcome);
    }

    [LiveFact]
    public async Task Real_sources_deliver_careers_and_pictures()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Football:Leagues:0"] = "tur.1" })
            .Build();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddCore(configuration)
            .AddInfrastructure(configuration, isProduction: false)
            .BuildServiceProvider();
        var f1 = services.GetRequiredService<IFormula1DataProvider>();
        var careers = services.GetRequiredService<IFormula1CareerProvider>();
        var pictures = services.GetRequiredService<IFormula1PictureProvider>();

        var all = await careers.GetCareersAsync();
        // Not fetched again while there is no new release.
        Assert.Same(all, await careers.GetCareersAsync());

        // Careers that are over.
        var schumacher = Assert.Single(await f1.GetDriverAsync("michael_schumacher"));
        var totals = all.Of(schumacher)!.Totals;
        Assert.Equal((7, 91, 155, 68, 77), (totals.Titles, totals.Wins, totals.Podiums, totals.Poles, totals.FastestLaps));
        var brawn = all.Of(Assert.Single(await f1.GetConstructorAsync("brawn")))!;
        Assert.Equal((1, 8, 2009), (brawn.Totals.Titles, brawn.Totals.Wins, Assert.Single(brawn.TitleYears)));

        // Everybody in a season's standings is known to the statistics, and nearly everybody has a photo.
        var drivers = (await f1.GetDriverStandingsAsync(2023)).Select(r => r.Driver).ToList();
        Assert.All(drivers, d => Assert.NotNull(all.Of(d)));
        Assert.True((await pictures.GetPhotosAsync([.. drivers.Select(d => d.Article!)])).Count >= drivers.Count - 2);
        var teams = (await f1.GetConstructorStandingsAsync(2023)).Select(r => r.Constructor).ToList();
        Assert.All(teams, c => Assert.NotNull(all.Of(c)));
        Assert.NotEmpty(await pictures.GetLogosAsync([.. teams.Select(c => c.Article!)]));
    }

    private sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("F1_LIVE_TESTS") != "1")
            {
                Skip = "Asks the real API. Set F1_LIVE_TESTS=1 to run it.";
            }
        }
    }
}
