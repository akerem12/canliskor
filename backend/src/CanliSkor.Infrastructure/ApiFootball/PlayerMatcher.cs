using System.Globalization;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>
/// Tells which of our players a rating belongs to. The team, a place in this match's line-up, the shirt number and
/// the name all have to agree, and the two ids have to belong together for good. Where any of it is in doubt there is
/// no rating: none is better than somebody else's.
/// <para>
/// Going by the line-up of the match is also what makes a transfer harmless. A player counts for whom they play today,
/// whatever number and club they had before.
/// </para>
/// </summary>
internal sealed class PlayerMatcher(TimeProvider timeProvider)
{
    private static readonly TimeSpan Remember = TimeSpan.FromDays(30);

    private readonly ExpiringMap<int, string> _ours = new(2_000, timeProvider);
    private readonly ExpiringMap<string, int> _theirs = new(2_000, timeProvider);

    /// <returns>
    /// Whoever played, by our player id, rated or not; empty if the answer isn't about this match, or if so few players
    /// fit that it can't be.
    /// </returns>
    public IReadOnlyDictionary<string, ApiPlayer> Match(MatchLineups lineups, ApiFixture fixture, IReadOnlyList<ApiTeamPlayers> teams)
    {
        var found = new Dictionary<string, ApiPlayer>(StringComparer.Ordinal);
        if (teams.Select(team => team.TeamId).Distinct().Count() != teams.Count
            || teams.Any(team => team.TeamId != fixture.Home.Id && team.TeamId != fixture.Away.Id))
        {
            return found;
        }

        var played = 0;
        foreach (var team in teams)
        {
            var lineup = ByNumber(team.TeamId == fixture.Home.Id ? lineups.Home : lineups.Away);
            foreach (var sameNumber in team.Players.GroupBy(player => player.Number))
            {
                played += sameNumber.Count(HasPlayed);
                if (sameNumber.Key is { } number
                    && sameNumber.ToList() is [var theirs]
                    && HasPlayed(theirs)
                    && lineup.GetValueOrDefault(number) is { } ours
                    && (NameWords.SamePerson(ours.Name, theirs.Name) || NameWords.SamePerson(ours.ShortName, theirs.Name))
                    && BelongTogether(ours.Id, theirs.Id))
                {
                    found[ours.Id] = theirs;
                }
            }
        }

        return found.Count * 2 >= played ? found : new Dictionary<string, ApiPlayer>();
    }

    private static bool HasPlayed(ApiPlayer player) => player.Rating is not null || player.Minutes is not null;

    /// <summary>Without a number that two players wear: one of them has to be wrong.</summary>
    private static Dictionary<int, LineupPlayer> ByNumber(TeamLineup lineup) => lineup.Rows.SelectMany(row => row).Concat(lineup.Bench)
        .Select(player => (Player: player, Number: int.TryParse(player.Jersey, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : (int?)null))
        .Where(entry => entry.Number is not null)
        .GroupBy(entry => entry.Number!.Value)
        .Where(group => group.Count() == 1)
        .ToDictionary(group => group.Key, group => group.Single().Player);

    private bool BelongTogether(string ours, int theirs)
    {
        if ((_ours.TryGet(theirs, out var knownOurs) && knownOurs != ours) || (_theirs.TryGet(ours, out var knownTheirs) && knownTheirs != theirs))
        {
            return false;
        }

        _ours.Set(theirs, ours, Remember);
        _theirs.Set(ours, theirs, Remember);
        return true;
    }
}
