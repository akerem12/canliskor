using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Infrastructure.Tests.Storage;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>Bringing over what a browser had without an account: once, all of it or nothing, and nothing lost unsaid.</summary>
public class TransferTests
{
    private const string Ada = "ada@example.org";
    private static readonly DateTimeOffset Kickoff = new(2026, 10, 9, 20, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task The_same_transfer_gets_the_same_answer_even_when_the_day_is_another()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada, remember: true);
        var transfer = Transfer(matches: [Match("77", "watch"), Match("5", "watch", Kickoff.AddDays(-3))]);

        var first = await ImportAsync(browser, transfer);
        // By then the first match is over as well, and one that was brought over has been taken out again.
        await browser.SendAsync(HttpMethod.Delete, "/api/me/favorites/teams/432");
        site.Time.Advance(TimeSpan.FromDays(3));
        var second = await ImportAsync(browser, transfer);

        Assert.Equal(first, second);
        Assert.Equal([("match", "5", "match_over")], Rejected(first));
        // Taken out stays out.
        Assert.Equal(["436"], await TeamsAsync(browser));
    }

    [PostgresFact]
    public async Task Sent_twice_at_once_it_counts_once()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var (one, other) = (Transfer(), Transfer());

        var answers = await Task.WhenAll(
            ImportAsync(browser, one), ImportAsync(browser, one), ImportAsync(browser, one), ImportAsync(browser, other), ImportAsync(browser, other));

        Assert.Equal(["432", "436"], (await TeamsAsync(browser)).Order());
        Assert.Equal(2L, await site.Database.ScalarAsync("select count(*) from data_imports"));
        Assert.Equal((answers[0], answers[0], answers[3]), (answers[1], answers[2], answers[4]));
        // Of the two tabs one brought both teams, the other none that were new.
        Assert.Equal([0, 2], new[] { Added(answers[0], "Teams"), Added(answers[3], "Teams") }.Order());
    }

    [PostgresFact]
    public async Task What_the_account_has_stays_and_a_mute_wins_on_either_side()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        await browser.SendAsync(HttpMethod.Patch, "/api/me/preferences", new { theme = "light" });
        await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/teams/436", new { leagueCode = "eng.1" });
        foreach (var (id, preference) in new[] { ("1", "watch"), ("2", "mute") })
        {
            await browser.SendAsync(HttpMethod.Put, $"/api/me/matches/{id}/preference", new { leagueCode = "tur.1", kickoff = Kickoff, preference });
        }

        await ImportAsync(browser, Transfer(
            matches: [Match("1", "mute"), Match("2", "watch"), Match("3", "watch"), Match("3", "mute"), Match("4", "watch"), Match("4", "watch")],
            preferences: new { theme = "dark", language = "tr", showOdds = true }));

        var own = await browser.ReadAsync("/api/me/bootstrap");
        Assert.Equal(
            ["1 mute", "2 mute", "3 mute", "4 watch"],
            own.GetProperty("matches").EnumerateArray().Select(m => $"{Text(m, "matchId")} {Text(m, "preference")}"));
        Assert.Equal(["432 tur.1", "436 eng.1"], own.GetProperty("favorites").GetProperty("teams").EnumerateArray().Select(t => $"{Text(t, "teamId")} {Text(t, "leagueCode")}").Order());
        var preferences = own.GetProperty("preferences");
        Assert.Equal(("light", "tr", true), (Text(preferences, "theme"), Text(preferences, "language"), preferences.GetProperty("showOdds").GetBoolean()));
    }

    [PostgresFact]
    public async Task What_does_not_fit_is_named()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MaxFavoriteTeams", "3"));
        var browser = await site.SignedInAsync(Ada);
        await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/teams/1", new { leagueCode = "tur.1" });

        var answer = await ImportAsync(browser, Transfer(teams: ["1", "2", "3", "4", "5"]));

        Assert.Equal(["1", "2", "3"], (await TeamsAsync(browser)).Order());
        Assert.Equal(2, Added(answer, "Teams"));
        Assert.Equal([("team", "4", "too_many"), ("team", "5", "too_many")], Rejected(answer).Order());
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "too_many"),
            await browser.PostAsync("/api/me/import", Transfer(teams: [.. Enumerable.Range(1, 7).Select(i => $"{i}")])).AnswerAsync());
    }

    /// <summary>Whatever goes wrong halfway, nothing of it is there, and the same transfer still works afterwards.</summary>
    [PostgresFact]
    public async Task One_that_fails_halfway_leaves_nothing_and_can_be_sent_again()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var transfer = Transfer(matches: [Match("77", "watch")], preferences: new { theme = "light" });
        // The very last thing a transfer writes.
        await site.Database.ScalarAsync("alter table data_imports add constraint broken check (payload_hash = '')");

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "unavailable"), await browser.PostAsync("/api/me/import", transfer).AnswerAsync());
        Assert.Equal(0L, await site.Database.ScalarAsync(
            "select (select count(*) from user_favorite_teams) + (select count(*) from user_match_preferences) + (select count(*) from user_preferences) + (select count(*) from data_imports)"));

        await site.Database.ScalarAsync("alter table data_imports drop constraint broken");
        Assert.Equal(2, Added(await ImportAsync(browser, transfer), "Teams"));
    }

    [PostgresFact]
    public async Task The_same_id_for_two_accounts_is_two_transfers()
    {
        await using var site = await AccountSite.StartAsync();
        var (ada, bob) = (await site.SignedInAsync(Ada), await site.SignedInAsync("bob@example.org"));
        var transfer = Transfer();

        await ImportAsync(ada, transfer);

        Assert.Empty(await TeamsAsync(bob));
        Assert.Equal(2, Added(await ImportAsync(bob, transfer), "Teams"));
        Assert.NotEqual(Text((await ada.ReadAsync("/api/me")), "key"), Text((await bob.ReadAsync("/api/me")), "key"));
        Assert.Equal(Text((await ada.ReadAsync("/api/me")), "key"), Text((await ada.ReadAsync("/api/auth/session")).GetProperty("user"), "key"));
    }

    private static JsonElement Transfer(string[]? teams = null, object[]? matches = null, object? preferences = null) => JsonSerializer.SerializeToElement(new
    {
        importId = Guid.NewGuid(),
        teams = (teams ?? ["432", "436"]).Select(id => new { teamId = id, leagueCode = "tur.1" }),
        leagues = Array.Empty<string>(),
        matches = matches ?? [],
        preferences,
    });

    private static object Match(string id, string preference, DateTimeOffset? kickoff = null) =>
        new { matchId = id, leagueCode = "tur.1", kickoff = kickoff ?? Kickoff, preference };

    private static async Task<string> ImportAsync(Browser browser, JsonElement transfer)
    {
        using var response = await browser.PostAsync("/api/me/import", transfer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static int Added(string answer, string kind) =>
        JsonSerializer.Deserialize<JsonElement>(answer).GetProperty("added").GetProperty(JsonNamingPolicy.CamelCase.ConvertName(kind)).GetInt32();

    private static List<(string?, string?, string?)> Rejected(string answer) =>
        [.. JsonSerializer.Deserialize<JsonElement>(answer).GetProperty("rejected").EnumerateArray().Select(r => (Text(r, "kind"), Text(r, "id"), Text(r, "reason")))];

    private static async Task<List<string?>> TeamsAsync(Browser browser) =>
        [.. (await browser.ReadAsync("/api/me/favorites")).GetProperty("teams").EnumerateArray().Select(t => Text(t, "teamId"))];

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();
}
