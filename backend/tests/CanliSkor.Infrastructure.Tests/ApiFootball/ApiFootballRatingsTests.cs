using System.Net;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.ApiFootball;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

/// <summary>Whole matches in a few milliseconds: how many requests they cost and what is known at the end.</summary>
public class ApiFootballRatingsTests
{
    private static readonly TimeSpan Half = TimeSpan.FromMinutes(47);

    [Fact]
    public async Task A_match_nobody_looks_at_costs_nothing()
    {
        await using var app = new RatingsApp();
        app.Offer();
        var match = await app.OpenAsync();
        app.Viewers.Disconnect("visitor-1");

        await app.PassAsync(TimeSpan.FromHours(2));

        Assert.Empty(app.Site.Requests);
        Assert.Null(app.Ratings.Get("tur.1", match.Id));
    }

    [Fact]
    public async Task A_match_somebody_only_waits_for_the_end_of_costs_the_final_looks_and_no_more()
    {
        await using var app = new RatingsApp();
        app.Offer(rating: 6.6m);
        var match = await app.OpenAsync();
        app.Viewers.Disconnect("visitor-1");
        app.Awaited.Set(new HashSet<(string, string)> { ("tur.1", match.Id), ("eng.1", "77") });

        await app.PassAsync(TimeSpan.FromMinutes(110));
        Assert.Empty(app.Site.Players);

        await app.KnowAsync(match with { Status = MatchStatus.Finished });
        await app.PassAsync(TimeSpan.FromHours(2));

        Assert.True(app.Ratings.Get("tur.1", match.Id)!.IsFinal);
        Assert.Equal(2, app.Site.Players.Count());
        Assert.Single(app.Site.Lists);
    }

    [Fact]
    public async Task A_whole_match_costs_what_was_planned_however_many_look_at_it()
    {
        await using var app = new RatingsApp();
        app.Offer(rating: 6.6m);
        var match = await app.OpenAsync();
        for (var i = 0; i < 500; i++)
        {
            app.Viewers.Watch($"another-{i}", "tur.1", match.Id);
        }

        await app.PassAsync(ApiFootballRatings.FirstLook - TimeSpan.FromMinutes(1));
        Assert.Empty(app.Site.Requests);

        await app.PassAsync(Half - TimeSpan.FromMinutes(9));
        var firstHalf = app.Site.Players.Count();
        await app.KnowAsync(match with { Status = MatchStatus.HalfTime });
        await app.PassAsync(TimeSpan.FromMinutes(15));
        Assert.Equal(firstHalf + 1, app.Site.Players.Count());

        app.Rate(501, 7.3m);
        await app.KnowAsync(match);
        await app.PassAsync(Half);
        var ratings = app.Ratings.Get("tur.1", match.Id)!;
        Assert.Equal(new Dictionary<string, decimal> { ["h1"] = 7.3m, ["h2"] = 7.3m, ["a1"] = 7.3m, ["a2"] = 7.3m }, ratings.ByPlayer.ToDictionary(p => p.Key, p => p.Value.Value!.Value));
        Assert.Equal((RatingSource.ApiFootball, false), (ratings.Source, ratings.IsFinal));
        Assert.InRange(app.Time.GetUtcNow() - ratings.UpdatedAtUtc, TimeSpan.Zero, TimeSpan.FromMinutes(5));

        // The ratings settle after the whistle, whoever is still there.
        app.Rate(501, 7.5m);
        await app.KnowAsync(match with { Status = MatchStatus.Finished });
        foreach (var visitor in Enumerable.Range(0, 500))
        {
            app.Viewers.Disconnect($"another-{visitor}");
        }

        app.Viewers.Disconnect("visitor-1");
        var played = app.Site.Players.Count();
        await app.PassAsync(TimeSpan.FromMinutes(30));
        Assert.Equal((7.5m, false), (app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].Value, app.Ratings.Get("tur.1", match.Id)!.IsFinal));
        await app.PassAsync(TimeSpan.FromHours(5));
        Assert.True(app.Ratings.Get("tur.1", match.Id)!.IsFinal);
        Assert.Equal(played + 2, app.Site.Players.Count());

        // About 23 for the match and one to find it.
        Assert.Single(app.Site.Lists);
        Assert.InRange(app.Site.Counted.Count(), 18, 24);
        Assert.Single(app.Site.Requests, request => request.PathAndQuery == "/status");
    }

    [Fact]
    public async Task Without_line_ups_nothing_could_be_placed_so_nothing_is_asked()
    {
        await using var app = new RatingsApp();
        app.Offer();
        var match = await app.OpenAsync();
        await app.LineUpAsync(match, null);

        await app.PassAsync(TimeSpan.FromMinutes(30));
        Assert.Empty(app.Site.Requests);

        await app.LineUpAsync(match, RatingsApp.Lineups());
        await app.PassAsync(TimeSpan.FromMinutes(1));
        Assert.NotNull(app.Ratings.Get("tur.1", match.Id));
    }

    [Fact]
    public async Task Leagues_that_are_not_rated_cost_nothing()
    {
        await using var app = new RatingsApp();
        app.Offer();
        await app.OpenAsync(RatingsApp.Match(league: "eng.1"));

        await app.PassAsync(TimeSpan.FromMinutes(30));

        Assert.Empty(app.Site.Requests);
    }

    [Fact]
    public async Task The_days_requests_last_to_the_end_of_all_matches_and_some_are_never_used()
    {
        await using var app = new RatingsApp();
        var matches = new List<Match>();
        for (var i = 0; i < 6; i++)
        {
            var (home, away) = ($"Evsahibi{(char)('a' + i)}", $"Konuk{(char)('a' + i)}");
            matches.Add(RatingsApp.Match($"{i}", home: new Team($"h{i}", home, home, null), away: new Team($"a{i}", away, away, null)));
            app.Site.Fixtures.Add(FakeApiFootball.Fixture(600 + i, (2000 + i, home), (3000 + i, away), RatingsApp.Kickoff));
            app.Site.Teams[600 + i] = [FakeApiFootball.Team(2000 + i, FakeApiFootball.Player(100 + i, "Işık Çağlayan", 1, "6.8"))];
        }

        await app.KnowAsync([.. matches]);
        foreach (var match in matches)
        {
            await app.LineUpAsync(match, RatingsApp.Lineups($"{match.Id}-"));
            app.Viewers.Watch($"visitor-{match.Id}", "tur.1", match.Id);
        }

        await app.PassAsync(TimeSpan.FromMinutes(112));
        // Each has a rating that isn't old, although six matches at five minutes would have taken 130 requests.
        Assert.All(matches, match => Assert.InRange(
            app.Time.GetUtcNow() - app.Ratings.Get("tur.1", match.Id)!.UpdatedAtUtc, TimeSpan.Zero, TimeSpan.FromMinutes(20)));

        await app.KnowAsync([.. matches.Select(match => match with { Status = MatchStatus.Finished })]);
        await app.PassAsync(TimeSpan.FromHours(2));

        Assert.All(matches, match => Assert.True(app.Ratings.Get("tur.1", match.Id)!.IsFinal));
        Assert.InRange(app.Site.Used, 60, 80);
        Assert.InRange(app.Site.MostInAMinute, 1, 10);
    }

    [Fact]
    public async Task With_nothing_left_the_last_ratings_stay_and_nothing_more_is_sent()
    {
        await using var app = new RatingsApp();
        app.Offer();
        app.Site.Used = 74;
        var match = await app.OpenAsync();

        await app.PassAsync(TimeSpan.FromMinutes(110));
        var last = app.Ratings.Get("tur.1", match.Id)!;
        // One to find it, three to ask, and two that wait for the end.
        Assert.Equal(78, app.Site.Used);

        await app.KnowAsync(match with { Status = MatchStatus.Finished });
        app.Rate(501, 8.8m);
        await app.PassAsync(TimeSpan.FromHours(2));
        Assert.Equal(80, app.Site.Used);
        Assert.NotEqual(last.ByPlayer["h1"].Value, app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].Value);
        Assert.True(app.Ratings.Get("tur.1", match.Id)!.IsFinal);
    }

    [Fact]
    public async Task A_restart_neither_forgets_what_was_used_nor_the_match_in_play()
    {
        await using var before = new RatingsApp();
        before.Offer();
        var match = await before.OpenAsync();
        await before.PassAsync(TimeSpan.FromMinutes(40));
        before.Site.Used = 79;

        await using var after = new RatingsApp(before.Time, before.Site);
        await after.OpenAsync(match);
        await after.PassAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(79, after.Site.Used);
        Assert.Equal(79, 100 - after.Quota.Spendable(0) - 20);

        await using var another = new RatingsApp(before.Time, before.Site);
        before.Site.Used = 30;
        await another.OpenAsync(match);
        await another.PassAsync(TimeSpan.FromMinutes(1));
        Assert.NotNull(another.Ratings.Get("tur.1", match.Id));
    }

    [Fact]
    public async Task A_match_the_site_does_not_have_is_looked_for_a_few_times_only()
    {
        await using var app = new RatingsApp();
        var match = await app.OpenAsync();

        await app.PassAsync(TimeSpan.FromMinutes(110));

        Assert.Equal(ApiFootballRatings.MostSearches, app.Site.Counted.Count());
        Assert.Null(app.Ratings.Get("tur.1", match.Id));

        await app.KnowAsync(match with { Status = MatchStatus.Finished });
        await app.PassAsync(TimeSpan.FromHours(4));
        Assert.Equal(ApiFootballRatings.MostSearches, app.Site.Counted.Count());
    }

    [Fact]
    public async Task Answers_that_bring_nothing_are_asked_for_less_often_and_take_nothing_away()
    {
        await using var app = new RatingsApp();
        app.Offer(rating: 6.6m);
        var match = await app.OpenAsync();
        await app.PassAsync(TimeSpan.FromMinutes(11));
        Assert.Equal(6.6m, app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].Value);

        app.Site.Teams[501] = [];
        await app.PassAsync(TimeSpan.FromMinutes(90));

        Assert.Equal(6.6m, app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].Value);
        Assert.InRange(app.Site.Players.Count(), 5, 8);
    }

    [Theory]
    [InlineData(MatchStatus.Postponed)]
    [InlineData(MatchStatus.Cancelled)]
    public async Task A_match_called_off_has_no_ratings(MatchStatus status)
    {
        await using var app = new RatingsApp();
        app.Offer();
        var match = await app.OpenAsync();
        await app.PassAsync(TimeSpan.FromMinutes(20));
        Assert.NotNull(app.Ratings.Get("tur.1", match.Id));

        await app.KnowAsync(match with { Status = status });
        var asked = app.Site.Requests.Count;
        await app.PassAsync(TimeSpan.FromHours(2));

        Assert.Null(app.Ratings.Get("tur.1", match.Id));
        Assert.Equal(asked, app.Site.Requests.Count);
    }

    [Fact]
    public async Task A_match_that_ran_past_midnight_is_still_looked_at_after_the_end()
    {
        // 22:45 in Istanbul; the day of the requests ends at three in the night there.
        var kickoff = new DateTimeOffset(2026, 12, 27, 19, 45, 0, TimeSpan.Zero);
        await using var app = new RatingsApp(new(kickoff));
        app.Offer(kickoff: kickoff);
        var match = await app.OpenAsync(RatingsApp.Match(kickoff: kickoff));
        await app.PassAsync(TimeSpan.FromMinutes(115));

        await app.KnowAsync(match with { Status = MatchStatus.Finished });
        await app.PassAsync(TimeSpan.FromMinutes(90));

        Assert.True(app.Ratings.Get("tur.1", match.Id)!.IsFinal);
    }

    [Theory]
    [InlineData("down")]
    [InlineData("hangs")]
    [InlineData("refuses")]
    [InlineData("nonsense")]
    public async Task Whatever_the_site_does_a_round_ends_quietly(string trouble)
    {
        await using var app = new RatingsApp();
        app.Offer();
        var match = await app.OpenAsync();
        await app.PassAsync(TimeSpan.FromMinutes(11));
        var known = app.Ratings.Get("tur.1", match.Id);
        var before = app.Site.Requests.Count;

        app.Site.Instead = (_, ct) => trouble switch
        {
            "down" => throw new HttpRequestException("down"),
            // As HttpClient reports it when its patience is over.
            "hangs" => throw new TaskCanceledException("in time"),
            "refuses" => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.Forbidden)),
            _ => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }),
        };
        await app.PassAsync(TimeSpan.FromMinutes(60));

        Assert.Same(known, app.Ratings.Get("tur.1", match.Id));
        Assert.InRange(app.Site.Requests.Count - before, 1, 6);
        Assert.DoesNotContain(app.Log, line => line.StartsWith("Error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rounds_never_overlap()
    {
        await using var app = new RatingsApp();
        app.Offer();
        await app.OpenAsync();
        app.Time.Advance(ApiFootballRatings.FirstLook);
        var release = new TaskCompletionSource();
        app.Site.Instead = async (_, _) =>
        {
            await release.Task;
            return null;
        };

        var first = app.Ratings.RefreshAsync();
        for (var i = 0; i < 20; i++)
        {
            await app.Ratings.RefreshAsync();
        }

        release.SetResult();
        await first;

        Assert.Equal(["/status", "/fixtures?live=203-39", "/fixtures/players?fixture=501"], app.Site.Requests.Select(request => request.PathAndQuery));
    }

    [Fact]
    public async Task Every_look_adds_to_the_history_and_says_which_match_has_news()
    {
        await using var app = new RatingsApp();
        app.Offer(rating: 6.6m);
        var match = await app.OpenAsync(RatingsApp.Match() with { Clock = "12'" });
        app.Time.Advance(ApiFootballRatings.FirstLook);

        Assert.Equal([("tur.1", match.Id)], await app.Ratings.RefreshAsync());
        Assert.Empty(await app.Ratings.RefreshAsync());

        // The same rating again is news as well: the page tells how old it is.
        app.Time.Advance(TimeSpan.FromMinutes(5));
        await app.KnowAsync(match with { Clock = "17'" });
        Assert.Single(await app.Ratings.RefreshAsync());
        Assert.Equal([new RatingPoint(12, 6.6m)], app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].History);

        app.Rate(501, 7.0m);
        app.Time.Advance(TimeSpan.FromMinutes(5));
        await app.KnowAsync(match with { Clock = "22'" });
        await app.Ratings.RefreshAsync();
        Assert.Equal([new RatingPoint(12, 6.6m), new RatingPoint(22, 7.0m)], app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].History);

        // A look that brings nothing isn't news.
        app.Site.Teams.Clear();
        app.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(await app.Ratings.RefreshAsync());
        Assert.Equal(7.0m, app.Ratings.Get("tur.1", match.Id)!.ByPlayer["h1"].Value);
    }
}
