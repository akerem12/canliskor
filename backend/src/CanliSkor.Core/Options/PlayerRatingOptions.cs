namespace CanliSkor.Core.Options;

public sealed class PlayerRatingOptions
{
    public const string SectionName = "PlayerRatings";

    /// <summary>
    /// Whether our own rating (<see cref="Services.CanliSkorRating"/>) is shown for matches without anybody else's. It is
    /// experimental and says so wherever it is shown. Asks nobody for anything more than a match page needs anyway.
    /// </summary>
    public bool Own { get; set; } = true;
}
