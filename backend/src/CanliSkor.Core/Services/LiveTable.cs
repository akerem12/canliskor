using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// The official table with the matches in play, and those just over that it doesn't have yet. The official table may take
/// a result in at any moment, during the match already, and doesn't say so. So nothing is simply added to it: each row is
/// first explained by the season's results. Only where it is exactly the sum of the earlier ones, with or without the
/// match in question, is the row worked out anew from them; a result can't get in twice that way.
/// </summary>
public static class LiveTable
{
    /// <summary>A match that kicked off this lately may not be in the official table yet.</summary>
    public static readonly TimeSpan RecentFor = TimeSpan.FromHours(30);

    public static bool IsOpen(Match match, DateTimeOffset now) =>
        match.Score is not null
        && (match.Status.IsInPlay() || (match.Status == MatchStatus.Finished && now - match.KickoffUtc < RecentFor));

    /// <param name="season">The league's matches with their stages, those in play with the present score.</param>
    /// <returns>Null if there is nothing to add to the official table and nothing to say about it.</returns>
    public static LiveStandings? Calculate(LeagueStandings official, IReadOnlyList<Match> season, DateTimeOffset now)
    {
        var played = season
            .Where(match => match.Stage is not null && match.Score is not null && (match.Status == MatchStatus.Finished || match.Status.IsInPlay()))
            .ToList();
        if (!played.Exists(match => IsOpen(match, now)))
        {
            return null;
        }

        var stages = season.Where(match => match.Stage is not null).ToLookup(match => match.Stage!);
        var groups = official.Groups
            .Where(group => group.Rows.Count > 1)
            .Select(group => Explain(group, stages, now))
            .OfType<ExplainedGroup>()
            .ToList();

        // A match counts for both teams or for neither, also when they are in different groups (Argentina).
        var open = groups.SelectMany(group => group.Open).DistinctBy(match => match.Id).ToList();
        var counted = open.Where(match => groups.TrueForAll(group => group.Open.TrueForAll(m => m.Id != match.Id) || group.IsClear(match))).ToList();
        var notCounted = open.Except(counted).ToList();

        var result = new List<LiveStandingsGroup>();
        var used = new List<Match>();
        foreach (var group in groups)
        {
            var own = counted.Where(match => group.Open.Exists(m => m.Id == match.Id)).ToList();
            if (own.Count > 0 && group.With(own, TieBreak.RuleOf(official.LeagueCode)) is { } live)
            {
                result.Add(live);
                used.AddRange(own);
            }
            else
            {
                notCounted.AddRange(own);
            }
        }

        // A result the official table has as it is moves nothing and needs no mention.
        var isNew = used.DistinctBy(match => match.Id).Where(match => match.Status.IsInPlay() || groups.Exists(group => group.Lacks(match))).ToList();
        notCounted = notCounted.DistinctBy(match => match.Id).ToList();
        return isNew.Count == 0 && notCounted.Count == 0
            ? null
            : new LiveStandings(isNew.Count == 0 ? [] : result, isNew, notCounted);
    }

    /// <summary>The matches a table is made of, played or not.</summary>
    /// <param name="season">The league's matches with their stages.</param>
    /// <returns>Null if the season's results don't explain the table.</returns>
    public static IReadOnlyList<Match>? MatchesOf(StandingsGroup group, IReadOnlyList<Match> season, DateTimeOffset now) =>
        Explain(group, season.Where(match => match.Stage is not null).ToLookup(match => match.Stage!), now)?.Matches;

    /// <summary>Finds the part of the season the table is of: the one whose results its rows are made of.</summary>
    private static ExplainedGroup? Explain(StandingsGroup group, ILookup<string, Match> stages, DateTimeOffset now)
    {
        var ids = group.Rows.Select(row => row.Team.Id).ToHashSet();
        ExplainedGroup? best = null;
        var bestScore = (Rows: 0, Matches: 0);
        foreach (var stage in stages)
        {
            var own = stage.Where(match => ids.Contains(match.HomeTeam.Id) || ids.Contains(match.AwayTeam.Id)).ToList();
            var explained = new ExplainedGroup(group, own, now);
            // Before the first matchday every stage explains a table full of zeros: the biggest one is it.
            var score = (explained.ExplainedRows, own.Count);
            if (score.CompareTo(bestScore) > 0)
            {
                (best, bestScore) = (explained, score);
            }
        }

        // An odd row (a result awarded by the league) doesn't matter to the others; with many it isn't this table.
        return best is not null && best.ExplainedRows * 4 >= group.Rows.Count * 3 ? best : null;
    }

    private sealed class ExplainedGroup
    {
        private readonly StandingsGroup _group;
        private readonly List<Match> _settled;

        /// <summary>By team: what its row has beyond the settled results. Missing if that can't be explained.</summary>
        private readonly Dictionary<string, TeamRecord> _beyond = [];

        public ExplainedGroup(StandingsGroup group, List<Match> matches, DateTimeOffset now)
        {
            _group = group;
            Matches = matches;
            var played = matches.Where(match => match.Score is not null && (match.Status == MatchStatus.Finished || match.Status.IsInPlay())).ToList();
            Open = played.Where(match => IsOpen(match, now)).ToList();
            _settled = played.Where(match => !IsOpen(match, now)).ToList();

            foreach (var row in group.Rows)
            {
                var id = row.Team.Id;
                var beyond = TeamRecord.Of(row) - TeamRecord.Of(id, _settled);
                var open = Open.Where(match => match.HomeTeam.Id == id || match.AwayTeam.Id == id).ToList();
                // Two at once would be two in a day and a half; then nothing is certain.
                if ((open.Count <= 1 && beyond == default) || (open.Count == 1 && IsEarlierScore(beyond, TeamRecord.Of(id, open[0]))))
                {
                    _beyond[id] = beyond;
                }
            }
        }

        /// <summary>All of these teams in this part of the season.</summary>
        public IReadOnlyList<Match> Matches { get; }

        /// <summary>Matches of these teams that the table may or may not have.</summary>
        public List<Match> Open { get; }

        public int ExplainedRows => _beyond.Count;

        /// <summary>For each of its teams in this group it is certain what the row is made of.</summary>
        public bool IsClear(Match match) =>
            _group.Rows.Where(row => IsIn(match, row)).All(row => _beyond.ContainsKey(row.Team.Id));

        /// <summary>The table doesn't have the match, or not with this score.</summary>
        public bool Lacks(Match match) =>
            _group.Rows.Any(row => IsIn(match, row) && Open.Contains(match)
                && _beyond.GetValueOrDefault(row.Team.Id) != TeamRecord.Of(row.Team.Id, Open));

        /// <returns>Null if our rules don't lead to the official order: then they wouldn't lead to the right live one either.</returns>
        public LiveStandingsGroup? With(List<Match> counted, TieBreakRule rule)
        {
            var official = _group.Rows;
            // Those the table has already, by the score it has: that of a match in play may be a little older, then the
            // order between two teams level on points may not be understood until it catches up.
            var inTable = Open.Where(match => official.Any(row => IsIn(match, row) && _beyond.GetValueOrDefault(row.Team.Id) != default));
            if (!TieBreak.Order(official, rule, [.. _settled, .. inTable]).Select(row => row.Team.Id).SequenceEqual(official.Select(row => row.Team.Id)))
            {
                return null;
            }

            var rows = official.Select(row => counted.Exists(match => IsIn(match, row)) ? Anew(row, counted) : row).ToList();
            var ordered = TieBreak.Order(rows, rule, [.. _settled, .. counted]);
            var placeOf = official.Select((row, index) => (row.Team.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index);

            return new LiveStandingsGroup(_group.Name, [.. ordered.Select((row, index) => new LiveStandingsRow(
                row with { Rank = index + 1, Note = official[index].Note, NoteColor = official[index].NoteColor },
                Change: placeOf[row.Team.Id] - index,
                IsLive: counted.Exists(match => match.Status.IsInPlay() && IsIn(match, row))))]);
        }

        private StandingsRow Anew(StandingsRow row, List<Match> counted)
        {
            var before = TeamRecord.Of(row);
            var now = before - _beyond[row.Team.Id] + TeamRecord.Of(row.Team.Id, counted);
            return row with
            {
                Played = now.Played,
                Wins = now.Wins,
                Draws = now.Draws,
                Losses = now.Losses,
                GoalsFor = now.GoalsFor,
                GoalsAgainst = now.GoalsAgainst,
                GoalDifference = now.GoalDifference,
                // Points the league has taken away (or given) stay so.
                Points = now.Points + (row.Points - before.Points),
            };
        }

        private static bool IsIn(Match match, StandingsRow row) => match.HomeTeam.Id == row.Team.Id || match.AwayTeam.Id == row.Team.Id;

        /// <summary>One result, and one this match may have had when the table took it in: neither team has more goals than now.</summary>
        private static bool IsEarlierScore(TeamRecord record, TeamRecord now) =>
            record is { Played: 1, Wins: >= 0, Draws: >= 0, Losses: >= 0, GoalsFor: >= 0, GoalsAgainst: >= 0 }
            && (record.Wins == 1) == (record.GoalDifference > 0)
            && (record.Losses == 1) == (record.GoalDifference < 0)
            && record.GoalsFor <= now.GoalsFor
            && record.GoalsAgainst <= now.GoalsAgainst;
    }
}
