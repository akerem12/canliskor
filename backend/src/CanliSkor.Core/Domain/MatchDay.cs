namespace CanliSkor.Core.Domain;

/// <summary>How much of a day is known, so a day that is still being put together isn't taken for one without matches.</summary>
public enum DayCompleteness
{
    /// <summary>The server has just started (or the day has just begun): some leagues haven't been asked for yet.</summary>
    Loading,

    /// <summary>All leagues have been asked for, but some didn't answer. They are asked again.</summary>
    Partial,

    Complete,
}

/// <param name="Scoreboards">In the configured league order, leagues without matches left out.</param>
/// <param name="MissingLeagues">The codes of the leagues nothing is known about.</param>
/// <param name="Version">Another one whenever anything of this is different.</param>
public sealed record MatchDay(
    DateOnly Date,
    IReadOnlyList<ScoreboardSnapshot> Scoreboards,
    DayCompleteness Completeness,
    IReadOnlyList<string> MissingLeagues,
    string Version);
