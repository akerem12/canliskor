using System.Net;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using CanliSkor.Infrastructure.Portraits;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Players' numbers with minutes from ESPN's Core API, which has them for the Süper Lig too. It answers in small pieces, a
/// request each: about four for a season and one for each match, which is remembered. It has an HTTP client of its own, so
/// nothing here can slow the live scores down. Singleton.
/// </summary>
internal sealed class EspnPlayerNumbers(IHttpClientFactory httpClientFactory, PlayerPortraitService portraits, TimeProvider timeProvider)
    : IPlayerNumbersSource, IDisposable
{
    public const string HttpClientName = "EspnPlayerNumbers";

    /// <summary>After the kickoff: from then on a match's numbers hardly change.</summary>
    public static readonly TimeSpan SettledAfter = TimeSpan.FromHours(6);

    /// <summary>How many a board shows.</summary>
    public const int BoardLength = 10;

    /// <summary>What a board per 90 minutes is chosen from. ESPN gives no more.</summary>
    internal const int MostCandidates = 100;

    /// <summary>Somewhat more than are shown, as some may turn out to play for no team of the league.</summary>
    private const int ForOtherBoards = 15;

    private const int MaxConcurrentRequests = 8;

    /// <summary>A season has at most 60 matches, a player's log lists those of all their clubs.</summary>
    private const int EventsPerPage = 100;
    private const int MostPages = 3;

    private static readonly TimeSpan KeepMatches = TimeSpan.FromDays(2);
    private static readonly TimeSpan KeepMinutes = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan KeepNames = TimeSpan.FromDays(7);

    private readonly ExpiringMap<(string MatchId, string PlayerId), PlayerNumbers?> _matches = new(capacity: 5_000, timeProvider);
    private readonly ExpiringMap<string, (int Matches, int Minutes)> _played = new(capacity: 3_000, timeProvider);
    private readonly ExpiringMap<string, (string Name, PlayerPosition? Position)> _names = new(capacity: 3_000, timeProvider);
    private readonly SemaphoreSlim _requests = new(MaxConcurrentRequests, MaxConcurrentRequests);

    public async Task<PlayerSeasonNumbers?> GetSeasonAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var season = await GetAsync($"athletes/{Escape(playerId)}/statisticslog", root => EspnPlayerNumbersMapper.LatestSeason(root, leagueCode), cancellationToken);
        if (season is not { } latest)
        {
            return null;
        }

        var log = $"leagues/{Escape(leagueCode)}/seasons/{latest.Year}/athletes/{Escape(playerId)}/eventlog?limit={EventsPerPage}";
        var firstPage = GetAsync(log, EspnPlayerNumbersMapper.MapEventLog, cancellationToken);
        var parts = await Task.WhenAll(latest.Parts.Select(url => GetAsync(url, EspnPlayerNumbersMapper.MapNumbers, cancellationToken)));
        var (played, pages) = await firstPage;
        var matches = (played ?? []).ToList();
        for (var page = 2; page <= Math.Min(pages, MostPages); page++)
        {
            matches.AddRange((await GetAsync($"{log}&page={page}", EspnPlayerNumbersMapper.MapEventLog, cancellationToken)).Played ?? []);
        }

        return new PlayerSeasonNumbers(PlayerNumbers.Sum([.. parts.OfType<PlayerNumbers>()]), matches);
    }

    public async Task<PlayerNumbers?> GetMatchAsync(Match match, string teamId, string playerId, CancellationToken cancellationToken = default)
    {
        if (_matches.TryGet((match.Id, playerId), out var known))
        {
            return known;
        }

        var id = Escape(match.Id);
        var numbers = await GetAsync(
            $"leagues/{Escape(match.LeagueCode)}/events/{id}/competitions/{id}/competitors/{Escape(teamId)}/roster/{Escape(playerId)}/statistics/0",
            EspnPlayerNumbersMapper.MapNumbers,
            cancellationToken);
        if (timeProvider.GetUtcNow() - match.KickoffUtc >= SettledAfter)
        {
            _matches.Set((match.Id, playerId), numbers, KeepMatches);
        }

        return numbers;
    }

    public async Task<LeaderBoards?> GetBoardsAsync(string leagueCode, BoardGroup group, IReadOnlyList<Team> teams, CancellationToken cancellationToken = default)
    {
        var league = await GetAsync(
            $"leagues/{Escape(leagueCode)}", root => ((string LeagueName, string? LeadersUrl)?)EspnLeadersMapper.ParseLeagueRoot(root, leagueCode), cancellationToken);
        if (league is null)
        {
            return null;
        }

        var (first, second) = KindsOf(group);
        // Cups and friendlies have no leaderboards now and then.
        var lists = league.Value.LeadersUrl is not { } url ? null : await GetAsync(
            $"{url}{(url.Contains('?', StringComparison.Ordinal) ? '&' : '?')}limit={(group == BoardGroup.Rates ? MostCandidates : ForOtherBoards)}",
            root => new[] { EspnPlayerNumbersMapper.MapCategory(root, CategoryOf(first)), EspnPlayerNumbersMapper.MapCategory(root, CategoryOf(second)) },
            cancellationToken);
        if (lists is null)
        {
            return new LeaderBoards(leagueCode, [new LeaderBoard(first, []), new LeaderBoard(second, [])]);
        }

        // Who plays for a team that isn't in the league any more would lead to a page that isn't there.
        var teamIds = teams.Select(team => team.Id).ToHashSet(StringComparer.Ordinal);
        lists = [.. lists.Select(list => (IReadOnlyList<EspnPlayerNumbersMapper.Leader>)[.. list.Where(leader => teamIds.Contains(leader.TeamId))])];

        int? minMinutes = group == BoardGroup.Rates ? RateLeaders.MinMinutes(lists.SelectMany(list => list).Select(leader => leader.Matches).DefaultIfEmpty().Max()) : null;
        var ranked = await Task.WhenAll(lists.Select(list => minMinutes is { } least ? RankPer90Async(list, least, cancellationToken) : Task.FromResult(RankByTotal(list))));

        var players = await FindPlayersAsync(leagueCode, [.. ranked.SelectMany(list => list).Select(entry => entry.Leader).DistinctBy(leader => leader.PlayerId)], teams, cancellationToken);
        LeaderBoard Board(BoardKind kind, IReadOnlyList<Ranked> list) => new(
            kind,
            [.. list.Where(entry => players.ContainsKey(entry.Leader.PlayerId)).Select(entry =>
            {
                var player = players[entry.Leader.PlayerId];
                return new BoardEntry(
                    player.PlayerId, player.PlayerName, player.Team, player.Position, entry.Value,
                    minMinutes is null ? null : entry.Leader.Value, entry.Minutes, player.PhotoUrl);
            })],
            minMinutes);

        return new LeaderBoards(leagueCode, [Board(first, ranked[0]), Board(second, ranked[1])]);
    }

    private sealed record Ranked(EspnPlayerNumbersMapper.Leader Leader, double Value, int? Minutes);

    private static IReadOnlyList<Ranked> RankByTotal(IReadOnlyList<EspnPlayerNumbersMapper.Leader> leaders) =>
        [.. leaders.Take(BoardLength).Select(leader => new Ranked(leader, leader.Value, null))];

    private async Task<IReadOnlyList<Ranked>> RankPer90Async(IReadOnlyList<EspnPlayerNumbersMapper.Leader> leaders, int minMinutes, CancellationToken cancellationToken)
    {
        var byId = leaders.DistinctBy(leader => leader.PlayerId).ToDictionary(leader => leader.PlayerId);
        var best = await RateLeaders.FindAsync(
            [.. byId.Values.OrderByDescending(leader => leader.Value).Select(leader => new RateCandidate(leader.PlayerId, leader.Value))],
            isEverybody: leaders.Count < MostCandidates,
            minMinutes,
            BoardLength,
            async ids =>
            {
                var minutes = await Task.WhenAll(ids.Select(async id => (id, Minutes: await GetMinutesAsync(byId[id], cancellationToken))));
                return minutes.ToDictionary(entry => entry.id, entry => entry.Minutes);
            });
        return [.. best.Select(leader => new Ranked(byId[leader.PlayerId], Math.Round(leader.Per90, 2, MidpointRounding.AwayFromZero), leader.Minutes))];
    }

    /// <summary>
    /// None if they aren't those of the matches the leader is listed with: whoever has changed clubs is listed for both, but
    /// the numbers are the present club's either way. The two may be a match apart just after one.
    /// </summary>
    private async Task<int> GetMinutesAsync(EspnPlayerNumbersMapper.Leader leader, CancellationToken cancellationToken)
    {
        if (leader.StatisticsUrl is not { } url)
        {
            return 0;
        }

        if (!_played.TryGet(url, out var played))
        {
            var numbers = await GetAsync(url, EspnPlayerNumbersMapper.MapNumbers, cancellationToken);
            _played.Set(url, played = (numbers?.Matches ?? 0, numbers?.Minutes ?? 0), KeepMinutes);
        }

        return Math.Abs(played.Matches - leader.Matches) <= 1 ? played.Minutes : 0;
    }

    /// <summary>Their names, teams and photos. Whoever has no name is left out.</summary>
    private async Task<IReadOnlyDictionary<string, LeagueLeader>> FindPlayersAsync(
        string leagueCode, IReadOnlyList<EspnPlayerNumbersMapper.Leader> leaders, IReadOnlyList<Team> teams, CancellationToken cancellationToken)
    {
        var teamOf = teams.DistinctBy(team => team.Id).ToDictionary(team => team.Id, StringComparer.Ordinal);
        var found = await Task.WhenAll(leaders.Select(async leader =>
        {
            if (!_names.TryGet(leader.PlayerId, out var player))
            {
                if (await GetAsync(leader.AthleteUrl, EspnLeadersMapper.ParseAthlete, cancellationToken) is not { } loaded)
                {
                    return null;
                }

                _names.Set(leader.PlayerId, player = loaded, KeepNames);
            }

            return new LeagueLeader(leader.PlayerId, player.Name, teamOf[leader.TeamId], player.Position, leader.Matches, 0, 0);
        }));

        var named = EspnCorrections.Apply(new LeagueLeaders(leagueCode, leagueCode, [.. found.OfType<LeagueLeader>()], []));
        return (await portraits.EnrichLeagueLeadersAsync(named, cancellationToken)).Scorers.ToDictionary(player => player.PlayerId, StringComparer.Ordinal);
    }

    /// <summary>Asks a second time when something went wrong: with so many small requests one now and then does.</summary>
    /// <returns>The default if there is no such thing there.</returns>
    /// <exception cref="FootballDataProviderException">No usable answer.</exception>
    private async Task<T?> GetAsync<T>(string url, Func<JsonElement, T> map, CancellationToken cancellationToken)
    {
        await _requests.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var response = await httpClientFactory.CreateClient(HttpClientName).GetAsync(url, cancellationToken);
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                    {
                        return default;
                    }

                    response.EnsureSuccessStatusCode();
                    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                    return map(json.RootElement);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
                {
                    if (attempt == 2)
                    {
                        throw new FootballDataProviderException("ESPN gave no player statistics.", ex);
                    }
                }
            }
        }
        finally
        {
            _requests.Release();
        }
    }

    private static (BoardKind First, BoardKind Second) KindsOf(BoardGroup group) => group switch
    {
        BoardGroup.Rates => (BoardKind.GoalsPer90, BoardKind.AssistsPer90),
        BoardGroup.Shooting => (BoardKind.ShotsOnTarget, BoardKind.Shots),
        BoardGroup.Play => (BoardKind.AccuratePasses, BoardKind.Saves),
        _ => (BoardKind.YellowCards, BoardKind.Fouls),
    };

    private static string CategoryOf(BoardKind kind) => kind switch
    {
        BoardKind.GoalsPer90 => "goalsLeaders",
        BoardKind.AssistsPer90 => "assistsLeaders",
        BoardKind.ShotsOnTarget => "shotsOnTarget",
        BoardKind.Shots => "totalShots",
        BoardKind.AccuratePasses => "accuratePasses",
        BoardKind.Saves => "saves",
        BoardKind.YellowCards => "yellowCards",
        _ => "foulsCommitted",
    };

    private static string Escape(string part) => Uri.EscapeDataString(part);

    public void Dispose() => _requests.Dispose();
}
