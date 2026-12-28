using System.Net;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Source of football data. Implementations translate an external API into our domain models;
/// nothing outside the implementation should know which API is behind it.
/// </summary>
public interface IFootballDataProvider
{
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know a match with this id in this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know a team with this id in this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<Squad?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default);

    /// <summary>The same players without photos and market values, for a single request: for where only who they are matters.</summary>
    /// <returns>Null if the provider doesn't know a team with this id in this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<Squad?> GetRosterAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know this league. A league without a table has no groups.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueStandings?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know this league. A competition without leaders has empty lists.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueLeaders?> GetLeagueLeadersAsync(string leagueCode, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueTeams?> GetLeagueTeamsAsync(string leagueCode, CancellationToken cancellationToken = default);

    /// <summary>Every match of the league in the month of <paramref name="from"/> and the month after.</summary>
    /// <returns>Null if the provider doesn't know this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueFixtures?> GetLeagueFixturesAsync(string leagueCode, DateOnly from, CancellationToken cancellationToken = default);

    /// <summary>Every match of the league's current season (the one <paramref name="today"/> is in), played or not.</summary>
    /// <returns>Null if the provider doesn't know this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<LeagueFixtures?> GetLeagueSeasonAsync(string leagueCode, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>The team with its matches, without a coach and a market value: see <see cref="GetTeamExtrasAsync"/>.</summary>
    /// <returns>Null if the provider doesn't know a team with this id in this league.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default);

    /// <summary>What a team's own page shows besides. Best effort: empty if it isn't known, never a failure.</summary>
    Task<TeamExtras?> GetTeamExtrasAsync(TeamProfile team, CancellationToken cancellationToken = default);

    /// <returns>Null if the provider doesn't know a player with this id.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default);

    /// <summary>Who a player is and the club they are at now, without statistics and photo, for a single request.</summary>
    /// <returns>Null if the provider doesn't know a player with this id.</returns>
    /// <exception cref="FootballDataProviderException">The provider could not deliver data.</exception>
    Task<PlayerProfile?> GetPlayerSummaryAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Single failure type for all providers, so callers don't have to catch HTTP- or JSON-specific exceptions.
/// </summary>
public sealed class FootballDataProviderException(string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>
    /// The provider is there and doesn't want to answer us (401, 403, 429): asking again within seconds, as after a
    /// failure, would only make it worse.
    /// </summary>
    public bool IsRefusal =>
        InnerException is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests };
}
