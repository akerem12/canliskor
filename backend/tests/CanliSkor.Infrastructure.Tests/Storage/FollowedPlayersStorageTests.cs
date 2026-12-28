using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.Storage;

/// <summary>
/// What subscribers were given later, in both tables, before and after its migration: the players they follow (0005), their
/// quiet hours and hidden scores (0006).
/// </summary>
public class FollowedPlayersStorageTests
{
    private const string Followed = "0005_followed_players";
    private const string DeviceSettings = "0006_device_settings";

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_players_come_back_and_can_be_taken_away_again(bool encrypted)
    {
        await using var database = await MigratedAsync();
        var (store, _) = Store(database, encrypted);
        var browser = Browser(("10", PlayerAlerts.All), ("11", PlayerAlerts.Goal | PlayerAlerts.Best));

        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser));

        var fewer = browser with { Players = new Dictionary<string, PlayerAlerts> { ["11"] = PlayerAlerts.Card } };
        Assert.True(await store.SaveAsync(fewer));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(fewer));
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_the_migration_everything_but_the_players_is_kept(bool encrypted)
    {
        await using var database = await MigratedAsync();
        await Migrator(database).DownAsync(DeviceSettings);
        await Migrator(database).DownAsync(Followed);
        var (store, log) = Store(database, encrypted);
        var browser = Browser(("10", PlayerAlerts.All));

        Assert.True(await store.SaveAsync(browser));

        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser with { Players = new Dictionary<string, PlayerAlerts>() }));
        Assert.Contains("migrate up", log(), StringComparison.Ordinal);
        Assert.DoesNotContain("push.apple.com", log(), StringComparison.Ordinal);

        // From the next save on they are, without a restart.
        await Migrator(database).UpAsync();
        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser));
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Quiet_hours_and_hidden_scores_come_back_and_can_be_taken_away_again(bool encrypted)
    {
        await using var database = await MigratedAsync();
        var (store, _) = Store(database, encrypted);
        var browser = Browser() with { Quiet = new QuietHours(23, 0), HideScores = true };

        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser));

        var neither = browser with { Quiet = null, HideScores = false };
        Assert.True(await store.SaveAsync(neither));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(neither));
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_the_migration_everything_but_the_settings_is_kept(bool encrypted)
    {
        await using var database = await MigratedAsync();
        await Migrator(database).DownAsync(DeviceSettings);
        var (store, log) = Store(database, encrypted);
        var plain = Browser(("10", PlayerAlerts.All));

        // Whoever has none of it isn't worth a word in the log.
        Assert.True(await store.SaveAsync(plain));
        Assert.DoesNotContain("migrate up", log(), StringComparison.Ordinal);

        var browser = plain with { Quiet = new QuietHours(1, 8), HideScores = true };
        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(plain));
        Assert.Contains("migrate up", log(), StringComparison.Ordinal);

        await Migrator(database).UpAsync();
        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser));
    }

    [PostgresFact]
    public async Task Whoever_moves_to_the_encrypted_table_takes_all_of_it_along()
    {
        await using var database = await MigratedAsync();
        var browser = Browser(("10", PlayerAlerts.Goal)) with { Quiet = new QuietHours(1, 8), HideScores = true };
        await Store(database, encrypted: false).Store.SaveAsync(browser);

        Assert.Single((await Store(database, encrypted: true).Store.LoadAllAsync())!);

        await database.ScalarAsync("delete from push_subscribers");
        Assert.True(Assert.Single((await Store(database, encrypted: true).Store.LoadAllAsync())!).SameAs(browser));
    }

    [PostgresFact]
    public async Task An_accounts_device_goes_by_the_accounts_players()
    {
        await using var database = await MigratedAsync();
        var (store, _) = Store(database, encrypted: true);
        await store.SaveAsync(Browser(("10", PlayerAlerts.All)) with { Quiet = new QuietHours(1, 8), HideScores = true });
        await database.ScalarAsync("""
            with u as (insert into users (id, email, normalized_email, security_stamp) values (gen_random_uuid(), 'a@b.co', 'A@B.CO', 's') returning id),
                 d as (update devices set user_id = u.id from u)
            insert into user_favorite_players (user_id, player_id, league_code, alerts, muted)
            select u.id, player, 'tur.1', alerts, muted from u, (values ('20', 9, false), ('21', 511, true), ('22', 0, false)) as p (player, alerts, muted)
            """);

        var subscriber = Assert.Single((await store.LoadAllAsync())!);

        var player = Assert.Single(subscriber.Players);
        Assert.Equal(("20", PlayerAlerts.Start | PlayerAlerts.Goal), (player.Key, player.Value));
        // Those stay the device's own.
        Assert.Equal((new QuietHours(1, 8), true), (subscriber.Quiet, subscriber.HideScores));
    }

    private static async Task<TestDatabase> MigratedAsync()
    {
        var database = await TestDatabase.CreateAsync();
        await Migrator(database).UpAsync();
        return database;
    }

    private static DatabaseMigrator Migrator(TestDatabase database) => new(database.DataSource, NullLogger<DatabaseMigrator>.Instance);

    private static (CanliSkor.Core.Abstractions.IPushSubscriberStore Store, Func<string> Log) Store(TestDatabase database, bool encrypted)
    {
        var options = Options.Create(new DatabaseOptions());
        var plainLog = new RecordingLogger<PostgresPushSubscriberStore>();
        var plain = new PostgresPushSubscriberStore(database.DataSource, Migrator(database), options, plainLog);
        if (!encrypted)
        {
            return (plain, () => plainLog.All);
        }

        var log = new RecordingLogger<EncryptedPushSubscriberStore>();
        var key = new DataEncryption(new EncryptionOptions { Key = "a-long-random-text-that-nobody-knows-1" });
        return (new EncryptedPushSubscriberStore(database.DataSource, Migrator(database), key, plain, options, log), () => log.All);
    }

    private static PushSubscriber Browser(params (string Id, PlayerAlerts Alerts)[] players) =>
        new("https://web.push.apple.com/a", "p256dh-key", "auth-key", "tr", new HashSet<string> { "432" }, new HashSet<string>(), true, true)
        {
            Players = players.ToDictionary(player => player.Id, player => player.Alerts),
        };
}
