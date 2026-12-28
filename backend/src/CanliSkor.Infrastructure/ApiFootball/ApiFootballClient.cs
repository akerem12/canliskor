using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <param name="WasSent">False if the quota held the request back: nothing was asked, so it can be tried again any time.</param>
/// <param name="Value">Null without a usable answer.</param>
internal readonly record struct ApiAnswer<T>(bool WasSent, T? Value)
    where T : class;

/// <summary>
/// Asks API-Football, one request at a time, and only what <see cref="ApiFootballQuota"/> allows. Whatever goes wrong
/// ends here: the caller gets no value, the quota learns what it means for the next requests, and the log says what
/// kind of failure it was, never what the answer or its headers said.
/// </summary>
internal sealed partial class ApiFootballClient(
    IHttpClientFactory clients, ApiFootballQuota quota, TimeProvider timeProvider, ILogger<ApiFootballClient> logger) : IDisposable
{
    public const string HttpClientName = "ApiFootball";

    /// <summary>Where the site has no time of its own to offer.</summary>
    private static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan PauseWithoutCount = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <summary>Asks how many of today's requests are used; that request itself doesn't count.</summary>
    /// <returns>Whether the count is known now.</returns>
    public async Task<bool> AskForCountAsync(CancellationToken cancellationToken)
    {
        if (!quota.TryTakeForCount())
        {
            return false;
        }

        if (await SendAsync("status", ApiFootballAnswers.Count, cancellationToken) is not { } count)
        {
            quota.PauseFor(PauseWithoutCount);
            return false;
        }

        quota.Learn(count.Used, count.Limit);
        LogCount(count.Used, count.Limit);
        return true;
    }

    /// <summary>
    /// The matches of the leagues we know on one day. The free plan has no list for one league of the present season, but it
    /// has everybody's matches of yesterday, today and tomorrow, whatever their state.
    /// </summary>
    /// <param name="date">The day in UTC.</param>
    /// <param name="keep">How many of today's requests must be left for something more important.</param>
    public Task<ApiAnswer<IReadOnlyList<ApiFixture>>> GetFixturesAsync(DateOnly date, int keep, CancellationToken cancellationToken) =>
        AskAsync(
            string.Create(CultureInfo.InvariantCulture, $"fixtures?date={date:yyyy-MM-dd}"),
            root => (IReadOnlyList<ApiFixture>?)ApiFootballAnswers.Fixtures(root)?.Where(fixture => ApiFootballOptions.LeagueIds.Values.Contains(fixture.LeagueId)).ToList(),
            keep,
            cancellationToken);

    /// <summary>Both teams' players with their ratings so far.</summary>
    /// <param name="keep">How many of today's requests must be left for something more important.</param>
    public Task<ApiAnswer<IReadOnlyList<ApiTeamPlayers>>> GetPlayersAsync(int fixtureId, int keep, CancellationToken cancellationToken) =>
        AskAsync(string.Create(CultureInfo.InvariantCulture, $"fixtures/players?fixture={fixtureId}"), ApiFootballAnswers.Players, keep, cancellationToken);

    public void Dispose() => _oneAtATime.Dispose();

    private async Task<ApiAnswer<T>> AskAsync<T>(string path, Func<JsonElement, T?> read, int keep, CancellationToken cancellationToken)
        where T : class =>
        quota.TryTake(keep) ? new(true, await SendAsync(path, read, cancellationToken)) : new(false, null);

    private async Task<T?> SendAsync<T>(string path, Func<JsonElement, T?> read, CancellationToken cancellationToken)
        where T : class
    {
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            using var response = await clients.CreateClient(HttpClientName).GetAsync(path, cancellationToken);
            quota.Learn(Header(response, "x-ratelimit-requests-remaining"), Header(response, "x-ratelimit-remaining"));
            if (!response.IsSuccessStatusCode)
            {
                Take(response);
                LogProblem($"status {(int)response.StatusCode}");
                return null;
            }

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
            var complaint = ApiFootballAnswers.Complaint(json.RootElement);
            if (complaint != ApiComplaint.None)
            {
                Take(complaint);
                LogProblem($"the answer is an error ({complaint})");
                return null;
            }

            var value = read(json.RootElement);
            if (value is null)
            {
                LogProblem("the answer lacks what was asked for");
            }

            return value;
        }
        catch (JsonException)
        {
            // Without the exception: it quotes the answer.
            LogProblem("the answer can't be read");
        }
        catch (HttpRequestException ex)
        {
            LogProblem($"no connection ({ex.HttpRequestError})");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogProblem("no answer in time");
        }
        finally
        {
            _oneAtATime.Release();
        }

        return null;
    }

    private void Take(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            quota.Refused();
        }
        else if (response.StatusCode == HttpStatusCode.TooManyRequests || response.Headers.RetryAfter is not null)
        {
            var retryAfter = response.Headers.RetryAfter;
            var wait = retryAfter?.Delta ?? retryAfter?.Date - timeProvider.GetUtcNow() ?? DefaultPause;
            quota.PauseFor(wait > DefaultPause ? wait : DefaultPause);
        }
    }

    private void Take(ApiComplaint complaint)
    {
        switch (complaint)
        {
            case ApiComplaint.Refused:
                quota.Refused();
                break;
            case ApiComplaint.DayUsedUp:
                quota.UsedUp();
                break;
            case ApiComplaint.TooFast:
                quota.PauseFor(DefaultPause);
                break;
        }
    }

    private static int? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    [LoggerMessage(Level = LogLevel.Information, Message = "API-Football: {Used} of today's {Limit} requests are used")]
    private partial void LogCount(int used, int limit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "API-Football gave no player ratings: {Problem}. Everything else carries on")]
    private partial void LogProblem(string problem);
}
