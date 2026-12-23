using System.Globalization;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Formula1Com;

/// <summary>
/// Formula 1's own pictures of the current season: every driver in the team's race suit, and the teams' logos, all
/// without a background. Their addresses follow from the names, so nothing has to be asked for. One that doesn't exist
/// fails in the browser, which goes on to the next picture.
/// </summary>
internal sealed class Formula1ComPictures : IFormula1OfficialPictures
{
    private const string Host = "https://media.formula1.com/image/upload/";

    /// <summary>Teams whose name there isn't just the id without the underscore.</summary>
    private static readonly Dictionary<string, string> TeamNames = new(StringComparer.Ordinal)
    {
        ["haas"] = "haasf1team",
        ["rb"] = "racingbulls",
        ["red_bull"] = "redbullracing",
    };

    /// <summary>Teams whose logo in colour can be seen on a dark page. The others' are too dark, so they get the white one.</summary>
    private static readonly HashSet<string> Colourful = ["alpine", "ferrari", "haas", "mclaren", "red_bull", "williams"];

    public F1Image Portrait(int season, F1Driver driver, F1Constructor team)
    {
        // "Lewis Hamilton" is "lewham01".
        var code = Start(driver.GivenName) + Start(driver.FamilyName) + "01";
        var name = TeamName(team);
        return new F1Image(string.Create(
            CultureInfo.InvariantCulture, $"{Host}c_lfill,w_440/q_auto/common/f1/{season}/{name}/{code}/{season}{name}{code}right.webp"));
    }

    public F1Image Logo(int season, F1Constructor team)
    {
        var name = TeamName(team);
        string Url(string variant) => string.Create(
            CultureInfo.InvariantCulture, $"{Host}c_fit,h_192/q_auto/common/f1/{season}/{name}/{season}{name}{variant}.webp");
        return new F1Image(Url("logo"), Colourful.Contains(team.Id) ? null : Url("logowhite"));
    }

    private static string TeamName(F1Constructor team) => TeamNames.GetValueOrDefault(team.Id) ?? team.Id.Replace("_", "", StringComparison.Ordinal);

    private static string Start(string name) => PlainText.Of(name) is { Length: > 3 } plain ? plain[..3] : PlainText.Of(name);
}
