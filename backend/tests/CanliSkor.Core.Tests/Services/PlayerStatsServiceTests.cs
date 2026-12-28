using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public class PlayerStatsServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly Team Home = new("1", "Home", "Home", null);
    private static readonly Team Away = new("2", "Away", "Away", null);

    private readonly FakeFootballDataProvider _provider = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Source _source = new();
    private readonly PlayerStatsService _service;

    public PlayerStatsServiceTests() => _service = new PlayerStatsService(
        new LeagueInfoService(
            _provider, new FakeMatchStore(), new OnDemandFetchGate(), new ProviderMisses(_time), TestOptions.Leagues("tur.1"), _time, NullLogger<LeagueInfoService>.Instance),
        _source);

    /// <summary>Matches 1, 2, 3, … a week apart, the last one a day ago, and one still to come.</summary>
    private void Season(int matches) => _provider.Returns(new LeagueFixtures("tur.1", "Süper Lig",
    [
        .. Enumerable.Range(1, matches).Select(i => new Match(
            $"{i}", "tur.1", Now.AddDays(-1 - (7 * (matches - i))), MatchStatus.Finished, null, Home, Away, new Score(1, 0))),
        new Match("99", "tur.1", Now.AddDays(6), MatchStatus.Scheduled, null, Home, Away, null),
    ]));

    private void Played(PlayerNumbers total, params (int Match, PlayerNumbers? Numbers)[] matches)
    {
        _source.Season = new PlayerSeasonNumbers(total, [.. matches.Select(m => ($"{m.Match}", "1")), ("99", "1")]);
        foreach (var (match, numbers) in matches)
        {
            _source.Matches[$"{match}"] = numbers;
        }
    }

    [Fact]
    public async Task The_latest_ten_and_five_matches_are_added_up_and_the_season_comes_whole()
    {
        Season(12);
        var total = new PlayerNumbers(12, 12, 1080, Goals: 7);
        Played(total, [.. Enumerable.Range(1, 12).Select(i => (i, (PlayerNumbers?)new PlayerNumbers(1, 1, 90, Goals: i > 7 ? 1 : 0)))]);

        var form = (await _service.GetFormAsync("tur.1", "9"))!.Value;

        Assert.Equal(total, form.Season);
        Assert.Equal((10, 900, 5), (form.LastTen.Matches, form.LastTen.Minutes, form.LastTen.Goals));
        Assert.Equal((5, 450, 5), (form.LastFive.Matches, form.LastFive.Minutes, form.LastFive.Goals));
        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(i => $"{i}"), form.Matches.Select(m => m.Match.Id));
    }

    [Fact]
    public async Task A_match_spent_on_the_bench_is_passed_over()
    {
        Season(12);
        Played(new PlayerNumbers(11, 11, 990), [.. Enumerable.Range(1, 12).Select(i => (i, i == 11 ? null : new PlayerNumbers(1, 1, 90)))]);

        var form = (await _service.GetFormAsync("tur.1", "9"))!.Value;

        Assert.Equal(["12", "10", "9", "8", "7", "6", "5", "4", "3", "2"], form.Matches.Select(m => m.Match.Id));
        Assert.Equal(10, form.LastTen.Matches);
        Assert.Equal(5, form.LastFive.Matches);
    }

    [Fact]
    public async Task A_match_against_the_former_club_was_played_for_the_team_of_the_matches_around_it()
    {
        Season(4);
        var one = new PlayerNumbers(1, 1, 90);
        Played(new PlayerNumbers(4, 4, 360), (1, one), (2, one), (3, one), (4, one));
        // Listed for both clubs: the first match for the old one, the others for the new one.
        _source.Season = _source.Season! with { Matches = [("1", "2"), ("2", "1"), ("2", "2"), ("3", "2"), ("3", "1"), ("4", "1")] };

        var form = (await _service.GetFormAsync("tur.1", "9"))!.Value;

        Assert.Equal([("4", "1"), ("3", "1"), ("2", "2"), ("1", "2")], form.Matches.Select(m => (m.Match.Id, m.TeamId)));
    }

    [Fact]
    public async Task Numbers_of_an_earlier_season_are_not_taken_for_this_one()
    {
        Season(3);
        Played(new PlayerNumbers(30, 30, 2700, Goals: 20), (500, new PlayerNumbers(1, 1, 90)));

        var form = (await _service.GetFormAsync("tur.1", "9"))!.Value;

        Assert.Equal(PlayerNumbers.None, form.Season);
        Assert.Empty(form.Matches);
    }

    [Fact]
    public async Task It_is_loaded_once_for_a_while_and_only_for_followed_leagues()
    {
        Season(1);
        Played(new PlayerNumbers(1, 1, 90), (1, new PlayerNumbers(1, 1, 90)));

        await _service.GetFormAsync("tur.1", "9");
        await _service.GetFormAsync("tur.1", "9");
        Assert.Equal(1, _source.Asked);

        _time.Advance(LeagueInfoService.PlayerRefreshAfter);
        await _service.GetFormAsync("tur.1", "9");
        Assert.Equal(2, _source.Asked);

        Assert.Null(await _service.GetFormAsync("ger.1", "9"));
        Assert.Null(await _service.GetBoardsAsync("ger.1", BoardGroup.Rates));
        Assert.Equal(2, _source.Asked);
    }

    [Fact]
    public async Task A_player_the_source_does_not_know_has_none()
    {
        Season(1);

        Assert.Null(await _service.GetFormAsync("tur.1", "9"));
    }

    [Fact]
    public async Task A_match_that_cannot_be_loaded_fails_it_all_instead_of_leaving_a_gap()
    {
        Season(2);
        Played(new PlayerNumbers(2, 2, 180), (1, new PlayerNumbers(1, 1, 90)), (2, new PlayerNumbers(1, 1, 90)));
        _source.Fails = "2";

        await Assert.ThrowsAsync<FootballDataProviderException>(() => _service.GetFormAsync("tur.1", "9"));
    }

    [Fact]
    public async Task Boards_are_kept_for_hours_each_group_by_itself()
    {
        _provider.Returns(new LeagueTeams("tur.1", [Home]));

        Assert.Equal(BoardKind.GoalsPer90, (await _service.GetBoardsAsync("tur.1", BoardGroup.Rates))!.Value.Boards.Single().Kind);
        await _service.GetBoardsAsync("tur.1", BoardGroup.Rates);
        Assert.Equal(1, _source.Asked);

        await _service.GetBoardsAsync("tur.1", BoardGroup.Shooting);
        Assert.Equal(2, _source.Asked);
        _time.Advance(PlayerStatsService.BoardsRefreshAfter);
        await _service.GetBoardsAsync("tur.1", BoardGroup.Rates);
        Assert.Equal(3, _source.Asked);
    }

    [Fact]
    public void What_is_not_counted_in_every_match_is_not_known_for_all_of_them()
    {
        var full = new PlayerNumbers(1, 1, 90, Goals: 1, Passes: 40, Duels: 6);
        var without = new PlayerNumbers(1, 1, 90, Goals: 1, Passes: 30);

        var sum = PlayerNumbers.Sum([full, without]);
        Assert.Equal((2, 180, 2, 70, null), (sum.Matches, sum.Minutes, sum.Goals, sum.Passes, sum.Duels));

        // Two minutes without a touch say nothing about whether duels are counted.
        Assert.Equal(6, PlayerNumbers.Sum([full, new PlayerNumbers(1, 0, 2)]).Duels);
        Assert.Null(PlayerNumbers.Sum([new PlayerNumbers(1, 0, 2)]).Duels);
        Assert.Equal(PlayerNumbers.None, PlayerNumbers.Sum([]));
    }

    private sealed class Source : IPlayerNumbersSource
    {
        public PlayerSeasonNumbers? Season { get; set; }

        public Dictionary<string, PlayerNumbers?> Matches { get; } = [];

        public string? Fails { get; set; }

        public int Asked { get; private set; }

        public Task<PlayerSeasonNumbers?> GetSeasonAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Task.FromResult(Season);
        }

        public Task<PlayerNumbers?> GetMatchAsync(Match match, string teamId, string playerId, CancellationToken cancellationToken = default) =>
            match.Id == Fails ? throw new FootballDataProviderException("down") : Task.FromResult(Matches[match.Id]);

        public Task<LeaderBoards?> GetBoardsAsync(string leagueCode, BoardGroup group, IReadOnlyList<Team> teams, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Task.FromResult<LeaderBoards?>(new LeaderBoards(leagueCode, [new LeaderBoard(BoardKind.GoalsPer90, [])]));
        }
    }
}
