using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Expected goals of each shot. The provider has them apart from the match, a request per shot, so they are only asked for
/// when somebody looks at a match's analysis.
/// </summary>
public interface IExpectedGoalsSource
{
    /// <summary>
    /// Waits a few seconds, at most. What comes later is there for the next request. Best effort: shots whose value isn't
    /// known go without, it is never estimated.
    /// </summary>
    Task<MatchTimeline> AddAsync(Match match, MatchTimeline timeline, CancellationToken cancellationToken = default);
}
