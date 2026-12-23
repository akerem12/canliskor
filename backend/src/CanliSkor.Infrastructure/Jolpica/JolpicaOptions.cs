using System.ComponentModel.DataAnnotations;

namespace CanliSkor.Infrastructure.Jolpica;

public sealed class JolpicaOptions
{
    public const string SectionName = "Jolpica";

    [Required, Url]
    public string BaseUrl { get; set; } = "https://api.jolpi.ca/ergast/f1/";

    /// <summary>The API asks every app for a name and version of its own, "Name/1.0", so it can tell them apart.</summary>
    [Required, RegularExpression(@"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")]
    public string UserAgent { get; set; } = "LiveScoresApp/1.0";

    /// <summary>The API allows 500 an hour for each address, which other apps on the same host may share.</summary>
    [Range(1, 500)]
    public int MaxRequestsPerHour { get; set; } = 400;
}
