using System.Globalization;
using System.Net;
using System.Text.Json;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

/// <summary>
/// API-Football as it behaves, without a network: counts requests by day and minute, tells the count in its headers and
/// sends errors with status 200. All matches and players are made up.
/// </summary>
internal sealed class FakeApiFootball(TimeProvider timeProvider) : HttpMessageHandler
{
    private readonly Queue<DateTimeOffset> _lastMinute = new();
    private DateOnly _day;

    public sealed record Request(string PathAndQuery, string Host, string Scheme, HttpMethod Method, string? Key);

    public List<Request> Requests { get; } = [];

    /// <summary>What counts against the day: everything but the question for the count.</summary>
    public IEnumerable<string> Counted => Requests.Select(request => request.PathAndQuery).Where(path => path != "/status");

    public IEnumerable<string> Players => Counted.Where(path => path.StartsWith("/fixtures/players", StringComparison.Ordinal));

    public IEnumerable<string> Lists => Counted.Where(path => path.StartsWith("/fixtures?date", StringComparison.Ordinal));

    public int Limit { get; set; } = 100;

    public int Used { get; set; }

    public int MostInAMinute { get; private set; }

    /// <summary>The site's matches of all days. It lists those of the day asked for, and only yesterday's to tomorrow's.</summary>
    public List<object> Fixtures { get; } = [];

    /// <summary>The teams' players, by match.</summary>
    public Dictionary<int, object[]> Teams { get; } = [];

    /// <summary>Answers instead of the site; null leaves it to the site.</summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>>? Instead { get; set; }

    public static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };

    public static object Error(string kind) => new { get = "x", errors = new Dictionary<string, string> { [kind] = "Text of the provider's, personal@example.org" }, results = 0, response = Array.Empty<object>() };

    public static object Fixture(
        int id, (int Id, string Name) home, (int Id, string Name) away, DateTimeOffset kickoff, string status = "1H", int league = 203, int season = 2026) => new
        {
            fixture = new { id, date = kickoff.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), status = new { @short = status, elapsed = 20 } },
            league = new { id = league, season },
            teams = new { home = new { id = home.Id, name = home.Name }, away = new { id = away.Id, name = away.Name } },
        };

    public static object Team(int id, params object[] players) => new { team = new { id, name = "x", update = "1970-01-01T00:00:00+00:00" }, players };

    /// <param name="minutes">Null for whoever stayed on the bench.</param>
    public static object Player(int id, string name, int? number, object? rating, int? minutes = 45) => new
    {
        player = new { id, name },
        statistics = new[] { new { games = new { minutes, number, position = "M", rating, captain = false, substitute = false }, passes = new { total = 20, accuracy = "18" } } },
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add(new Request(
            uri.PathAndQuery, uri.Host, uri.Scheme, request.Method, request.Headers.TryGetValues("x-apisports-key", out var keys) ? string.Join(',', keys) : null));

        List<object> listed = [];
        var now = timeProvider.GetUtcNow();
        if (DateOnly.FromDateTime(now.UtcDateTime) is var today && today != _day)
        {
            Used = _day == default ? Used : 0;
            _day = today;
        }

        _lastMinute.Enqueue(now);
        while (now - _lastMinute.Peek() >= TimeSpan.FromMinutes(1))
        {
            _lastMinute.Dequeue();
        }

        MostInAMinute = Math.Max(MostInAMinute, _lastMinute.Count);
        if (Instead is not null && await Instead(request, cancellationToken) is { } other)
        {
            other.RequestMessage = request;
            return other;
        }

        if (uri.AbsolutePath != "/status" && ++Used > Limit)
        {
            return Json(Error("requests"));
        }

        if (uri.AbsolutePath == "/fixtures")
        {
            var date = DateOnly.ParseExact(uri.Query.Split('=')[1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (Math.Abs(date.DayNumber - today.DayNumber) > 1)
            {
                return Json(Error("plan"));
            }

            listed = Fixtures.Where(fixture => JsonSerializer.SerializeToElement(fixture).GetProperty("fixture").GetProperty("date").GetDateTimeOffset().UtcDateTime is var kickoff
                && DateOnly.FromDateTime(kickoff) == date).ToList();
        }

        object? response = uri.AbsolutePath switch
        {
            "/status" => new
            {
                account = new { firstname = "Personal", lastname = "Name", email = "personal@example.org" },
                subscription = new { plan = "Free", active = true },
                requests = new { current = Used, limit_day = Limit },
            },
            "/fixtures" => listed,
            "/fixtures/players" => Teams.GetValueOrDefault(int.Parse(uri.Query.Split('=')[1], CultureInfo.InvariantCulture), []),
            _ => null,
        };
        var answer = Json(new { get = "x", errors = Array.Empty<object>(), results = 1, response });
        answer.Headers.Add("x-ratelimit-requests-remaining", (Limit - Used).ToString(CultureInfo.InvariantCulture));
        answer.Headers.Add("x-ratelimit-remaining", (10 - _lastMinute.Count).ToString(CultureInfo.InvariantCulture));
        return answer;
    }
}
