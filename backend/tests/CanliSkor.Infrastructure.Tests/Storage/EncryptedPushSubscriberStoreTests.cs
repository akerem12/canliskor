using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.Storage;

public class EncryptedPushSubscriberStoreTests
{
    private const string Key = "a-long-random-text-that-nobody-knows-1";
    private const string NewKey = "another-long-random-text-nobody-knows-2";
    private const string Rows = "select string_agg(p::text || d::text, ' ') from push_subscriptions p join devices d on d.id = p.device_id";

    [PostgresFact]
    public async Task A_subscriber_comes_back_whole_and_the_table_shows_no_address()
    {
        await using var database = await MigratedAsync();
        var store = Store(database);
        var browser = Browser("https://web.push.apple.com/a", "432") with { SecretHash = "HASH", MutedMatchIds = new HashSet<string> { "7" }, KickoffReminder = false };
        var phone = Browser("phone-token-123456", "436") with { Channel = PushChannel.Fcm, P256dh = "", Auth = "", DeviceId = "phone-0001" };

        Assert.True(await store.SaveAsync(browser));
        Assert.True(await store.SaveAsync(phone));

        var all = (await Store(database).LoadAllAsync())!;
        Assert.Equal(2, all.Count);
        Assert.True(all.Single(s => s.Id == browser.Id).SameAs(browser));
        Assert.True(all.Single(s => s.Id == phone.Id).SameAs(phone));
        var rows = (string)(await database.ScalarAsync(Rows))!;
        foreach (var secret in new[] { "push.apple.com", "phone-token", "p256dh-key", "auth-key" })
        {
            Assert.DoesNotContain(secret, rows, StringComparison.Ordinal);
        }

        Assert.True(await store.RemoveAsync(browser.Id));
        Assert.True(await store.RemoveAsync(browser.Id));
        Assert.Equal(phone.Id, Assert.Single((await store.LoadAllAsync())!).Id);
        Assert.Equal(1L, await database.ScalarAsync("select count(*) from devices"));
    }

    [PostgresFact]
    public async Task Moving_and_taking_over_an_address_leave_one_row()
    {
        await using var database = await MigratedAsync();
        var store = Store(database);
        var browser = Browser("https://web.push.apple.com/a");
        await store.SaveAsync(browser);
        var moved = browser with { Endpoint = "https://web.push.apple.com/b" };
        Assert.True(await store.SaveAsync(moved));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(moved));

        var other = Browser(moved.Endpoint);
        Assert.True(await store.SaveAsync(other));

        Assert.Equal(other.Id, Assert.Single((await store.LoadAllAsync())!).Id);
        Assert.Equal(1L, await database.ScalarAsync("select count(*) from devices"));
    }

    [PostgresFact]
    public async Task Everybody_from_the_table_before_moves_over_once_and_stays_there_too()
    {
        await using var database = await MigratedAsync();
        var before = Before(database);
        var (kept, gone) = (Browser("https://web.push.apple.com/a", "432") with { SecretHash = "HASH" }, Browser("https://web.push.apple.com/b"));
        await before.SaveAsync(kept);
        await before.SaveAsync(gone);

        var store = Store(database);
        Assert.Equal(2, (await store.LoadAllAsync())!.Count);
        var changed = kept with { TeamIds = new HashSet<string> { "436" } };
        await store.SaveAsync(changed);
        await store.RemoveAsync(gone.Id);

        // The next start copies neither the change away nor the removed one back.
        Assert.True(Assert.Single((await Store(database).LoadAllAsync())!).SameAs(changed));
        // A rollback to the version before still finds who it knew.
        Assert.Equal(kept.Id, Assert.Single((await Before(database).LoadAllAsync())!).Id);
        // Whoever came while it ran is taken along afterwards.
        var late = Browser("https://web.push.apple.com/c");
        await Before(database).SaveAsync(late);
        Assert.Equal(2, (await Store(database).LoadAllAsync())!.Count);
        Assert.Equal(2L, await database.ScalarAsync("select count(*) from push_subscriptions"));
    }

    [PostgresFact]
    public async Task The_key_can_be_changed_and_nobody_is_lost()
    {
        await using var database = await MigratedAsync();
        var browser = Browser("https://web.push.apple.com/a", "432");
        await Store(database).SaveAsync(browser);

        // One start with both, and the old one isn't needed any more.
        Assert.Single((await Store(database, NewKey, Key).LoadAllAsync())!);
        Assert.True(Assert.Single((await Store(database, NewKey).LoadAllAsync())!).SameAs(browser));
    }

    [PostgresFact]
    public async Task With_the_key_lost_nothing_is_deleted_and_a_browser_that_comes_back_gets_its_place()
    {
        await using var database = await MigratedAsync();
        var (one, two) = (Browser("https://web.push.apple.com/a"), Browser("https://web.push.apple.com/b"));
        await Store(database).SaveAsync(one);
        await Store(database).SaveAsync(two);
        var log = new RecordingLogger<EncryptedPushSubscriberStore>();
        var store = Store(database, NewKey, log: log);

        Assert.Empty((await store.LoadAllAsync())!);
        Assert.Contains("2 subscribers can't be read", log.All, StringComparison.Ordinal);
        Assert.Equal(2L, await database.ScalarAsync("select count(*) from push_subscriptions"));

        var again = Browser(one.Endpoint, "432");
        Assert.True(await store.SaveAsync(again));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(again));
        // The other is still there for whoever finds the old key.
        Assert.Equal(2, (await Store(database, NewKey, Key).LoadAllAsync())!.Count);
    }

    /// <summary>A deploy before the migration: everybody goes on being notified.</summary>
    [PostgresFact]
    public async Task Without_the_new_tables_it_reads_the_old_one_and_calls_nothing_stored()
    {
        await using var database = await TestDatabase.CreateAsync();
        var migrator = Migrator(database);
        await migrator.UpAsync();
        await Before(database).SaveAsync(Browser("https://web.push.apple.com/a"));
        await migrator.DownAsync("0006_device_settings");
        await migrator.DownAsync("0005_followed_players");
        await migrator.DownAsync("0004_push_subscriptions");
        await migrator.DownAsync("0003_accounts");
        var log = new RecordingLogger<EncryptedPushSubscriberStore>();
        var store = Store(database, log: log);

        var loaded = Assert.Single((await store.LoadAllAsync())!);

        Assert.False(await store.SaveAsync(loaded));
        Assert.Contains("migrate up", log.All, StringComparison.Ordinal);
        Assert.DoesNotContain("push.apple.com", log.All, StringComparison.Ordinal);
        await migrator.UpAsync();
        Assert.True(await store.SaveAsync(loaded));
    }

    [PostgresFact]
    public async Task A_device_somebody_is_signed_in_on_outlives_its_notifications()
    {
        await using var database = await MigratedAsync();
        var store = Store(database);
        var browser = Browser("https://web.push.apple.com/a");
        await store.SaveAsync(browser);
        await database.ScalarAsync("""
            with u as (insert into users (id, email, normalized_email, security_stamp) values (gen_random_uuid(), 'a@b.co', 'A@B.CO', 's') returning id)
            update devices set user_id = u.id from u
            """);

        await store.RemoveAsync(browser.Id);

        Assert.Equal(0L, await database.ScalarAsync("select count(*) from push_subscriptions"));
        Assert.Equal(1L, await database.ScalarAsync("select count(*) from devices"));
    }

    [PostgresFact]
    public async Task The_registry_comes_through_an_outage_and_a_restart_with_it()
    {
        await using var database = await MigratedAsync();
        using var registry = new PushSubscriberRegistry(Store(database), TimeProvider.System);
        await registry.LoadAsync();
        await database.SetReachableAsync(false);
        var made = await registry.RegisterAsync(Browser("https://web.push.apple.com/a", "432"));
        Assert.Equal(PushStorage.Pending, made.Storage);

        await database.SetReachableAsync(true);
        Assert.True(await registry.FlushPendingAsync());

        using var restarted = new PushSubscriberRegistry(Store(database), TimeProvider.System);
        Assert.Equal(1, await restarted.LoadAsync());
        Assert.Equal(PushStorage.Stored, await restarted.RemoveAsync(made.Id, made.Secret));
        Assert.Equal(0L, await database.ScalarAsync("select count(*) from devices"));
    }

    private static async Task<TestDatabase> MigratedAsync()
    {
        var database = await TestDatabase.CreateAsync();
        await Migrator(database).UpAsync();
        return database;
    }

    private static DatabaseMigrator Migrator(TestDatabase database) => new(database.DataSource, NullLogger<DatabaseMigrator>.Instance);

    private static PostgresPushSubscriberStore Before(TestDatabase database) =>
        new(database.DataSource, Migrator(database), Options.Create(new DatabaseOptions()), NullLogger<PostgresPushSubscriberStore>.Instance);

    private static EncryptedPushSubscriberStore Store(
        TestDatabase database, string key = Key, string? previousKey = null, RecordingLogger<EncryptedPushSubscriberStore>? log = null) =>
        new(database.DataSource, Migrator(database), new DataEncryption(new EncryptionOptions { Key = key, PreviousKeys = previousKey is null ? [] : [previousKey] }),
            Before(database), Options.Create(new DatabaseOptions()), log ?? new());

    private static PushSubscriber Browser(string endpoint, params string[] teamIds) =>
        new(endpoint, "p256dh-key", "auth-key", "tr", new HashSet<string>(teamIds), new HashSet<string>(), true, true);
}
