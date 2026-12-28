using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>The players an account follows, from any of its devices.</summary>
public class FavoritePlayerTests
{
    private const string Ada = "ada@example.org";
    private const string Bob = "bob@example.org";

    [PostgresFact]
    public async Task What_was_chosen_for_a_player_is_there_on_the_next_device()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);

        await SetAsync(phone, "9", new { leagueCode = "tur.1" });
        await SetAsync(phone, "10", new { leagueCode = "tur.1", alerts = new[] { "goal", "assist", "something-new" }, muted = true });
        await SetAsync(phone, "9", new { leagueCode = "tur.1", alerts = Array.Empty<string>() });
        site.Restart();
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada);

        var players = await PlayersAsync(laptop);
        Assert.Equal(["10 [goal,assist] muted", "9 []"], players);

        Assert.Equal(HttpStatusCode.NoContent, (await laptop.SendAsync(HttpMethod.Delete, "/api/me/favorites/players/10").AnswerAsync()).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.SendAsync(HttpMethod.Delete, "/api/me/favorites/players/10").AnswerAsync()).Status);
        Assert.Equal(["9 []"], await PlayersAsync(phone));
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Names_come_from_the_data_source_and_the_list_does_not_wait_for_them(bool hasRatings)
    {
        await using var site = await AccountSite.StartAsync(("PlayerRatings:Own", hasRatings.ToString()));
        var browser = await site.SignedInAsync(Ada);
        await SetAsync(browser, "9", new { leagueCode = "tur.1", name = "<b>Somebody</b>" });

        var before = Assert.Single((await browser.ReadAsync("/api/me/favorites")).GetProperty("players").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("name").ValueKind);

        using var asked = await browser.PostAsync("/api/players", new { players = new[] { new { playerId = "9", leagueCode = "tur.1" }, new { playerId = "404", leagueCode = "tur.1" } } });
        var known = await asked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Icardi", Assert.Single(known.GetProperty("players").EnumerateArray()).GetProperty("name").GetString());
        // Without any, the notifications about them can't be chosen.
        Assert.Equal(hasRatings, known.GetProperty("ratings").GetBoolean());

        var after = Assert.Single((await browser.ReadAsync("/api/me/favorites")).GetProperty("players").EnumerateArray());
        Assert.Equal(("Icardi", "Galatasaray"), (after.GetProperty("name").GetString(), after.GetProperty("team").GetProperty("name").GetString()));
    }

    [PostgresTheory]
    [InlineData("abc", """{"leagueCode":"tur.1"}""", "invalid_player")]
    [InlineData("9", """{"leagueCode":"nope.1"}""", "unknown_league")]
    [InlineData("9", "{}", "unknown_league")]
    public async Task What_makes_no_sense_is_not_stored(string id, string body, string code)
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        Assert.Equal((HttpStatusCode.BadRequest, code),
            await browser.SendAsync(HttpMethod.Put, $"/api/me/favorites/players/{id}", JsonSerializer.Deserialize<JsonElement>(body)).AnswerAsync());

        Assert.Equal(0L, await site.Database.ScalarAsync("select count(*) from user_favorite_players"));
    }

    [PostgresFact]
    public async Task There_is_a_most_of_them_also_at_once_and_nobody_reaches_anybody_elses()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MaxFavoritePlayers", "3"));
        var (ada, bob) = (await site.SignedInAsync(Ada), await site.SignedInAsync(Bob));

        var answers = await Task.WhenAll(Enumerable.Range(1, 9).Select(id =>
            ada.SendAsync(HttpMethod.Put, $"/api/me/favorites/players/{id}", new { leagueCode = "tur.1" }).AnswerAsync()));

        Assert.Equal(3, answers.Count(answer => answer.Status == HttpStatusCode.NoContent));
        Assert.Equal(6, answers.Count(answer => answer == (HttpStatusCode.UnprocessableEntity, "too_many")));
        var kept = await PlayersAsync(ada);
        // Whoever is there already can still be changed.
        var one = kept[0].Split(' ')[0];
        await SetAsync(ada, one, new { leagueCode = "tur.1", muted = true });

        Assert.Empty(await PlayersAsync(bob));
        await bob.SendAsync(HttpMethod.Delete, $"/api/me/favorites/players/{one}");
        Assert.Equal(3, (await PlayersAsync(ada)).Count);
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.Browser().SendAsync(HttpMethod.Put, "/api/me/favorites/players/9", new { leagueCode = "tur.1" }).AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Every_device_of_the_account_is_notified_about_them_and_a_muted_one_not()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var id = await AccountNotificationTests.LinkedAsync(phone, "phone");
        await SetAsync(phone, "9", new { leagueCode = "tur.1", alerts = new[] { "goal" } });
        await SetAsync(phone, "10", new { leagueCode = "tur.1", muted = true });

        Assert.Equal(PlayerAlerts.Goal, Assert.Single(Subscriber().Players).Value);
        site.Restart();
        await site.Server.Services.GetRequiredService<PushSubscriberRegistry>().WaitUntilLoadedAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(PlayerAlerts.Goal, Assert.Single(Subscriber().Players).Value);

        await SetAsync(phone, "10", new { leagueCode = "tur.1", muted = false });
        Assert.Equal(["10", "9"], Subscriber().Players.Keys.Order());

        PushSubscriber Subscriber() => site.Server.Services.GetRequiredService<PushSubscriberRegistry>().All().Single(subscriber => subscriber.Id == id);
    }

    [PostgresFact]
    public async Task A_browsers_players_are_taken_over_and_what_the_account_has_stays()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MaxFavoritePlayers", "3"));
        var browser = await site.SignedInAsync(Ada);
        await SetAsync(browser, "9", new { leagueCode = "tur.1", alerts = new[] { "goal" } });
        var transfer = new
        {
            importId = Guid.NewGuid(),
            players = new object?[]
            {
                new { playerId = "9", leagueCode = "tur.1", alerts = new[] { "card" } },
                new { playerId = "10", leagueCode = "tur.1", alerts = new[] { "start", "off" }, muted = true },
                new { playerId = "11", leagueCode = "gone.1" }, null, new { playerId = "12", leagueCode = "tur.1" }, new { playerId = "13", leagueCode = "tur.1" },
            },
        };

        var (first, second) = (await ImportAsync(), await ImportAsync());

        Assert.Equal(first, second);
        var result = JsonSerializer.Deserialize<JsonElement>(first);
        Assert.Equal(2, result.GetProperty("added").GetProperty("players").GetInt32());
        Assert.Equal(["player  invalid_player", "player 11 unknown_league", "player 13 too_many"],
            result.GetProperty("rejected").EnumerateArray().Select(r => $"{r.GetProperty("kind").GetString()} {r.GetProperty("id").GetString()} {r.GetProperty("reason").GetString()}").Order());
        Assert.Equal(["10 [start,off] muted", "12 [start,bench,on,goal,assist,card,off,rating,best]", "9 [goal]"], await PlayersAsync(browser));

        async Task<string> ImportAsync()
        {
            using var response = await browser.PostAsync("/api/me/import", transfer);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
    }

    [PostgresFact]
    public async Task They_are_in_the_export_and_go_with_the_account()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        await SetAsync(browser, "9", new { leagueCode = "tur.1", alerts = new[] { "goal", "best" } });

        var player = Assert.Single((await browser.ReadAsync("/api/me/export")).GetProperty("favoritePlayers").EnumerateArray());
        Assert.Equal("""{"playerId":"9","leagueCode":"tur.1","alerts":["goal","best"],"muted":false}""", JsonSerializer.Serialize(player));

        await browser.SendAsync(HttpMethod.Delete, "/api/me", new { password = AccountSite.Password });
        Assert.Equal(0L, await site.Database.ScalarAsync("select count(*) from user_favorite_players"));
    }

    /// <summary>A deploy before the migration: accounts go on as before, only players can't be followed yet.</summary>
    [PostgresFact]
    public async Task Without_the_migration_the_rest_of_the_account_works()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var migrator = new DatabaseMigrator(site.Database.DataSource, NullLogger<DatabaseMigrator>.Instance);
        await migrator.DownAsync("0006_device_settings");
        await migrator.DownAsync("0005_followed_players");
        site.Restart();

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/teams/432", new { leagueCode = "tur.1" }).AnswerAsync()).Status);
        Assert.Equal(1, (await browser.ReadAsync("/api/me/bootstrap")).GetProperty("favorites").GetProperty("teams").GetArrayLength());
        using var import = await browser.PostAsync("/api/me/import", new { importId = Guid.NewGuid(), teams = new[] { new { teamId = "436", leagueCode = "tur.1" } } });
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/players/9", new { leagueCode = "tur.1" }).AnswerAsync()).Status);
    }

    private static async Task SetAsync(Browser browser, string id, object body) =>
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Put, $"/api/me/favorites/players/{id}", body).AnswerAsync()).Status);

    private static async Task<List<string>> PlayersAsync(Browser browser) =>
        [.. (await browser.ReadAsync("/api/me/bootstrap")).GetProperty("favorites").GetProperty("players").EnumerateArray()
            .Select(player => $"{player.GetProperty("playerId").GetString()} [{string.Join(',', player.GetProperty("alerts").EnumerateArray())}]{(player.GetProperty("muted").GetBoolean() ? " muted" : "")}")
            .Order(StringComparer.Ordinal)];
}
