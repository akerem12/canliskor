using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Jolpica;

/// <summary>
/// The only class that talks to Jolpica-F1 (https://github.com/jolpica/jolpica-f1), the successor of the Ergast API.
/// Its HTTP client, with the pace and the pause after failures, is set up in DependencyInjection.
/// </summary>
internal sealed class JolpicaFormula1DataProvider(IHttpClientFactory httpClients) : IFormula1DataProvider
{
    public const string HttpClientName = "jolpica";

    /// <summary>The most the API gives at a time. Only the drivers of 1952 and 1953 need a second page.</summary>
    private const int PageSize = 100;

    private const int MaxPages = 5;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<int>> GetSeasonsAsync(CancellationToken cancellationToken = default)
    {
        var seasons = await GetAsync("seasons", JolpicaMapper.Seasons, cancellationToken);
        return seasons.Count > 0 ? seasons : throw new Formula1DataProviderException("Jolpica returned no seasons.");
    }

    public Task<IReadOnlyList<F1Race>> GetRacesAsync(int season, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/races"), JolpicaMapper.Races, cancellationToken);

    public Task<IReadOnlyList<F1Winner>> GetWinnersAsync(int season, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/results/1"), JolpicaMapper.Winners, cancellationToken);

    public Task<IReadOnlyList<F1Result>> GetRaceResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/{round}/results"), JolpicaMapper.Results, cancellationToken);

    public Task<IReadOnlyList<F1Result>> GetSprintResultsAsync(int season, int round, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/{round}/sprint"), JolpicaMapper.Results, cancellationToken);

    public Task<IReadOnlyList<F1DriverStanding>> GetDriverStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/driverstandings"), JolpicaMapper.DriverStandings, cancellationToken);

    public Task<IReadOnlyList<F1ConstructorStanding>> GetConstructorStandingsAsync(int season, CancellationToken cancellationToken = default) =>
        GetAsync(Path($"{season}/constructorstandings"), JolpicaMapper.ConstructorStandings, cancellationToken);

    public Task<IReadOnlyList<F1Driver>> GetDriverAsync(string id, CancellationToken cancellationToken = default) =>
        GetAsync($"drivers/{Uri.EscapeDataString(id)}", JolpicaMapper.Drivers, cancellationToken);

    public Task<IReadOnlyList<F1Constructor>> GetConstructorAsync(string id, CancellationToken cancellationToken = default) =>
        GetAsync($"constructors/{Uri.EscapeDataString(id)}", JolpicaMapper.Constructors, cancellationToken);

    private static string Path(FormattableString path) => path.ToString(CultureInfo.InvariantCulture);

    /// <summary>Everything under a path, page by page. All of it or an exception: half a table would look like a whole one.</summary>
    private async Task<IReadOnlyList<T>> GetAsync<T>(string path, Func<JolpicaData, IReadOnlyList<T>> map, CancellationToken cancellationToken)
    {
        var client = httpClients.CreateClient(HttpClientName);
        var items = new List<T>();
        for (var page = 0; page < MaxPages; page++)
        {
            var offset = page * PageSize;
            var data = await GetPageAsync(client, $"{path}.json?limit={PageSize}&offset={offset}", cancellationToken);
            items.AddRange(map(data));
            if (!int.TryParse(data.Total, NumberStyles.None, CultureInfo.InvariantCulture, out var total) || offset + PageSize >= total)
            {
                break;
            }
        }

        return items;
    }

    private static async Task<JolpicaData> GetPageAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.GetFromJsonAsync<JolpicaResponse>(url, JsonOptions, cancellationToken);
            return response?.Data ?? throw new Formula1DataProviderException($"Jolpica returned nothing for '{url}'.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            throw new Formula1DataProviderException($"Failed to fetch '{url}' from Jolpica.", ex);
        }
    }
}
