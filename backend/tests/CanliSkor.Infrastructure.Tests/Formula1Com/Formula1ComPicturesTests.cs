using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Formula1Com;

namespace CanliSkor.Infrastructure.Tests.Formula1Com;

/// <summary>The endings of real addresses on formula1.com.</summary>
public class Formula1ComPicturesTests
{
    private readonly Formula1ComPictures _pictures = new();

    [Theory]
    [InlineData("Lewis", "Hamilton", "ferrari", "/2026/ferrari/lewham01/2026ferrarilewham01right.webp")]
    [InlineData("Andrea Kimi", "Antonelli", "mercedes", "/2026/mercedes/andant01/2026mercedesandant01right.webp")]
    [InlineData("Nico", "Hülkenberg", "audi", "/2026/audi/nichul01/2026audinichul01right.webp")]
    [InlineData("Sergio", "Pérez", "cadillac", "/2026/cadillac/serper01/2026cadillacserper01right.webp")]
    [InlineData("Max", "Verstappen", "red_bull", "/2026/redbullracing/maxver01/2026redbullracingmaxver01right.webp")]
    [InlineData("Liam", "Lawson", "rb", "/2026/racingbulls/lialaw01/2026racingbullslialaw01right.webp")]
    [InlineData("Lance", "Stroll", "aston_martin", "/2026/astonmartin/lanstr01/2026astonmartinlanstr01right.webp")]
    public void Portraits_go_by_season_team_and_name(string given, string family, string team, string expected) =>
        Assert.EndsWith(expected, _pictures.Portrait(2026, new F1Driver("id", given, family, null), new F1Constructor(team, team)).Url);

    [Fact]
    public void Dark_logos_have_a_white_one_for_dark_pages()
    {
        var mercedes = _pictures.Logo(2026, new F1Constructor("mercedes", "Mercedes"));
        Assert.EndsWith("/2026mercedeslogo.webp", mercedes.Url);
        Assert.EndsWith("/2026mercedeslogowhite.webp", mercedes.DarkUrl);

        Assert.Null(_pictures.Logo(2026, new F1Constructor("ferrari", "Ferrari")).DarkUrl);
    }
}
