namespace CanliSkor.Core.Notifications;

/// <summary>
/// The matches somebody waits for the final player ratings of, because they follow one of the players. Nobody may have
/// those matches' pages open, which is what decides otherwise whether ratings are asked for.
/// </summary>
public sealed class AwaitedRatings
{
    private volatile IReadOnlySet<(string LeagueCode, string MatchId)> _matches = new HashSet<(string, string)>();

    public IReadOnlySet<(string LeagueCode, string MatchId)> Matches => _matches;

    public void Set(IReadOnlySet<(string LeagueCode, string MatchId)> matches) => _matches = matches;
}
