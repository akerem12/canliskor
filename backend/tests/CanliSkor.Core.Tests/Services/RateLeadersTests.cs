using CanliSkor.Core.Services;

namespace CanliSkor.Core.Tests.Services;

public class RateLeadersTests
{
    private readonly Dictionary<string, int> _minutes = [];
    private readonly List<string> _asked = [];

    /// <summary>Players 1, 2, 3, … with these totals and minutes, in the order given.</summary>
    private List<RateCandidate> Players(params (int Total, int Minutes)[] players)
    {
        for (var i = 0; i < players.Length; i++)
        {
            _minutes[$"{i + 1}"] = players[i].Minutes;
        }

        return [.. players.Select((player, i) => new RateCandidate($"{i + 1}", player.Total))];
    }

    private async Task<string> Find(List<RateCandidate> candidates, bool isEverybody = true, int minMinutes = 450, int count = 3)
    {
        var best = await RateLeaders.FindAsync(candidates, isEverybody, minMinutes, count, ids =>
        {
            _asked.AddRange(ids);
            return Task.FromResult<IReadOnlyDictionary<string, int>>(ids.ToDictionary(id => id, id => _minutes[id]));
        });
        return string.Join(" ", best.Select(leader => leader.PlayerId));
    }

    [Fact]
    public async Task The_most_per_90_minutes_come_first_however_many_they_have_in_all()
    {
        // 0.9, 1.5 and 1.0 per 90.
        Assert.Equal("2 3 1", await Find(Players((10, 1000), (8, 480), (5, 450))));
    }

    [Fact]
    public async Task Whoever_has_played_too_little_is_not_among_them()
    {
        Assert.Equal("1 3", await Find(Players((10, 1000), (8, 449), (2, 450))));
    }

    [Fact]
    public async Task Nobody_further_down_is_asked_for_who_could_not_get_among_the_best_any_more()
    {
        // Ten with 1.0 or more; from then on one goal in at least 450 minutes makes 0.2 at best.
        var players = Players([.. Enumerable.Repeat((5, 450), 10), .. Enumerable.Repeat((1, 450), 40)]);

        await Find(players);

        Assert.Equal(10, _asked.Count);
    }

    [Fact]
    public async Task It_goes_on_for_as_long_as_somebody_could()
    {
        // The first ten play a lot and score 0.4; the eleventh has 4 goals in 450 minutes.
        var players = Players([.. Enumerable.Repeat((6, 1350), 10), (4, 450), .. Enumerable.Repeat((1, 450), 30)]);

        Assert.Equal("11 1 10", await Find(players));
        Assert.Equal(20, _asked.Count);
    }

    [Fact]
    public async Task Where_somebody_may_be_missing_from_the_list_only_the_certain_ones_are_named()
    {
        // Somebody not on it may have two goals too, in 450 minutes: 0.4. The second has 0.3.
        var players = Players((9, 900), (3, 900), (2, 450));

        Assert.Equal("1", await Find(players, isEverybody: false));
        Assert.Equal("1 3 2", await Find(players, isEverybody: true));
    }

    [Fact]
    public async Task Without_anybody_there_is_nobody() => Assert.Equal("", await Find([], isEverybody: false));

    [Theory]
    [InlineData(0, 450)]
    [InlineData(15, 450)]
    [InlineData(17, 510)]
    [InlineData(38, 1140)]
    public void A_third_of_the_season_is_needed_and_five_matches_at_least(int mostMatches, int minutes) =>
        Assert.Equal(minutes, RateLeaders.MinMinutes(mostMatches));
}
