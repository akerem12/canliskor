using System.Net;
using System.Text;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using CanliSkor.Infrastructure.Espn;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.Espn;

public class EspnDayCacheTests
{
    // 20:20 in Istanbul.
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 17, 20, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 10);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Espn _espn = new();
    private readonly EspnDayCache _days;

    public EspnDayCacheTests() => _days = new EspnDayCache(_time);

    // A new one each time, as each polling round and each request gets.
    private EspnFootballDataProvider Provider() => new(new HttpClient(_espn, disposeHandler: false) { BaseAddress = new Uri("https://espn.test/soccer/") }, _days, new EspnPlayerHistoryCache(_time), _time);

    [Fact]
    public async Task Days_next_to_each_other_share_the_espn_day_they_have_in_common()
    {
        for (var day = -3; day <= 3; day++)
        {
            await Provider().GetScoreboardAsync("tur.1", Today.AddDays(day));
        }

        // Seven Istanbul days lie in eight of ESPN's, not in fourteen.
        Assert.Equal(8, _espn.Asked.Count);
        Assert.Equal(8, _espn.Asked.Distinct().Count());
    }

    [Fact]
    public async Task While_a_match_is_in_play_every_poll_gets_a_fresh_answer_and_yesterday_is_left_alone()
    {
        _espn.Matches["20261010"] = [("1", "in", Now.AddMinutes(-30))];

        for (var poll = 0; poll < 12; poll++)
        {
            var scoreboard = await Provider().GetScoreboardAsync("tur.1", Today);
            Assert.Equal(poll, scoreboard.Matches.Single().Score!.Home);
            _espn.HomeGoals++;
            _time.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(12, _espn.Asked.Count(day => day == "20261010"));
        Assert.Equal(1, _espn.Asked.Count(day => day == "20261009"));
    }

    [Fact]
    public async Task A_late_match_in_brazil_is_followed_on_the_espn_day_it_is_listed_under()
    {
        // 02:30 in Istanbul on the 11th; for ESPN it is still the evening of the 10th.
        var kickoff = new DateTimeOffset(2026, 10, 10, 23, 0, 0, TimeSpan.Zero);
        _time.SetUtcNow(kickoff.AddMinutes(30));
        _espn.Matches["20261010"] = [("7", "in", kickoff)];

        for (var poll = 0; poll < 3; poll++)
        {
            var scoreboard = await Provider().GetScoreboardAsync("bra.1", Today.AddDays(1));
            Assert.Equal((new DateOnly(2026, 10, 11), poll), (scoreboard.Date, scoreboard.Matches.Single().Score!.Home));
            _espn.HomeGoals++;
            _time.Advance(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Many_at_once_cause_one_request_a_day()
    {
        _espn.Answer = new TaskCompletionSource();
        var all = Enumerable.Range(0, 20).Select(_ => Provider().GetScoreboardAsync("tur.1", Today)).ToList();
        _espn.Answer.SetResult();
        await Task.WhenAll(all);

        Assert.Equal(2, _espn.Asked.Count);
    }

    [Fact]
    public async Task Whoever_leaves_does_not_take_the_answer_from_the_others()
    {
        _espn.Answer = new TaskCompletionSource();
        using var leaving = new CancellationTokenSource();
        var first = Provider().GetScoreboardAsync("tur.1", Today, leaving.Token);
        var second = Provider().GetScoreboardAsync("tur.1", Today);

        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _espn.Answer.SetResult();

        Assert.Equal(Today, (await second).Date);
        Assert.Equal(2, _espn.Asked.Count);
    }

    [Fact]
    public async Task The_live_scores_do_not_wait_for_a_visitors_request()
    {
        _espn.Answer = new TaskCompletionSource();
        var visitor = Provider().GetScoreboardAsync("tur.1", Today);
        Task<LeagueScoreboard> live;
        using (LiveWork.Begin())
        {
            live = Provider().GetScoreboardAsync("tur.1", Today);
        }

        Assert.Equal(4, _espn.Asked.Count);
        _espn.Answer.SetResult();
        await Task.WhenAll(visitor, live);

        // But what one of them got is good for the other.
        await Provider().GetScoreboardAsync("tur.1", Today);
        Assert.Equal(4, _espn.Asked.Count);
    }

    [Fact]
    public async Task A_failure_is_not_kept()
    {
        _espn.Down = true;
        await Assert.ThrowsAsync<FootballDataProviderException>(() => Provider().GetScoreboardAsync("tur.1", Today));

        _espn.Down = false;
        Assert.Equal(Today, (await Provider().GetScoreboardAsync("tur.1", Today)).Date);
    }

    [Fact]
    public async Task Only_days_on_which_something_can_be_in_play_are_asked_for_past_espns_own_caches()
    {
        await Provider().GetScoreboardAsync("tur.1", Today);
        Assert.All(_espn.Addresses, uri => Assert.Contains("&_=", uri.Query));

        _espn.Addresses.Clear();
        await Provider().GetScoreboardAsync("tur.1", Today.AddDays(5));
        Assert.All(_espn.Addresses, uri => Assert.DoesNotContain("&_=", uri.Query));
    }

    [Theory]
    [InlineData(MatchStatus.Live, -30, 2)]
    [InlineData(MatchStatus.HalfTime, -50, 2)]
    [InlineData(MatchStatus.Scheduled, -5, 2)] // should have started: any moment now
    [InlineData(MatchStatus.Scheduled, 5, 2)]
    [InlineData(MatchStatus.Scheduled, 15, 300)] // until ten minutes before kickoff
    [InlineData(MatchStatus.Scheduled, 300, 600)]
    [InlineData(MatchStatus.Finished, -120, 60)]
    [InlineData(MatchStatus.Finished, -600, 600)]
    [InlineData(MatchStatus.Postponed, -60, 600)]
    public void How_long_a_day_is_good_for_depends_on_what_is_on(MatchStatus status, int kickoffInMinutes, int seconds)
    {
        var team = new Team("1", "A", "A", null);
        var quiet = new Match("0", "tur.1", Now.AddDays(-1), MatchStatus.Finished, null, team, team, new Score(0, 0));
        var match = new Match("1", "tur.1", Now.AddMinutes(kickoffInMinutes), status, null, team, team, null);

        Assert.Equal(TimeSpan.FromSeconds(seconds), EspnDayCache.KeepFor(new LeagueScoreboard(new League("tur.1", "L"), Today, [quiet, match]), Now));
    }

    /// <summary>Answers with the matches put on its days. The home side's goals go up as the test says.</summary>
    private sealed class Espn : HttpMessageHandler
    {
        public Dictionary<string, (string Id, string State, DateTimeOffset Kickoff)[]> Matches { get; } = [];

        public int HomeGoals { get; set; }

        public bool Down { get; set; }

        public TaskCompletionSource? Answer { get; set; }

        public List<Uri> Addresses { get; } = [];

        public IReadOnlyList<string> Asked => [.. Addresses.Select(uri => uri.Query["?dates=".Length..].Split('&')[0])];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Addresses.Add(request.RequestUri!);
            if (Answer is not null)
            {
                await Answer.Task;
            }

            if (Down)
            {
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }

            var day = request.RequestUri!.Query["?dates=".Length..].Split('&')[0];
            var events = Matches.GetValueOrDefault(day, []).Select(m => $$$"""
                {"id":"{{{m.Id}}}","date":"{{{m.Kickoff.UtcDateTime:yyyy-MM-ddTHH:mmZ}}}","status":{"displayClock":"30'","type":{"name":"x","state":"{{{m.State}}}"}},
                 "competitions":[{"competitors":[
                    {"homeAway":"home","score":"{{{HomeGoals}}}","team":{"id":"1","displayName":"A"}},
                    {"homeAway":"away","score":"0","team":{"id":"2","displayName":"B"}}]}]}
                """);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"leagues":[{"abbreviation":"L"}],"events":[{{string.Join(',', events)}}]}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
