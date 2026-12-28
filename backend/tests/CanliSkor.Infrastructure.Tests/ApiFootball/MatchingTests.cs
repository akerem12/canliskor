using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.ApiFootball;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

/// <summary>When two sources mean the same match and the same person, and when it is better to say nothing. All players are made up.</summary>
public class MatchingTests
{
    private static readonly DateTimeOffset Kickoff = RatingsApp.Kickoff;
    private static readonly ApiTeam Trabzon = new(998, "Trabzonspor");
    private static readonly ApiTeam Konya = new(607, "Konyaspor");

    private readonly FixtureMatcher _fixtures = new();
    private readonly PlayerMatcher _players = new(new FakeTimeProvider(Kickoff));

    // Clubs and people by name

    [Theory]
    [InlineData("Caykur Rizespor", "Rizespor", true)]
    [InlineData("Kasimpasa", "Kasımpaşa", true)]
    [InlineData("Istanbul Basaksehir", "Başakşehir", true)]
    [InlineData("Istanbul Basaksehir", "İstanbulspor", false)]
    [InlineData("Çorum FK", "Corum Belediyespor", true)]
    [InlineData("Amed SFK", "Amedspor", true)]
    [InlineData("Erzurum BB", "Erzurumspor FK", true)]
    [InlineData("Genclerbirligi", "Gençlerbirliği S.K.", true)]
    [InlineData("Konyaspor", "Kocaelispor", false)]
    [InlineData("Brighton & Hove Albion", "Brighton", true)]
    [InlineData("AFC Bournemouth", "Bournemouth", true)]
    [InlineData("Manchester United", "Manchester City", false)]
    [InlineData("Manchester United", "Newcastle United", false)]
    [InlineData("", "Konyaspor", false)]
    public void Clubs(string ours, string theirs, bool same)
    {
        Assert.Equal(same, NameWords.SameClub(ours, theirs));
        Assert.Equal(same, NameWords.SameClub(theirs, ours));
    }

    [Theory]
    [InlineData("Işık Çağlayan", "I. Caglayan", true)]
    [InlineData("İsmail Güngör Şen", "Ismail Sen", true)]
    [InlineData("IŞIK ÇAĞLAYAN", "ışık çağlayan", true)]
    [InlineData("Gökhan Öztürk", "Gokhan Ozturk", true)]
    [InlineData("Gökhan Öztürk", "Gürkan Öztürk", false)]
    [InlineData("Gökhan Öztürk", "M. Öztürk", false)]
    [InlineData("João Exemplo Júnior", "Joao Exemplo Jr.", true)]
    [InlineData("N'Dri Exemple", "N. Exemple", true)]
    [InlineData("N'Dri Exemple", "NDri Exemple", true)]
    [InlineData("Ji-Ho Beispiel", "Beispiel Ji Ho", true)]
    [InlineData("Łukasz Przykład", "L. Przyklad", true)]
    [InlineData("Đorđe Primer", "D. Primer", true)]
    [InlineData("Exemplo", "João Exemplo", true)]
    [InlineData("J. E.", "João Exemplo", false)]
    [InlineData("Ali Can", "Ali Örnek", false)]
    [InlineData("...", "João Exemplo", false)]
    [InlineData("", "", false)]
    public void People(string ours, string theirs, bool same)
    {
        Assert.Equal(same, NameWords.SamePerson(ours, theirs));
        Assert.Equal(same, NameWords.SamePerson(theirs, ours));
    }

    // Matches

    [Fact]
    public void A_match_is_found_by_league_season_teams_and_time_together()
    {
        var fixture = Fixture();
        Assert.Equal(fixture, new FixtureMatcher().Find(RatingsApp.Match(), [Fixture(2, home: Konya, away: Trabzon), fixture]));

        Assert.Null(Find(fixture with { LeagueId = 204 }));
        Assert.Null(Find(fixture with { Season = 2025 }));
        Assert.Null(Find(fixture with { Home = Konya, Away = Trabzon }));
        Assert.Null(Find(fixture with { Away = new ApiTeam(1, "Kocaelispor") }));
        // A name that fits doesn't help a team whose id is another one.
        Assert.Null(Find(fixture with { Home = new ApiTeam(1, "Trabzonspor") }));
        // Another league of ours with the same teams.
        Assert.Null(new FixtureMatcher().Find(RatingsApp.Match(league: "eng.1"), [fixture]));
        Assert.Null(new FixtureMatcher().Find(RatingsApp.Match(league: "esp.1"), [fixture]));

        static ApiFixture? Find(ApiFixture fixture) => new FixtureMatcher().Find(RatingsApp.Match(), [fixture]);
    }

    [Fact]
    public void Two_that_fit_are_none()
    {
        Assert.Null(_fixtures.Find(RatingsApp.Match(), [Fixture(1), Fixture(2)]));
    }

    [Theory]
    [InlineData("2026-08-14T18:00:00Z", 2026)]
    [InlineData("2027-01-15T17:00:00Z", 2026)]
    [InlineData("2027-05-23T17:00:00Z", 2026)]
    public void A_season_keeps_the_year_it_began_in(string kickoff, int season)
    {
        var at = DateTimeOffset.Parse(kickoff, System.Globalization.CultureInfo.InvariantCulture);

        Assert.NotNull(_fixtures.Find(RatingsApp.Match(kickoff: at), [Fixture() with { KickoffUtc = at, Season = season }]));
    }

    [Theory]
    [InlineData("PST")]
    [InlineData("CANC")]
    [InlineData("ABD")]
    [InlineData("AWD")]
    [InlineData("WO")]
    [InlineData(null)]
    public void One_that_was_called_off_there_is_not_ours(string? status) =>
        Assert.Null(_fixtures.Find(RatingsApp.Match(), [Fixture() with { Status = status }]));

    /// <summary>The day's list may be from the morning, or the match over.</summary>
    [Theory]
    [InlineData("NS")]
    [InlineData("HT")]
    [InlineData("FT")]
    [InlineData("PEN")]
    public void Whether_it_has_begun_there_does_not_matter(string status) =>
        Assert.NotNull(_fixtures.Find(RatingsApp.Match(), [Fixture() with { Status = status }]));

    [Fact]
    public void A_postponed_match_is_found_again_once_both_know_the_new_date()
    {
        var later = Kickoff.AddDays(38);

        Assert.Null(_fixtures.Find(RatingsApp.Match(kickoff: later), [Fixture()]));
        Assert.Null(_fixtures.Find(RatingsApp.Match(), [Fixture() with { KickoffUtc = later }]));
        Assert.NotNull(_fixtures.Find(RatingsApp.Match(kickoff: later), [Fixture() with { KickoffUtc = later }]));
        // Held up by an hour of rain, which only one of them wrote down.
        Assert.NotNull(_fixtures.Find(RatingsApp.Match(), [Fixture() with { KickoffUtc = Kickoff.AddHours(1) }]));
    }

    [Fact]
    public void A_team_once_told_by_its_name_keeps_its_id()
    {
        Assert.NotNull(_fixtures.Find(RatingsApp.Match(), [Fixture()]));

        // The same name with another id, and the same id for another team of ours.
        Assert.Null(_fixtures.Find(RatingsApp.Match(), [Fixture() with { Away = Konya with { Id = 1 } }]));
        Assert.Null(_fixtures.Find(RatingsApp.Match(away: new Team("555", "Konyaspor B", "Konya B", null)), [Fixture()]));
        // With the id known, the name may change, to a sponsor's for instance.
        Assert.NotNull(_fixtures.Find(RatingsApp.Match(), [Fixture() with { Away = Konya with { Name = "Sponsor FK" } }]));
    }

    // Players

    [Fact]
    public void A_rating_needs_team_number_and_name()
    {
        var ratings = Match(
            [P(11, "I. Caglayan", 1, 6.5m), P(12, "Gokhan Ozturk", 10, 7.2m), P(13, "U. Sahin", 17, null)],
            [P(21, "Joao Exemplo", 1, 5.9m), P(22, "A. Ornek", 10, 8.0m)]);

        Assert.Equal(new Dictionary<string, decimal> { ["h1"] = 6.5m, ["h2"] = 7.2m, ["a1"] = 5.9m, ["a2"] = 8.0m }, ratings.ToDictionary(player => player.Key, player => player.Value.Rating!.Value));
    }

    [Fact]
    public void In_doubt_there_is_no_rating()
    {
        var ratings = Match(
            [
                P(11, "I. Caglayan", 1, 6.5m),
                // The right name with a number nobody wears, with none, and the right number with a stranger's name.
                P(12, "Gokhan Ozturk", 99, 7.2m),
                P(13, "U. Sahin", null, 7.0m),
            ],
            [P(21, "Joao Exemplo", 1, 5.9m), P(22, "Somebody Else", 10, 8.0m), P(23, "Ali Örnek", 11, 6.6m)]);

        // Two of six fit: too few for the line-ups to be of the same match.
        Assert.Empty(ratings);

        ratings = Match(
            [P(11, "I. Caglayan", 1, 6.5m), P(12, "Gokhan Ozturk", 10, 7.2m), P(13, "U. Sahin", null, 7.0m)],
            [P(21, "Joao Exemplo", 1, 5.9m), P(22, "Somebody Else", 10, 8.0m)]);

        Assert.Equal(["a1", "h1", "h2"], ratings.Keys.Order());
    }

    [Fact]
    public void Namesakes_are_told_apart_by_their_numbers_and_not_guessed()
    {
        var lineups = new MatchLineups(
            RatingsApp.Team(RatingsApp.Player("h1", "Ahmet Örnek", "5"), RatingsApp.Player("h2", "Ali Örnek", "6"), RatingsApp.Player("h3", "Umut Şahin", "7"), RatingsApp.Player("h4", "Can Şahin", "7")),
            RatingsApp.Team(RatingsApp.Player("a1", "Ahmet Örnek", "5")));

        var ratings = _players.Match(lineups, Fixture(),
        [
            // "A. Örnek" twice; two of ours wear the 7, and two of theirs the 8.
            new ApiTeamPlayers(998, [P(1, "A. Örnek", 5, 6.1m), P(2, "A. Örnek", 6, 6.2m), P(3, "U. Şahin", 7, 6.3m)]),
            new ApiTeamPlayers(607, [P(4, "A. Örnek", 5, 6.4m)]),
        ]);

        Assert.Equal(new Dictionary<string, decimal> { ["h1"] = 6.1m, ["h2"] = 6.2m, ["a1"] = 6.4m }, ratings.ToDictionary(player => player.Key, player => player.Value.Rating!.Value));

        // The same number twice on their side.
        Assert.Equal(["h2"], _players.Match(lineups, Fixture(), [new ApiTeamPlayers(998, [P(1, "A. Örnek", 5, 6.1m), P(9, "A. Örnek", 5, null), P(2, "A. Örnek", 6, 6.2m)])]).Keys);
    }

    [Fact]
    public void An_answer_about_other_teams_is_not_used_at_all()
    {
        ApiPlayer[] home = [P(11, "I. Caglayan", 1, 6.5m), P(12, "Gokhan Ozturk", 10, 7.2m)];
        var lineups = RatingsApp.Lineups();

        Assert.NotEmpty(_players.Match(lineups, Fixture(), [new ApiTeamPlayers(998, home)]));
        Assert.Empty(_players.Match(lineups, Fixture(), [new ApiTeamPlayers(998, home), new ApiTeamPlayers(611, [])]));
        Assert.Empty(_players.Match(lineups, Fixture(), [new ApiTeamPlayers(998, home), new ApiTeamPlayers(998, home)]));
        // Theirs in the other team's place.
        Assert.Empty(_players.Match(lineups, Fixture(), [new ApiTeamPlayers(607, home)]));
        Assert.Empty(_players.Match(lineups, Fixture(), []));
    }

    [Fact]
    public void A_transferred_player_counts_for_the_team_of_today()
    {
        Assert.Contains("h2", Match([P(12, "Gokhan Ozturk", 10, 7.2m)], []).Keys);

        // The next month he plays for the other team, with another number.
        var after = new MatchLineups(
            RatingsApp.Team(RatingsApp.Player("h1", "Işık Çağlayan", "1"), RatingsApp.Player("h9", "Yeni Oyuncu", "10")),
            RatingsApp.Team(RatingsApp.Player("a1", "João Exemplo", "1"), RatingsApp.Player("h2", "Gökhan Öztürk", "77")));
        Assert.Equal(7.7m, _players.Match(after, Fixture(), [new ApiTeamPlayers(607, [P(12, "Gokhan Ozturk", 77, 7.7m)])])["h2"].Rating);

        // A source that still has him with his old team rates nobody there with his number.
        var ratings = _players.Match(after, Fixture(), [new ApiTeamPlayers(998, [P(11, "I. Caglayan", 1, 6.5m), P(12, "Gokhan Ozturk", 10, 7.9m)])]);
        Assert.Equal(["h1"], ratings.Keys);
    }

    [Fact]
    public void Two_ids_that_belonged_together_once_belong_to_nobody_else()
    {
        Assert.Contains("h2", Match([P(12, "Gokhan Ozturk", 10, 7.2m)], []).Keys);

        // The same person of theirs as somebody else of ours, and the other way round.
        var other = new MatchLineups(RatingsApp.Team(RatingsApp.Player("x", "Gökhan Öztürk", "10")), RatingsApp.Team(RatingsApp.Player("a1", "João Exemplo", "1")));
        Assert.Empty(_players.Match(other, Fixture(), [new ApiTeamPlayers(998, [P(12, "Gokhan Ozturk", 10, 7.2m)])]));
        Assert.Empty(Match([P(99, "Gokhan Ozturk", 10, 7.2m)], []));
    }

    private IReadOnlyDictionary<string, ApiPlayer> Match(ApiPlayer[] home, ApiPlayer[] away) =>
        _players.Match(RatingsApp.Lineups(), Fixture(), [new ApiTeamPlayers(998, home), new ApiTeamPlayers(607, away)]);

    private static ApiFixture Fixture(int id = 1, ApiTeam? home = null, ApiTeam? away = null) => new(id, 203, 2026, Kickoff, "1H", home ?? Trabzon, away ?? Konya);

    private static ApiPlayer P(int id, string name, int? number, decimal? rating) => new(id, name, number, rating, new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
}
