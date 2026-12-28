using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// Checks what a page sends before it is kept. Ids and codes are all that is taken from it: names and crests always
/// come from our own data, never from a request.
/// </summary>
public sealed class UserDataService(
    IUserDataStore store,
    IMatchStore matches,
    IOptionsMonitor<AccountOptions> options,
    IOptionsMonitor<FootballOptions> football,
    TimeProvider timeProvider)
{
    /// <summary>A season's last match is known this long ahead.</summary>
    private static readonly TimeSpan FurthestKickoff = TimeSpan.FromDays(400);

    public Task<UserData> LoadAsync(Guid userId, CancellationToken cancellationToken = default) =>
        store.LoadAsync(userId, timeProvider.GetUtcNow() - options.CurrentValue.KeepMatches, cancellationToken);

    /// <returns>A problem, or the preferences as they are now.</returns>
    public async Task<(AccountProblem? Problem, UserPreferences? Preferences)> ChangePreferencesAsync(
        Guid userId, PreferenceChange change, CancellationToken cancellationToken = default)
    {
        if (change.Language is not (null or "tr" or "en"))
        {
            return (new AccountProblem("invalid_language"), null);
        }

        if (change.Theme is not (null or "dark" or "light"))
        {
            return (new AccountProblem("invalid_theme"), null);
        }

        return await store.ChangePreferencesAsync(userId, change, cancellationToken) is { } preferences
            ? (null, preferences)
            : (new AccountProblem("changed_elsewhere"), null);
    }

    public async Task<AccountProblem?> AddTeamAsync(Guid userId, string teamId, string? leagueCode, CancellationToken cancellationToken = default) =>
        !IsProviderId(teamId) ? new AccountProblem("invalid_team")
        : !IsFollowed(leagueCode) ? new AccountProblem("unknown_league")
        : await store.AddTeamAsync(userId, teamId, leagueCode!, options.CurrentValue.MaxFavoriteTeams, cancellationToken) ? null
        : new AccountProblem("too_many");

    public Task RemoveTeamAsync(Guid userId, string teamId, CancellationToken cancellationToken = default) =>
        store.RemoveTeamAsync(userId, teamId, cancellationToken);

    /// <param name="alerts">Names of <see cref="PlayerAlertNames"/>; null for all there is.</param>
    public async Task<AccountProblem?> SetPlayerAsync(
        Guid userId, string playerId, string? leagueCode, IReadOnlyList<string?>? alerts, bool muted, CancellationToken cancellationToken = default) =>
        !IsProviderId(playerId) ? new AccountProblem("invalid_player")
        : !IsFollowed(leagueCode) ? new AccountProblem("unknown_league")
        : await store.SetPlayerAsync(
            userId, new FavoritePlayer(playerId, leagueCode!, alerts is null ? PlayerAlerts.All : PlayerAlertNames.Parse(alerts), muted), options.CurrentValue.MaxFavoritePlayers, cancellationToken) ? null
        : new AccountProblem("too_many");

    public Task RemovePlayerAsync(Guid userId, string playerId, CancellationToken cancellationToken = default) =>
        store.RemovePlayerAsync(userId, playerId, cancellationToken);

    public async Task<AccountProblem?> AddLeagueAsync(Guid userId, string leagueCode, CancellationToken cancellationToken = default) =>
        !IsFollowed(leagueCode) ? new AccountProblem("unknown_league")
        : await store.AddLeagueAsync(userId, leagueCode, options.CurrentValue.MaxFavoriteLeagues, cancellationToken) ? null
        : new AccountProblem("too_many");

    public Task RemoveLeagueAsync(Guid userId, string leagueCode, CancellationToken cancellationToken = default) =>
        store.RemoveLeagueAsync(userId, leagueCode, cancellationToken);

    public async Task<AccountProblem?> SetMatchAsync(
        Guid userId, string matchId, string? leagueCode, DateTimeOffset? kickoff, string? kind, CancellationToken cancellationToken = default)
    {
        if (Check(matchId, leagueCode, kickoff, kind) is { } problem)
        {
            return new AccountProblem(problem);
        }

        var preference = await WithKnownKickoffAsync(new MatchPreference(matchId, leagueCode!, kickoff!.Value, kind!), cancellationToken);
        return await store.SetMatchAsync(userId, preference, options.CurrentValue.MaxMatches, cancellationToken) ? null : new AccountProblem("too_many");
    }

    public Task RemoveMatchAsync(Guid userId, string matchId, CancellationToken cancellationToken = default) =>
        store.RemoveMatchAsync(userId, matchId, cancellationToken);

    /// <summary>
    /// Takes over what a browser had without an account. One bad entry doesn't cost the others; it is named in the
    /// answer instead of disappearing.
    /// </summary>
    public async Task<(AccountProblem? Problem, ImportResult? Result)> ImportAsync(
        Guid userId, Guid importId, ImportData data, CancellationToken cancellationToken = default)
    {
        var limits = options.CurrentValue;
        if (importId == Guid.Empty)
        {
            return (new AccountProblem("invalid_import"), null);
        }

        if (data.Teams.Count > limits.MaxFavoriteTeams * 2 || data.Leagues.Count > limits.MaxFavoriteLeagues * 2 || data.Matches.Count > limits.MaxMatches * 2
            || data.Players?.Count > limits.MaxFavoritePlayers * 2)
        {
            return (new AccountProblem("too_many"), null);
        }

        var rejected = new List<RejectedEntry>();
        var teams = new Dictionary<string, FavoriteTeam>(StringComparer.Ordinal);
        foreach (var team in data.Teams)
        {
            if (!IsProviderId(team.TeamId) || !IsFollowed(team.LeagueCode))
            {
                rejected.Add(new RejectedEntry("team", Shortened(team.TeamId), IsProviderId(team.TeamId) ? "unknown_league" : "invalid_team"));
            }
            else
            {
                teams.TryAdd(team.TeamId, team);
            }
        }

        var players = new Dictionary<string, FavoritePlayer>(StringComparer.Ordinal);
        foreach (var player in data.Players ?? [])
        {
            if (!IsProviderId(player.PlayerId) || !IsFollowed(player.LeagueCode))
            {
                rejected.Add(new RejectedEntry("player", Shortened(player.PlayerId), IsProviderId(player.PlayerId) ? "unknown_league" : "invalid_player"));
            }
            else
            {
                players.TryAdd(player.PlayerId, player);
            }
        }

        var leagues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var league in data.Leagues)
        {
            if (IsFollowed(league))
            {
                leagues.Add(league);
            }
            else
            {
                rejected.Add(new RejectedEntry("league", Shortened(league), "unknown_league"));
            }
        }

        var chosen = new Dictionary<string, MatchPreference>(StringComparer.Ordinal);
        foreach (var match in data.Matches)
        {
            if (Check(match.MatchId, match.LeagueCode, match.Kickoff, match.Kind) is { } problem)
            {
                rejected.Add(new RejectedEntry("match", Shortened(match.MatchId), problem));
            }
            else if (!chosen.TryGetValue(match.MatchId, out var other) || other.Kind != MatchPreference.Mute)
            {
                chosen[match.MatchId] = await WithKnownKickoffAsync(match, cancellationToken);
            }
        }

        var preferences = new UserPreferences(
            data.Language is "tr" or "en" ? data.Language : null, data.Theme is "dark" or "light" ? data.Theme : null, data.ShowOdds, 0);
        var accepted = new UserData(preferences, [.. teams.Values], [.. leagues], [.. chosen.Values], [.. players.Values]);
        // Of what was sent, not of what was left of it: that depends on the time of day.
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
        return await store.ImportAsync(userId, importId, hash, accepted, rejected, limits, cancellationToken) is { } result
            ? (null, result)
            : (new AccountProblem("import_id_reused"), null);
    }

    /// <summary>Shape and time only; whether there is such a match is the data source's to know, and it may be away.</summary>
    private string? Check(string? matchId, string? leagueCode, DateTimeOffset? kickoff, string? kind)
    {
        var now = timeProvider.GetUtcNow();
        return !IsProviderId(matchId) ? "invalid_match"
            : !IsFollowed(leagueCode) ? "unknown_league"
            : kind is not (MatchPreference.Watch or MatchPreference.Mute) ? "invalid_preference"
            : kickoff is not { } at || at > now + FurthestKickoff ? "invalid_kickoff"
            : at < now - options.CurrentValue.KeepMatches ? "match_over"
            : null;
    }

    /// <summary>The kickoff decides when the match is forgotten; if we know the match, ours counts.</summary>
    private async Task<MatchPreference> WithKnownKickoffAsync(MatchPreference preference, CancellationToken cancellationToken)
    {
        var day = IstanbulTime.DateOf(preference.Kickoff);
        var snapshot = await matches.GetAsync(preference.LeagueCode, day, cancellationToken);
        var known = snapshot?.Scoreboard.Matches.FirstOrDefault((Match match) => match.Id == preference.MatchId);
        return preference with { Kickoff = (known?.KickoffUtc ?? preference.Kickoff).ToUniversalTime() };
    }

    private bool IsFollowed(string? leagueCode) => leagueCode is not null && football.CurrentValue.Leagues.Contains(leagueCode);

    private static bool IsProviderId(string? id) => id is { Length: > 0 and <= 15 } && id.All(char.IsAsciiDigit);

    private static string Shortened(string? id) => id is null ? "" : id.Length <= 40 ? id : id[..40];
}

/// <summary>What a browser had, as it says; nothing in it is checked yet.</summary>
/// <param name="Players">Null if there are none. Left out of the hash then: a transfer begun before there were any stays the same one.</param>
public sealed record ImportData(
    IReadOnlyList<FavoriteTeam> Teams, IReadOnlyList<string> Leagues, IReadOnlyList<MatchPreference> Matches,
    string? Language, string? Theme, bool? ShowOdds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FavoritePlayer>? Players = null);

