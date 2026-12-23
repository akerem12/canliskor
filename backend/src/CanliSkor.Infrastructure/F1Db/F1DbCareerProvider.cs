using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CanliSkor.Core.Abstractions;

namespace CanliSkor.Infrastructure.F1Db;

/// <summary>
/// Career statistics from F1DB (https://github.com/f1db/f1db, CC BY 4.0), a dataset published as a file after every
/// race. Jolpica has neither championships by driver nor the fastest laps before 2004. The file is 6 MB, so it is only
/// fetched again when there is a new release. Singleton: it remembers the one it has.
/// </summary>
internal sealed class F1DbCareerProvider(IHttpClientFactory httpClients) : IFormula1CareerProvider
{
    public const string HttpClientName = "f1db";

    /// <summary>Always the latest release.</summary>
    public const string Url = "https://github.com/f1db/f1db/releases/latest/download/f1db-json-splitted.zip";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private volatile Loaded? _loaded;

    public async Task<IFormula1Careers> GetCareersAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var known = _loaded;
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            if (known?.Version is { } version)
            {
                request.Headers.IfNoneMatch.Add(version);
            }

            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
            if (known is not null && response.StatusCode == HttpStatusCode.NotModified)
            {
                return known.Careers;
            }

            response.EnsureSuccessStatusCode();
            await using var file = await response.Content.ReadAsStreamAsync(cancellationToken);
            var careers = await ReadAsync(file, cancellationToken);
            _loaded = new Loaded(careers, response.Headers.ETag);
            return careers;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or JsonException or TaskCanceledException or InvalidDataException or IOException)
        {
            throw new Formula1DataProviderException("Failed to fetch the career statistics from F1DB.", ex);
        }
    }

    private static async Task<F1DbCareers> ReadAsync(Stream file, CancellationToken cancellationToken)
    {
        await using var zip = new ZipArchive(file, ZipArchiveMode.Read);

        async Task<IReadOnlyList<T>> Table<T>(string name)
        {
            var entry = zip.GetEntry($"f1db-{name}.json") ?? throw new InvalidDataException($"F1DB has no '{name}' any more.");
            await using var json = await entry.OpenAsync(cancellationToken);
            var rows = await JsonSerializer.DeserializeAsync<List<T>>(json, JsonOptions, cancellationToken);
            return rows is { Count: > 0 } ? rows : throw new InvalidDataException($"F1DB's '{name}' is empty.");
        }

        return new F1DbCareers(
            await Table<F1DbCountry>("countries"),
            await Table<F1DbDriver>("drivers"),
            await Table<F1DbSeason>("seasons-drivers"),
            await Table<F1DbStanding>("seasons-driver-standings"),
            await Table<F1DbEntry>("seasons-entrants-drivers"),
            await Table<F1DbConstructor>("constructors"),
            await Table<F1DbSeason>("seasons-constructors"),
            await Table<F1DbStanding>("seasons-constructor-standings"));
    }

    private sealed record Loaded(F1DbCareers Careers, EntityTagHeaderValue? Version);
}
