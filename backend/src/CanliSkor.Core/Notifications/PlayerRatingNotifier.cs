using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// Tells whoever follows a player what rating the match ended with, and that they were the man of the match. Only once the
/// ratings are final, which is about an hour after the match, and only if ratings are switched on.
/// <para>
/// Apart from <see cref="MatchNotifier"/>, with a rhythm of its own: working a rating out can take many requests, and no
/// goal waits for one.
/// </para>
/// <para>
/// What was sent is known in memory only. So after a restart a match counts only if its ratings can't have been final
/// before: rather no notification than the same one twice.
/// </para>
/// </summary>
public sealed partial class PlayerRatingNotifier(
    PushSubscriberRegistry subscribers,
    NotificationLog log,
    IPushSender sender,
    IMatchStore store,
    MatchDetailService details,
    IMatchDetailEnricher enricher,
    PlayerRatings ratings,
    AwaitedRatings awaited,
    RatingWatch watch,
    IOptionsMonitor<FootballOptions> footballOptions,
    TimeProvider timeProvider,
    ILogger<PlayerRatingNotifier> logger)
{
    /// <summary>Counted from the kickoff. Whatever isn't final by then won't be sent.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(6);

    /// <summary>Between two tries to work a match's own ratings out.</summary>
    public static readonly TimeSpan BetweenTries = TimeSpan.FromMinutes(10);

    private const PlayerAlerts AboutRatings = PlayerAlerts.Rating | PlayerAlerts.Best;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        watch.ForgetOld(now);
        var waitingFor = new HashSet<(string LeagueCode, string MatchId)>();
        if (ratings.AreOn && subscribers.AnyPlayerFollowed)
        {
            foreach (var match in await RecentMatchesAsync(now, cancellationToken))
            {
                var state = watch.Of(match, now);
                if (!state.IsDone && await PlayersAsync(match, cancellationToken) is { } players && subscribers.AnyoneWants(AboutRatings, players, match))
                {
                    waitingFor.Add((match.LeagueCode, match.Id));
                    if (match.Status == MatchStatus.Finished)
                    {
                        await TellAsync(match, state, now, cancellationToken);
                    }
                }
            }
        }

        awaited.Set(waitingFor);
    }

    private async Task TellAsync(Match match, WatchedRatings state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await FinalAsync(match, state, now, cancellationToken) is not { Ratings: { } final, Lineups: { } lineups } detail)
        {
            return;
        }

        var names = lineups.All().DistinctBy(player => player.Id).ToDictionary(player => player.Id, player => player.Name);
        var home = lineups.Home.All().Select(player => player.Id).ToHashSet();
        var pending = names.Keys
            .Where(id => final.ByPlayer.GetValueOrDefault(id)?.Value is not null || id == final.BestPlayerId)
            .SelectMany(id => subscribers.FollowersOf(id, AboutRatings, match).Select(subscriber => (Subscriber: subscriber, PlayerId: id)))
            .GroupBy(entry => entry.Subscriber.Id)
            .Select(group => (group.First().Subscriber, Players: group.Select(entry => entry.PlayerId).Where(id => Wants(group.First().Subscriber, id)).ToList()))
            .Where(entry => entry.Players.Count > 0 && !log.WasSent(Key(match), entry.Subscriber.Id))
            .ToList();
        var failed = false;
        foreach (var (subscriber, players) in pending)
        {
            var news = players
                .Select(id => new PlayerRatingNews(
                    names[id], subscriber.Wants(PlayerAlerts.Rating, id, match) ? final.ByPlayer.GetValueOrDefault(id)?.Value : null, IsBest(subscriber, id)))
                .OrderByDescending(player => player.IsBest).ThenByDescending(player => player.Value)
                .ToList();
            var crest = (home.Contains(players[0]) ? match.HomeTeam : match.AwayTeam).LogoUrl;
            var notification = MatchNotificationText.Ratings(detail.Match, news, NameOf(final.Source, subscriber.Language), subscriber.Language, crest);
            if (subscriber.IsQuietAt(now))
            {
                failed = true;
                continue;
            }

            switch (await sender.SendAsync(subscriber, notification.For(subscriber), cancellationToken))
            {
                case PushOutcome.Failed:
                    failed = true;
                    continue;
                case PushOutcome.Gone:
                    await subscribers.ForgetAsync(subscriber, cancellationToken);
                    break;
            }

            log.MarkSent(Key(match), subscriber.Id, now);
        }

        // A phone that couldn't be reached, or wasn't to be disturbed, is tried again for as long as with any other notification.
        state.ToldSince ??= now;
        state.IsDone = !failed || now - state.ToldSince > MatchNotifier.EventNewsFor;

        bool IsBest(PushSubscriber subscriber, string id) => id == final.BestPlayerId && subscriber.Wants(PlayerAlerts.Best, id, match);

        bool Wants(PushSubscriber subscriber, string id) =>
            IsBest(subscriber, id) || (final.ByPlayer.GetValueOrDefault(id)?.Value is not null && subscriber.Wants(PlayerAlerts.Rating, id, match));
    }

    /// <summary>The match with its final ratings; null while there are none.</summary>
    private async Task<MatchDetail?> FinalAsync(Match match, WatchedRatings state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (state.Final is { } known)
        {
            return known;
        }

        // Somebody else's come by themselves; looking whether they are there costs nothing. Our own are worked out from the
        // settled numbers.
        var given = ratings.Given(match);
        var isTime = given is not null ? given.IsFinal : ratings.AreOwnOn && now - match.KickoffUtc >= PlayerRatings.SettledAfter;
        if (!isTime || now - state.TriedAt < BetweenTries)
        {
            return null;
        }

        state.TriedAt = now;
        try
        {
            if (await details.RefreshAsync(match.LeagueCode, match.Id, cancellationToken) is not { } snapshot)
            {
                return null;
            }

            if (given is not null)
            {
                return state.Final = ratings.AddTo(snapshot).Detail;
            }

            var detail = ratings.AddTo(snapshot with { Detail = await enricher.EnrichAsync(snapshot.Detail, cancellationToken) }).Detail;
            // Without anybody rated the detailed numbers weren't there; the next try may find them.
            return state.Final = detail.Ratings is { IsFinal: true } own && own.ByPlayer.Values.Any(player => player.Value is not null) ? detail : null;
        }
        catch (FootballDataProviderException ex)
        {
            LogFailed(ex, match.LeagueCode, match.Id);
            return null;
        }
    }

    /// <summary>Who is in the match's line-ups. What the notifier or a page has loaded will do.</summary>
    private async Task<IReadOnlyCollection<string>?> PlayersAsync(Match match, CancellationToken cancellationToken)
    {
        if (log.PlayersOf(match.Id) is { FromLineups: true } known)
        {
            return (IReadOnlyCollection<string>)known.Ids;
        }

        // In play the notifier looks. A match that ended just before a restart it doesn't look at any more.
        if (match.Status != MatchStatus.Finished)
        {
            return null;
        }

        try
        {
            if ((await details.GetAsync(match.LeagueCode, match.Id, cancellationToken))?.Detail.Lineups is not { } lineups)
            {
                return null;
            }

            var players = MatchPlayers.Of(lineups, timeProvider.GetUtcNow());
            log.RecordPlayers(match.Id, players);
            return (IReadOnlyCollection<string>)players.Ids;
        }
        catch (FootballDataProviderException ex)
        {
            LogFailed(ex, match.LeagueCode, match.Id);
            return null;
        }
    }

    /// <summary>In play, or over for not too long.</summary>
    private async Task<List<Match>> RecentMatchesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = IstanbulTime.DateOf(now);
        var matches = new Dictionary<string, Match>();
        foreach (var leagueCode in footballOptions.CurrentValue.Leagues)
        {
            foreach (var date in new[] { today.AddDays(-1), today })
            {
                foreach (var match in (await store.GetAsync(leagueCode, date, cancellationToken))?.Scoreboard.Matches ?? [])
                {
                    if ((match.Status.IsInPlay() || match.Status == MatchStatus.Finished) && now - match.KickoffUtc < GiveUpAfter)
                    {
                        matches[match.Id] = match;
                    }
                }
            }
        }

        return [.. matches.Values];
    }

    private static string Key(Match match) => $"ratings:{match.Id}";

    private static string NameOf(RatingSource source, string language) =>
        source == RatingSource.ApiFootball ? "API-Football" : language == "tr" ? "CanlıSkor Puanı" : "CanlıSkor Rating";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading match {MatchId} ({LeagueCode}) for its final player ratings failed")]
    private partial void LogFailed(Exception exception, string leagueCode, string matchId);
}

/// <summary>What <see cref="PlayerRatingNotifier"/> remembers from one round to the next. In memory only.</summary>
public sealed class RatingWatch
{
    private readonly Dictionary<string, WatchedRatings> _matches = [];

    /// <param name="match">As it is now. Seen for the first time long after its kickoff, it may have been dealt with before a restart.</param>
    internal WatchedRatings Of(Match match, DateTimeOffset now)
    {
        if (!_matches.TryGetValue(match.Id, out var known))
        {
            var mayHaveBeenSent = match.Status == MatchStatus.Finished && now - match.KickoffUtc >= PlayerRatings.SettledAfter;
            _matches[match.Id] = known = new WatchedRatings(match.KickoffUtc) { IsDone = mayHaveBeenSent };
        }

        return known;
    }

    internal void ForgetOld(DateTimeOffset now)
    {
        foreach (var id in _matches.Where(entry => now - entry.Value.Kickoff > TimeSpan.FromDays(1)).Select(entry => entry.Key).ToList())
        {
            _matches.Remove(id);
        }
    }
}

internal sealed class WatchedRatings(DateTimeOffset kickoff)
{
    public DateTimeOffset Kickoff => kickoff;

    /// <summary>Everybody has been told, or nobody will be.</summary>
    public bool IsDone { get; set; }

    public MatchDetail? Final { get; set; }

    public DateTimeOffset TriedAt { get; set; } = DateTimeOffset.MinValue;

    public DateTimeOffset? ToldSince { get; set; }
}
