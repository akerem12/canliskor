using System.Collections.Concurrent;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Expected goals from ESPN's Core API: one small request per shot, each shot once, however many people are looking. ESPN
/// goes over its shots after the match, so they are asked for once more after the final whistle and once some time later.
/// Singleton.
/// </summary>
internal sealed partial class EspnExpectedGoals(
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<EspnExpectedGoals> logger) : IExpectedGoalsSource, IDisposable
{
    public const string HttpClientName = "EspnShots";

    /// <summary>How long a request waits.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    /// <summary>Until a shot that had no value is asked for again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    /// <summary>Some competitions have no expected goals at all. As long as none has turned up, only this many shots are asked for at a time.</summary>
    public const int Samples = 3;

    /// <summary>After the kickoff: from then on nothing is corrected any more.</summary>
    public static readonly TimeSpan SettledAfter = TimeSpan.FromHours(3);

    private const int MaxConcurrentRequests = 6;
    private const int MaxConcurrentLoads = 2;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);
    private static readonly Dictionary<string, double> NoValues = [];

    private readonly ExpiringMap<string, Known> _known = new(capacity: 200, timeProvider);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _loading = new();
    private readonly SemaphoreSlim _loads = new(MaxConcurrentLoads, MaxConcurrentLoads);
    private readonly CancellationTokenSource _stopping = new();

    public async Task<MatchTimeline> AddAsync(Match match, MatchTimeline timeline, CancellationToken cancellationToken = default)
    {
        var key = $"{match.LeagueCode}/{match.Id}";
        var shots = timeline.Actions.Where(action => action.IsShot).Select(action => action.Id).OfType<string>().ToList();
        if (Wanted(key, match, shots).Count > 0)
        {
            var load = _loading.GetOrAdd(key, _ => new Lazy<Task>(() => Task.Run(() => LoadAsync(key, match, shots), CancellationToken.None))).Value;
            try
            {
                await load.WaitAsync(MaxWait, timeProvider, cancellationToken);
            }
            catch (TimeoutException)
            {
                // It goes on loading.
            }
        }

        return _known.TryGet(key, out var known) && known.Values.Count > 0
            ? timeline with { Actions = [.. timeline.Actions.Select(a => a.Id is { } id && known.Values.TryGetValue(id, out var value) ? a with { ExpectedGoals = value } : a)] }
            : timeline;
    }

    /// <returns>The shots to ask for now.</returns>
    private List<string> Wanted(string key, Match match, List<string> shots)
    {
        if (!_known.TryGet(key, out var known))
        {
            return Sample(shots);
        }

        if (known.Phase != PhaseOf(match))
        {
            return known.Values.Count > 0 ? shots : Sample(shots);
        }

        var isDue = timeProvider.GetUtcNow() - known.LoadedAt >= RetryAfter;
        if (known.Values.Count == 0)
        {
            return isDue ? Sample(shots) : [];
        }

        return shots.Where(id => !known.Values.ContainsKey(id) && (isDue || !known.Asked.Contains(id))).ToList();
    }

    private Phase PhaseOf(Match match) =>
        match.Status.IsInPlay() ? Phase.InPlay
        : timeProvider.GetUtcNow() - match.KickoffUtc < SettledAfter ? Phase.JustOver
        : Phase.Settled;

    private static List<string> Sample(List<string> shots) => shots.TakeLast(Samples).ToList();

    /// <summary>Never fails.</summary>
    private async Task LoadAsync(string key, Match match, List<string> shots)
    {
        try
        {
            await _loads.WaitAsync(_stopping.Token);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                timeout.CancelAfter(LoadTimeout);

                await LoadAsync(key, match, Wanted(key, match, shots), timeout.Token);
                // The samples had values: now for the others.
                await LoadAsync(key, match, Wanted(key, match, shots), timeout.Token);
            }
            finally
            {
                _loads.Release();
            }
        }
        catch (Exception ex)
        {
            if (!_stopping.IsCancellationRequested)
            {
                LogLoadFailed(ex, match.Id);
            }
        }
        finally
        {
            _loading.TryRemove(key, out _);
        }
    }

    private async Task LoadAsync(string key, Match match, List<string> shots, CancellationToken cancellationToken)
    {
        if (shots.Count == 0)
        {
            return;
        }

        var league = Uri.EscapeDataString(match.LeagueCode);
        var matchId = Uri.EscapeDataString(match.Id);
        var client = httpClientFactory.CreateClient(HttpClientName);
        var found = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(
            shots,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentRequests, CancellationToken = cancellationToken },
            async (id, ct) =>
            {
                if (await AskAsync(client, $"leagues/{league}/events/{matchId}/competitions/{matchId}/plays/{Uri.EscapeDataString(id)}", ct) is { } value)
                {
                    found[id] = value;
                }
            });

        _known.TryGet(key, out var before);
        _known.Set(
            key,
            new Known(
                // Newer ones replace older ones; what couldn't be had this time is kept from the last.
                (before?.Values ?? NoValues).Where(entry => !found.ContainsKey(entry.Key)).Concat(found).ToDictionary(StringComparer.Ordinal),
                new HashSet<string>([.. before?.Asked ?? new HashSet<string>(), .. shots], StringComparer.Ordinal),
                PhaseOf(match),
                timeProvider.GetUtcNow()),
            KeepFor);
    }

    private static async Task<double?> AskAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(path, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            // 0 stands for "none": even a hopeless shot has a little.
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("expectedGoals", out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.GetDouble() is > 0 and <= 1 and var expected
                    ? expected
                    : null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <param name="Asked">The shots asked for so far, with or without a value.</param>
    private sealed record Known(IReadOnlyDictionary<string, double> Values, IReadOnlySet<string> Asked, Phase Phase, DateTimeOffset LoadedAt);

    private enum Phase
    {
        InPlay,
        JustOver,
        Settled,
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the expected goals of match {MatchId} failed; its analysis goes without")]
    private partial void LogLoadFailed(Exception exception, string matchId);
}
