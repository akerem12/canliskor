using System.Globalization;
using System.Text;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.F1Db;

/// <summary>F1DB's tables as careers, found by Jolpica's drivers and constructors.</summary>
internal sealed class F1DbCareers : IFormula1Careers
{
    /// <summary>
    /// Constructors whose id or name doesn't lead to the right one. Two where F1DB counts a renamed team apart and
    /// Jolpica doesn't; the last is the present name.
    /// </summary>
    private static readonly Dictionary<string, string[]> OtherIds = new(StringComparer.Ordinal)
    {
        ["ats"] = ["ats-wheels"],
        ["derrington"] = ["derrington-francis"],
        ["lambo"] = ["modena"],
        ["lotus_racing"] = ["lotus-racing"],
        ["mf1"] = ["midland"],
        ["rb"] = ["rb", "racing-bulls"],
        ["sauber"] = ["sauber", "kick-sauber"],
        ["simca"] = ["simca-gordini"],
        ["spyker_mf1"] = ["spyker"],
        ["team_lotus"] = ["lotus"],
    };

    private readonly List<(F1Career Career, string[] Names, string[] FamilyWords)> _drivers;
    private readonly Dictionary<string, F1Career> _constructors;
    private readonly Dictionary<string, string> _constructorIds;

    public F1DbCareers(
        IReadOnlyList<F1DbCountry> countries,
        IReadOnlyList<F1DbDriver> drivers,
        IReadOnlyList<F1DbSeason> driverSeasons,
        IReadOnlyList<F1DbStanding> driverStandings,
        IReadOnlyList<F1DbEntry> entries,
        IReadOnlyList<F1DbConstructor> constructors,
        IReadOnlyList<F1DbSeason> constructorSeasons,
        IReadOnlyList<F1DbStanding> constructorStandings)
    {
        var countryCodes = countries.ToDictionary(c => c.Id, c => c.Alpha2Code);
        string? Country(string? id) => id is null ? null : countryCodes.GetValueOrDefault(id);

        var teamNames = constructors.ToDictionary(c => c.Id, c => c.Name);
        var teams = entries.Where(e => !e.TestDriver).ToLookup(e => (e.DriverId, e.Year), e => teamNames.GetValueOrDefault(e.ConstructorId, e.ConstructorId));
        var driverTitles = driverStandings.Where(s => s.ChampionshipWon).Select(s => (s.DriverId, s.Year)).ToHashSet();
        // Years of nothing but practice drives are left out.
        var seasonsOfDrivers = driverSeasons.Where(s => s.TotalRaceStarts > 0).ToLookup(
            s => s.DriverId, s => Season(s, driverTitles.Contains((s.DriverId, s.Year)), [.. teams[(s.DriverId!, s.Year)].Distinct()]));

        _drivers = [.. from d in drivers
                       let seasons = seasonsOfDrivers[d.Id].OrderByDescending(s => s.Year).ToList()
                       let career = new F1Career(
                           d.Name,
                           Country(d.NationalityCountryId),
                           d.DateOfBirth,
                           d.DateOfDeath,
                           new F1CareerTotals(
                               d.TotalChampionshipWins, d.TotalRaceStarts, d.TotalRaceWins, d.TotalPodiums, d.TotalPolePositions, d.TotalFastestLaps, d.TotalPoints,
                               d.TotalSprintRaceWins, d.BestChampionshipPosition, d.BestRaceResult, d.TotalGrandSlams, OneTwoFinishes: null),
                           TitleYears(seasons),
                           seasons)
                       select (career, new[] { Plain(d.Name), Plain(d.FirstName + d.LastName) }, Words($"{d.Name} {d.LastName}"))];

        // A constructor has a row for each engine in the standings.
        var constructorTitles = constructorStandings.Where(s => s.ChampionshipWon).Select(s => (s.ConstructorId, s.Year)).ToHashSet();
        var seasonsOfConstructors = constructorSeasons.ToLookup(
            s => s.ConstructorId, s => Season(s, constructorTitles.Contains((s.ConstructorId, s.Year)), []));

        _constructors = (from c in constructors
                         let seasons = seasonsOfConstructors[c.Id].OrderByDescending(s => s.Year).ToList()
                         select (c.Id, Career: new F1Career(
                             c.Name,
                             Country(c.CountryId),
                             Born: null,
                             Died: null,
                             new F1CareerTotals(
                                 c.TotalChampionshipWins, c.TotalRaceStarts, c.TotalRaceWins, c.TotalPodiums, c.TotalPolePositions, c.TotalFastestLaps, c.TotalPoints,
                                 c.TotalSprintRaceWins, c.BestChampionshipPosition, c.BestRaceResult, GrandSlams: null, c.Total1And2Finishes),
                             TitleYears(seasons),
                             seasons))).ToDictionary(c => c.Id, c => c.Career);
        _constructorIds = constructors.DistinctBy(c => Plain(c.Name)).ToDictionary(c => Plain(c.Name), c => c.Id);
    }

    public F1Career? Of(F1Driver driver)
    {
        var name = Plain(driver.GivenName + driver.FamilyName);
        var family = Words(driver.FamilyName);

        // Same day of birth and a name in common ("Nelleman" and "Nellemann", "Sainz" and "Sainz Jr."): the day alone
        // would take David Clapham for Bruce Halford.
        var sameDay = _drivers.Where(d => driver.Born is not null && d.Career.Born == driver.Born && Related(family, d.FamilyWords)).ToList();
        if (sameDay.Count == 1)
        {
            return sameDay[0].Career;
        }

        var sameName = _drivers.Where(d => d.Names.Contains(name)).ToList();
        return sameName.Count == 1 ? sameName[0].Career : null;
    }

    public F1Career? Of(F1Constructor constructor)
    {
        if (OtherIds.TryGetValue(constructor.Id, out var ids))
        {
            var parts = ids.Select(id => _constructors.GetValueOrDefault(id)).OfType<F1Career>().ToList();
            return parts.Count > 0 ? parts.Aggregate(Add) : null;
        }

        return _constructors.GetValueOrDefault(constructor.Id.Replace('_', '-'))
            ?? (_constructorIds.TryGetValue(Plain(constructor.Name), out var id) ? _constructors[id] : null)
            // Jolpica counts old teams by their engines: "lotus-climax", "de_tomaso-osca".
            ?? (constructor.Id.Split('-') is [var chassis, _] ? _constructors.GetValueOrDefault(chassis.Replace('_', '-')) : null);
    }

    private static F1CareerSeason Season(F1DbSeason s, bool champion, IReadOnlyList<string> teams) => new(
        s.Year, s.PositionNumber, champion, teams, s.TotalRaceStarts, s.TotalRaceWins, s.TotalPodiums, s.TotalPolePositions, s.TotalFastestLaps, s.TotalPoints);

    private static List<int> TitleYears(IEnumerable<F1CareerSeason> seasons) => [.. seasons.Where(s => s.Champion).Select(s => s.Year).Order()];

    private static F1Career Add(F1Career earlier, F1Career later)
    {
        var (a, b) = (earlier.Totals, later.Totals);
        List<F1CareerSeason> seasons = [.. later.Seasons.Concat(earlier.Seasons).OrderByDescending(s => s.Year)];
        return later with
        {
            Totals = new F1CareerTotals(
                a.Titles + b.Titles, a.Starts + b.Starts, a.Wins + b.Wins, a.Podiums + b.Podiums, a.Poles + b.Poles, a.FastestLaps + b.FastestLaps,
                a.Points + b.Points, a.SprintWins + b.SprintWins, Best(a.BestChampionshipPosition, b.BestChampionshipPosition), Best(a.BestResult, b.BestResult),
                GrandSlams: null, a.OneTwoFinishes + b.OneTwoFinishes),
            TitleYears = TitleYears(seasons),
            Seasons = seasons,
        };

        static int? Best(int? x, int? y) => x is null || y < x ? y : x;
    }

    private static bool Related(string[] family, string[] words) =>
        family.Any(f => words.Any(w => w.Contains(f, StringComparison.Ordinal) || f.Contains(w, StringComparison.Ordinal)));

    /// <summary>Particles ("de", "von") are left out: they are no sign of being the same person.</summary>
    private static string[] Words(string name) => [.. name.Split([' ', '-']).Select(Plain).Where(w => w.Length > 3 || (w.Length == 3 && w is not ("von" or "van" or "der" or "del")))];

    /// <summary>Lower case letters without accents, and digits.</summary>
    private static string Plain(string name)
    {
        var plain = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                plain.Append(char.ToLowerInvariant(c));
            }
            else if (c is 'ø' or 'Ø')
            {
                plain.Append('o');
            }
            else if (c is 'ß')
            {
                plain.Append("ss");
            }
            else if (char.IsLetter(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.ToLowerInvariant(c));
            }
        }

        return plain.ToString();
    }
}
