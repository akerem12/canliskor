namespace CanliSkor.Infrastructure.Transfermarkt;

public sealed class TransfermarktOptions
{
    public const string SectionName = "Transfermarkt";

    /// <summary>When false, all enrichment calls are skipped and pure ESPN data is returned.</summary>
    public bool Enabled { get; set; } = true;

    public string ApiBaseUrl { get; set; } = "https://tmapi-alpha.transfermarkt.technology/";

    public string WebBaseUrl { get; set; } = "https://www.transfermarkt.com/";
}
