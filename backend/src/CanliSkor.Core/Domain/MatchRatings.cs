namespace CanliSkor.Core.Domain;

/// <summary>How well the players did in one match, all by one source: ratings of different sources are never mixed.</summary>
/// <param name="UpdatedAtUtc">When we got them, or worked them out. A source of its own doesn't say when it last did.</param>
/// <param name="IsFinal">Looked at again some time after the match, so they aren't expected to change any more.</param>
/// <param name="ByPlayer">By our own player id. Whoever can't be told for certain, or didn't play, is left out.</param>
/// <param name="BestPlayerId">Man of the match, see <see cref="Services.BestPlayer"/>. Null if there is none.</param>
/// <param name="IsThin">Too few of those who played are rated for these to go before ratings of our own.</param>
public sealed record MatchRatings(
    string LeagueCode,
    string MatchId,
    RatingSource Source,
    DateTimeOffset UpdatedAtUtc,
    bool IsFinal,
    IReadOnlyDictionary<string, PlayerRating> ByPlayer,
    string? BestPlayerId = null,
    bool IsThin = false)
{
    public bool HasAny => ByPlayer.Values.Any(player => player.Value is not null);
}

/// <summary>Why nobody in a match that has begun has a rating.</summary>
public enum NoRatingsReason
{
    /// <summary>So early in a match any number would be a guess.</summary>
    TooEarly,

    /// <summary>The players' statistics are being loaded.</summary>
    Loading,

    /// <summary>Nobody has the statistics it takes, as yet or at all.</summary>
    NoStatistics,
}

public enum RatingSource
{
    ApiFootball,

    /// <summary>Our own: <see cref="Services.CanliSkorRating"/>.</summary>
    CanliSkor,
}

/// <param name="Value">1 to 10. Null if too little is known about the player for one.</param>
/// <param name="History">What it was before, oldest first, as far as we were looking; the last point is the present value.</param>
/// <param name="Parts">What our own rating is made of, or for a player without one what their goals and cards would count.
/// Null for the ratings of others, who don't say how they come about.</param>
/// <param name="Stats">Numbers that came along with somebody else's rating. Only the detailed (nullable) ones are used.</param>
public sealed record PlayerRating(
    decimal? Value,
    IReadOnlyList<RatingPoint> History,
    IReadOnlyList<RatingPart>? Parts = null,
    PlayerMatchStats? Stats = null);

/// <param name="Minute">Match minute from which the player had this rating.</param>
public readonly record struct RatingPoint(int Minute, decimal Value);

/// <param name="Value">What it adds to the rating, or takes from it.</param>
public sealed record RatingPart(RatingPartKind Kind, decimal Value);

/// <summary>Declared in display order.</summary>
public enum RatingPartKind
{
    /// <summary>Goals, assists, own goals and missed penalties.</summary>
    Goals,

    /// <summary>Shots that weren't goals, chances created and missed, dribbles.</summary>
    Chances,
    Passing,

    /// <summary>Tackles, interceptions, blocks, clearances, recoveries and duels.</summary>
    Defending,
    Goalkeeping,

    /// <summary>Goals the team conceded, or didn't, with the player on the pitch.</summary>
    GoalsConceded,

    /// <summary>Cards, fouls, offsides and penalties given away.</summary>
    Discipline,
}
