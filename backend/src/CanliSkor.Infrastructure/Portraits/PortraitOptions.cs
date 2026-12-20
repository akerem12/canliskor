namespace CanliSkor.Infrastructure.Portraits;

public sealed class PortraitOptions
{
    public const string SectionName = "Portraits";

    /// <summary>When false, cutout portrait lookups are skipped and existing Transfermarkt photos are kept.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Base URL with trailing slash so relative paths ea-sports-fc/... resolve properly.</summary>
    public string EaBaseUrl { get; set; } = "https://drop-api.ea.com/rating/";

    public string SportsDbBaseUrl { get; set; } = "https://www.thesportsdb.com/api/v1/json/123/";

    public string FotMobSearchBaseUrl { get; set; } = "https://apigw.fotmob.com/";

    public string FotMobImageBaseUrl { get; set; } = "https://images.fotmob.com/";
}
