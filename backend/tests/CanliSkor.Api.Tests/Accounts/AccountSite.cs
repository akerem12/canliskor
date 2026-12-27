using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using CanliSkor.Api.Security;
using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure.Storage;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>The whole server on a database of its own, with a mail service that only remembers.</summary>
internal sealed partial class AccountSite : IAsyncDisposable
{
    public const string Password = "correct horse battery";

    private AccountSite(TestDatabase database) => Database = database;

    public TestDatabase Database { get; }

    public Mailbox Mails { get; } = new();

    public LogLines Log { get; } = new();

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 10, 9, 18, 0, 0, TimeSpan.Zero));

    public Factory Server { get; private set; } = null!;

    public static async Task<AccountSite> StartAsync(params (string Key, string Value)[] settings)
    {
        var database = await TestDatabase.CreateAsync();
        await new DatabaseMigrator(database.DataSource, NullLogger<DatabaseMigrator>.Instance).UpAsync();
        var site = new AccountSite(database);
        site.Restart(settings);
        return site;
    }

    /// <summary>What a deploy does: a new process, the same database.</summary>
    public void Restart(params (string Key, string Value)[] settings)
    {
        Server?.Dispose();
        Server = new Factory(this, Database.Url, settings);
    }

    public Browser Browser(string? peer = null) => new(this, "https://scores.test", peer);

    /// <summary>The Android app: its pages come from the phone itself.</summary>
    public Browser App() => new(this, "https://localhost", null);

    /// <summary>A browser in which somebody has registered, confirmed the address and is signed in.</summary>
    public async Task<Browser> SignedInAsync(string email, Browser? browser = null, bool remember = false)
    {
        browser ??= Browser();
        // Mails go out after the answer: without counting, a second registration could pick up the first one's used link.
        var mailsBefore = Mails.All.Count(mail => mail.To == email);
        using var registered = await browser.PostAsync("/api/auth/register", new { email, password = Password, language = "en" });
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        var link = await Mails.LinkForAsync(email, mailsBefore + 1);
        using var verified = await browser.PostAsync("/api/auth/verify-email", new { token = link, password = Password, remember });
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        return browser;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await Database.DisposeAsync();
    }

    internal sealed class Factory(AccountSite site, string databaseUrl, (string Key, string Value)[] settings) : MatchEndpointsTests.Factory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("DATABASE_URL", databaseUrl);
            builder.UseSetting("Encryption:Key", "a-key-that-only-tests-ever-use-0001");
            builder.UseSetting("Accounts:SiteUrl", "https://scores.test");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureLogging(logging => logging.AddProvider(site.Log));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(site.Time);
                services.AddSingleton<IEmailSender>(site.Mails);
            });
        }
    }

    internal sealed partial class Mailbox : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _all = new();

        public bool IsConfigured { get; set; } = true;

        public IReadOnlyCollection<EmailMessage> All => _all;

        public Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            _all.Enqueue(message);
            return Task.FromResult(EmailOutcome.Sent);
        }

        public async Task<EmailMessage> LastForAsync(string email, int count = 1)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                if (_all.Where(mail => mail.To == email).ToList() is var mails && mails.Count >= count)
                {
                    return mails[^1];
                }

                await Task.Delay(10);
            }

            throw new TimeoutException($"There are only {_all.Count(mail => mail.To == email)} mails for {email}.");
        }

        /// <summary>The secret in the last mail's link.</summary>
        public async Task<string> LinkForAsync(string email, int count = 1) =>
            Token().Match((await LastForAsync(email, count)).Text) is { Success: true } match
                ? match.Groups[1].Value
                : throw new InvalidOperationException("There is no link in the mail.");

        [GeneratedRegex("#token=([A-Za-z0-9_-]{43})")]
        private static partial Regex Token();
    }

    internal sealed class LogLines : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string All => string.Join('\n', _lines);

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}

/// <summary>Keeps what a browser would: the cookie and, in the page's memory, the token for changes. Or the app's session.</summary>
internal sealed class Browser(AccountSite site, string origin, string? peer)
{
    private readonly string _peer = peer ?? TestPeer.Someone();
    private readonly bool _isApp = origin == "https://localhost";

    public string? Session { get; set; }

    public string? CsrfToken { get; set; }

    /// <summary>Sent with every request, such as the secret of a push subscription.</summary>
    public Dictionary<string, string> Headers { get; } = [];

    /// <summary>The Set-Cookie line of the last answer that had one.</summary>
    public string? SetCookie { get; private set; }

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null) => SendAsync(HttpMethod.Post, path, body);

    public async Task<JsonElement> ReadAsync(string path)
    {
        using var response = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public async Task<bool> IsSignedInAsync() => (await ReadAsync("/api/auth/session")).GetProperty("user").ValueKind == JsonValueKind.Object;

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? sentOrigin = null)
    {
        using var client = site.Server.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://scores.test"), HandleCookies = false, AllowAutoRedirect = false,
        });
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add(TestPeer.Header, _peer);
        request.Headers.Add("User-Agent", _isApp
            ? "Mozilla/5.0 (Linux; Android 16; Pixel 9 Build/X; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/143.0 Mobile Safari/537.36"
            : "Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/19.0 Mobile/15E148 Safari/604.1");
        if (method != HttpMethod.Get || _isApp)
        {
            request.Headers.Add("Origin", sentOrigin ?? origin);
        }

        if (Session is not null)
        {
            request.Headers.Add(_isApp ? "Authorization" : "Cookie", _isApp ? $"Bearer {Session}" : $"{SessionAccess.CookieName}={Session}");
        }

        if (CsrfToken is not null)
        {
            request.Headers.Add("X-CSRF-Token", CsrfToken);
        }

        foreach (var (name, value) in Headers)
        {
            request.Headers.Add(name, value);
        }

        var response = await client.SendAsync(request);
        await RememberAsync(response);
        return response;
    }

    private async Task RememberAsync(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            SetCookie = Assert.Single(cookies);
            var value = SetCookie.Split(';')[0].Split('=', 2)[1];
            Session = value.Length == 0 ? null : value;
        }

        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            // As text: reading it as a stream would leave nothing for the test itself.
            var answer = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            if (answer.ValueKind == JsonValueKind.Object)
            {
                if (answer.TryGetProperty("csrfToken", out var csrf) && csrf.ValueKind == JsonValueKind.String)
                {
                    CsrfToken = csrf.GetString();
                }

                if (_isApp && answer.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.String)
                {
                    Session = token.GetString();
                }
            }
        }
    }
}

internal static class Answers
{
    public static object Registration(string email) => new { email, password = AccountSite.Password, language = "en" };

    public static Task<HttpResponseMessage> LogInAsync(this Browser browser, string email, string password = AccountSite.Password, bool remember = false) =>
        browser.PostAsync("/api/auth/login", new { email, password, remember });

    public static Task<HttpResponseMessage> VerifyAsync(this Browser browser, string token, string password = AccountSite.Password) =>
        browser.PostAsync("/api/auth/verify-email", new { token, password });

    /// <summary>The status and the code the page goes by.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> AnswerAsync(this Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        if (response.IsSuccessStatusCode)
        {
            return (response.StatusCode, null);
        }

        var text = await response.Content.ReadAsStringAsync();
        var code = text.Length > 0 && JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var value) ? value.GetString() : null;
        return (response.StatusCode, code);
    }
}
