using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Infrastructure.Tests.Storage;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>What belongs to an account, and that it never belongs to another.</summary>
public class OwnDataTests
{
    private const string Ada = "ada@example.org";
    private const string Bob = "bob@example.org";
    private static readonly DateTimeOffset Kickoff = new(2026, 10, 9, 20, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Everything_under_me_needs_somebody_who_is_signed_in()
    {
        await using var site = await AccountSite.StartAsync();
        var stranger = site.Browser();
        var invented = site.Browser();
        invented.Session = new string('a', 43);

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, "/api/me", null), (HttpMethod.Get, "/api/me/bootstrap", null), (HttpMethod.Get, "/api/me/favorites", null),
            (HttpMethod.Get, "/api/me/sessions", null), (HttpMethod.Get, "/api/me/devices", null), (HttpMethod.Get, "/api/me/export", null),
            (HttpMethod.Patch, "/api/me/preferences", new { theme = "dark" }),
            (HttpMethod.Put, "/api/me/favorites/leagues/tur.1", null), (HttpMethod.Delete, "/api/me/favorites/teams/432", null),
            (HttpMethod.Post, "/api/me/import", new { importId = Guid.NewGuid() }),
            (HttpMethod.Delete, "/api/me", new { password = AccountSite.Password }),
            (HttpMethod.Post, "/api/auth/logout-all", null), (HttpMethod.Get, "/api/auth/csrf", null),
            (HttpMethod.Post, "/api/auth/change-password", new { currentPassword = "a", newPassword = "b" }),
        })
        {
            Assert.Equal((HttpStatusCode.Unauthorized, "signed_out"), await stranger.SendAsync(method, path, body).AnswerAsync());
            invented.Session ??= new string('a', 43);
            Assert.Equal((HttpStatusCode.Unauthorized, "signed_out"), await invented.SendAsync(method, path, body).AnswerAsync());
            Assert.Null(invented.Session); // The browser is told to forget it.
        }
    }

    [PostgresFact]
    public async Task Favourites_matches_and_preferences_come_back_as_they_were_left()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(browser, "favorites/teams/432", new { leagueCode = "tur.1" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(browser, "favorites/teams/432", new { leagueCode = "tur.1" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(browser, "favorites/leagues/tur.1")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(browser, "matches/77/preference", new { leagueCode = "tur.1", kickoff = Kickoff, preference = "mute" })).Status);
        using (var changed = await browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", new { theme = "dark", language = "tr" }))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }

        site.Restart();
        var all = await browser.ReadAsync("/api/me/bootstrap");

        Assert.Equal(Ada, all.GetProperty("user").GetProperty("email").GetString());
        // The name comes from the data source, never from the page.
        var team = Assert.Single(all.GetProperty("favorites").GetProperty("teams").EnumerateArray());
        Assert.Equal(("432", "tur.1", "Galatasaray"), (Text(team, "teamId"), Text(team, "leagueCode"), Text(team, "name")));
        Assert.Equal("tur.1", Text(Assert.Single(all.GetProperty("favorites").GetProperty("leagues").EnumerateArray()), "code"));
        var match = Assert.Single(all.GetProperty("matches").EnumerateArray());
        Assert.Equal(("77", "mute"), (Text(match, "matchId"), Text(match, "preference")));
        Assert.Equal(("dark", "tr"), (Text(all.GetProperty("preferences"), "theme"), Text(all.GetProperty("preferences"), "language")));

        foreach (var path in new[] { "favorites/teams/432", "favorites/leagues/tur.1", "matches/77/preference", "matches/77/preference" })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Delete, $"/api/me/{path}").AnswerAsync()).Status);
        }

        var empty = await browser.ReadAsync("/api/me/bootstrap");
        Assert.Equal(0, empty.GetProperty("favorites").GetProperty("teams").GetArrayLength() + empty.GetProperty("matches").GetArrayLength());
    }

    [PostgresFact]
    public async Task Choosing_what_is_chosen_already_writes_nothing()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        var first = await ChooseAsync(new { theme = "dark" });
        site.Time.Advance(TimeSpan.FromMinutes(1));
        var again = await ChooseAsync(new { theme = "dark", version = first });
        var withoutVersion = await ChooseAsync(new { theme = "dark" });
        await using var written = site.Database.DataSource.CreateCommand("select count(*) from user_preferences where updated_at > $1");
        written.Parameters.Add(new() { Value = site.Time.GetUtcNow().AddSeconds(-30) });

        Assert.Equal((first, first), (again, withoutVersion));
        Assert.Equal(0L, await written.ExecuteScalarAsync());
        Assert.Equal(first + 1, await ChooseAsync(new { theme = "light", version = first }));

        async Task<int> ChooseAsync(object choice)
        {
            using var answer = await browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", choice);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
        }
    }

    [PostgresTheory]
    [InlineData("favorites/teams/abc", """{"leagueCode":"tur.1"}""", "invalid_team")]
    [InlineData("favorites/teams/432", """{"leagueCode":"nope.1"}""", "unknown_league")]
    [InlineData("favorites/teams/432", "{}", "unknown_league")]
    [InlineData("favorites/leagues/nope.1", "{}", "unknown_league")]
    [InlineData("matches/x%27/preference", """{"leagueCode":"tur.1","kickoff":"2026-10-09T20:00:00Z","preference":"mute"}""", "invalid_match")]
    [InlineData("matches/77/preference", """{"leagueCode":"tur.1","kickoff":"2026-10-09T20:00:00Z","preference":"shout"}""", "invalid_preference")]
    [InlineData("matches/77/preference", """{"leagueCode":"tur.1","preference":"mute"}""", "invalid_kickoff")]
    [InlineData("matches/77/preference", """{"leagueCode":"tur.1","kickoff":"2036-10-09T20:00:00Z","preference":"mute"}""", "invalid_kickoff")]
    [InlineData("matches/77/preference", """{"leagueCode":"tur.1","kickoff":"2026-10-07T20:00:00Z","preference":"mute"}""", "match_over")]
    public async Task What_makes_no_sense_is_not_stored(string path, string body, string code)
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        var answer = await PutAsync(browser, path, JsonSerializer.Deserialize<JsonElement>(body));

        Assert.Equal((HttpStatusCode.BadRequest, code), answer);
        Assert.Equal(0L, await site.Database.ScalarAsync(
            "select (select count(*) from user_favorite_teams) + (select count(*) from user_favorite_leagues) + (select count(*) from user_match_preferences)"));
    }

    [PostgresFact]
    public async Task There_is_a_most_of_everything_also_for_requests_sent_at_once()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MaxFavoriteTeams", "3"));
        var browser = await site.SignedInAsync(Ada);

        var answers = await Task.WhenAll(Enumerable.Range(1, 9).Select(id => PutAsync(browser, $"favorites/teams/{id}", new { leagueCode = "tur.1" })));

        Assert.Equal(3, answers.Count(a => a.Status == HttpStatusCode.NoContent));
        Assert.Equal(6, answers.Count(a => a == (HttpStatusCode.UnprocessableEntity, "too_many")));
        using var tooLong = await browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", new { theme = new string('x', 20_000) });
        Assert.Contains(tooLong.StatusCode, new[] { HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.BadRequest });
    }

    [PostgresFact]
    public async Task A_change_based_on_something_older_is_refused()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var version = (await browser.ReadAsync("/api/me/bootstrap")).GetProperty("preferences").GetProperty("version").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(new { theme = "dark", version })).Status);
        Assert.Equal((HttpStatusCode.Conflict, "changed_elsewhere"), await ChangeAsync(new { theme = "light", version }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_theme"), await ChangeAsync(new { theme = "pink" }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_language"), await ChangeAsync(new { language = "xx" }));
        Assert.Equal("dark", Text((await browser.ReadAsync("/api/me/bootstrap")).GetProperty("preferences"), "theme"));

        Task<(HttpStatusCode Status, string? Code)> ChangeAsync(object change) => browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", change).AnswerAsync();
    }

    [PostgresFact]
    public async Task Two_people_never_see_or_change_each_others_things()
    {
        await using var site = await AccountSite.StartAsync();
        var (ada, bob) = (await site.SignedInAsync(Ada), await site.SignedInAsync(Bob));
        await PutAsync(ada, "favorites/teams/432", new { leagueCode = "tur.1" });
        await PutAsync(ada, "matches/77/preference", new { leagueCode = "tur.1", kickoff = Kickoff, preference = "watch" });
        var adasSession = (await ada.ReadAsync("/api/me/sessions"))[0];

        Assert.Equal(0, (await bob.ReadAsync("/api/me/favorites")).GetProperty("teams").GetArrayLength());
        Assert.Equal(1, (await bob.ReadAsync("/api/me/sessions")).GetArrayLength());
        Assert.DoesNotContain(Ada, (await bob.ReadAsync("/api/me/export")).GetRawText(), StringComparison.Ordinal);

        // Naming somebody else's session or device is like naming none.
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Delete, $"/api/me/sessions/{Text(adasSession, "id")}").AnswerAsync()).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Delete, $"/api/me/devices/{Text(adasSession, "deviceId")}").AnswerAsync()).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Delete, $"/api/me/devices/{Guid.NewGuid()}").AnswerAsync()).Status);
        await bob.SendAsync(HttpMethod.Delete, "/api/me/favorites/teams/432");
        await bob.SendAsync(HttpMethod.Delete, "/api/me/matches/77/preference");

        // Nor does an account's id in the address or the body get anybody anywhere.
        var adasId = await site.Database.ScalarAsync($"select id from users where email = '{Ada}'");
        await bob.SendAsync(HttpMethod.Put, $"/api/me/favorites/leagues/tur.1?userId={adasId}", new { userId = adasId });
        // Nor one's own token with another's session.
        bob.Session = ada.Session;
        Assert.Equal((HttpStatusCode.Forbidden, "csrf"), await bob.SendAsync(HttpMethod.Delete, "/api/me/favorites/teams/432").AnswerAsync());

        var favorites = await ada.ReadAsync("/api/me/favorites");
        Assert.Equal((1, 0), (favorites.GetProperty("teams").GetArrayLength(), favorites.GetProperty("leagues").GetArrayLength()));
        Assert.Equal(1, (await ada.ReadAsync("/api/me/bootstrap")).GetProperty("matches").GetArrayLength());
    }

    [PostgresFact]
    public async Task One_session_can_be_ended_from_another()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada);

        var sessions = (await phone.ReadAsync("/api/me/sessions")).EnumerateArray().ToList();
        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, session => Assert.Equal("iPhone · Safari", Text(session, "deviceName")));
        var other = sessions.Single(session => !session.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await phone.SendAsync(HttpMethod.Delete, $"/api/me/sessions/{Text(other, "id")}").AnswerAsync()).Status);

        Assert.False(await laptop.IsSignedInAsync());
        Assert.True(await phone.IsSignedInAsync());
    }

    [PostgresFact]
    public async Task A_transfer_counts_once_and_says_what_it_left_out()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        await PutAsync(browser, "favorites/teams/432", new { leagueCode = "tur.1" });
        var importId = Guid.NewGuid();
        object Transfer(string theme) => new
        {
            importId,
            teams = new object?[] { new { teamId = "432", leagueCode = "tur.1" }, new { teamId = "436", leagueCode = "tur.1" }, new { teamId = "7", leagueCode = "gone.1" }, null },
            leagues = new[] { "tur.1", "nope" },
            matches = new object[]
            {
                new { matchId = "77", leagueCode = "tur.1", kickoff = Kickoff, preference = "watch" },
                new { matchId = "12", leagueCode = "tur.1", kickoff = Kickoff.AddDays(-30), preference = "mute" },
            },
            preferences = new { theme },
        };

        var (first, second) = (await ImportAsync(Transfer("dark")), await ImportAsync(Transfer("dark")));

        Assert.Equal(first.GetRawText(), second.GetRawText());
        Assert.Equal(4, first.GetProperty("rejected").GetArrayLength());
        var own = await browser.ReadAsync("/api/me/bootstrap");
        Assert.Equal(["432", "436"], own.GetProperty("favorites").GetProperty("teams").EnumerateArray().Select(t => Text(t, "teamId")!).Order());
        Assert.Equal(1, own.GetProperty("matches").GetArrayLength());
        Assert.Equal(1L, await site.Database.ScalarAsync("select count(*) from data_imports"));
        Assert.Equal((HttpStatusCode.Conflict, "import_id_reused"), await browser.PostAsync("/api/me/import", Transfer("light")).AnswerAsync());

        async Task<JsonElement> ImportAsync(object body)
        {
            using var response = await browser.PostAsync("/api/me/import", body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        }
    }

    [PostgresFact]
    public async Task The_export_has_everything_but_what_would_open_the_account()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        await PutAsync(browser, "favorites/teams/432", new { leagueCode = "tur.1" });

        using var response = await browser.GetAsync("/api/me/export");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Contains(Ada, text, StringComparison.Ordinal);
        Assert.Contains("\"432\"", text, StringComparison.Ordinal);
        Assert.Contains("iPhone · Safari", text, StringComparison.Ordinal);
        Assert.DoesNotContain("argon2", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(browser.CsrfToken!, text, StringComparison.Ordinal);
        Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Deleting_the_account_takes_the_password_and_leaves_nothing()
    {
        await using var site = await AccountSite.StartAsync();
        var (ada, bob) = (await site.SignedInAsync(Ada), await site.SignedInAsync(Bob));
        var elsewhere = site.Browser();
        await elsewhere.LogInAsync(Ada);
        foreach (var browser in new[] { ada, bob })
        {
            await PutAsync(browser, "favorites/teams/432", new { leagueCode = "tur.1" });
            await browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", new { theme = "dark" });
        }

        Assert.Equal((HttpStatusCode.Forbidden, "wrong_password"), await ada.SendAsync(HttpMethod.Delete, "/api/me", new { password = "not my password" }).AnswerAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await ada.SendAsync(HttpMethod.Delete, "/api/me", new { password = AccountSite.Password }).AnswerAsync()).Status);

        Assert.Null(ada.Session);
        Assert.False(await elsewhere.IsSignedInAsync());
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_credentials"), await site.Browser().LogInAsync(Ada).AnswerAsync());
        foreach (var table in new[] { "users", "user_preferences", "user_sessions", "devices", "user_favorite_teams" })
        {
            var column = table == "users" ? "id" : "user_id";
            Assert.Equal(1L, await site.Database.ScalarAsync($"select count(distinct {column}) from {table}"));
        }

        Assert.True(await bob.IsSignedInAsync());
        // And the address is free again.
        await site.SignedInAsync(Ada, site.Browser());
    }

    private static Task<(HttpStatusCode Status, string? Code)> PutAsync(Browser browser, string path, object? body = null) =>
        browser.SendAsync(HttpMethod.Put, $"/api/me/{path}", body).AnswerAsync();

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();
}
