using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CanliSkor.Infrastructure.Tests.Storage;

/// <summary>Migrations and the subscriber table on a real PostgreSQL.</summary>
public class PostgresStorageTests
{
    private const string Ownership = "0002_push_ownership";

    // What the version before migrations ran on its table, word for word.
    private const string OldTable = """
        create table if not exists push_subscribers (
            endpoint         text primary key,
            p256dh           text not null,
            auth             text not null,
            language         text not null,
            team_ids         text[] not null,
            match_ids        text[] not null,
            kickoff_reminder boolean not null,
            lineup_alerts    boolean not null,
            updated_at       timestamptz not null default now(),
            channel          text not null default 'Web'
        );
        alter table push_subscribers add column if not exists channel text not null default 'Web';
        alter table push_subscribers add column if not exists device_id text;
        alter table push_subscribers add column if not exists muted_match_ids text[] not null default '{}';
        """;

    private const string OldUpsert = """
        insert into push_subscribers (endpoint, p256dh, auth, language, team_ids, match_ids, kickoff_reminder, lineup_alerts, channel, device_id, muted_match_ids)
        values ('https://web.push.apple.com/old', 'p256dh', 'auth', 'tr', '{432}', '{}', true, true, 'Web', 'phone-0001', '{}')
        on conflict (endpoint) do update set
            p256dh = excluded.p256dh, auth = excluded.auth, language = excluded.language,
            team_ids = excluded.team_ids, match_ids = excluded.match_ids,
            kickoff_reminder = excluded.kickoff_reminder, lineup_alerts = excluded.lineup_alerts,
            channel = excluded.channel, device_id = excluded.device_id,
            muted_match_ids = excluded.muted_match_ids, updated_at = now()
        """;

    [PostgresFact]
    public async Task A_new_database_gets_every_table_and_a_second_time_changes_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var migrator = Migrator(database);

        Assert.Equal(DatabaseMigrator.All, await migrator.UpAsync());
        Assert.Empty(await migrator.UpAsync());
        Assert.Equal(DatabaseMigrator.All, (await migrator.AppliedAsync()).Order());

        Assert.Empty((await Store(database).LoadAllAsync())!);
    }

    [PostgresFact]
    public async Task Servers_starting_together_do_not_get_in_each_others_way()
    {
        await using var database = await TestDatabase.CreateAsync();

        var applied = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Migrator(database).UpAsync()));

        Assert.Equal(DatabaseMigrator.All, applied.SelectMany(names => names).Order());
    }

    [PostgresFact]
    public async Task Subscribers_from_before_keep_everything_and_get_an_id()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.ScalarAsync(OldTable + OldUpsert);

        await Migrator(database).UpAsync();
        var before = Assert.Single((await Store(database).LoadAllAsync())!);
        var again = Assert.Single((await Store(database).LoadAllAsync())!);

        Assert.Equal(("tr", "phone-0001", null), (before.Language, before.DeviceId, before.SecretHash));
        Assert.Equal(["432"], before.TeamIds);
        Assert.Equal(before.Id, again.Id);
    }

    /// <summary>A rollback of the code without one of the database, and forward again.</summary>
    [PostgresFact]
    public async Task The_version_before_works_on_the_new_table_and_loses_nobody()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.ScalarAsync(OldTable + OldUpsert);
        await Migrator(database).UpAsync();
        var store = Store(database);
        var claimed = Assert.Single((await store.LoadAllAsync())!) with { SecretHash = "HASH" };
        Assert.True(await store.SaveAsync(claimed));

        // The old version starts, changes this one and adds another.
        await database.ScalarAsync(OldTable + OldUpsert.Replace("'{432}'", "'{432,436}'", StringComparison.Ordinal));
        await database.ScalarAsync(OldUpsert.Replace("/old", "/added-by-old", StringComparison.Ordinal));

        var all = (await Store(database).LoadAllAsync())!;
        Assert.Equal(2, all.Count);
        var kept = all.Single(s => s.Id == claimed.Id);
        Assert.Equal("HASH", kept.SecretHash);
        Assert.Equal(["432", "436"], kept.TeamIds.Order());
        Assert.NotEqual(Guid.Empty, all.Single(s => s.Id != claimed.Id).Id);
    }

    [PostgresFact]
    public async Task Ownership_can_be_taken_back_and_put_in_again_without_losing_a_subscriber()
    {
        await using var database = await TestDatabase.CreateAsync();
        var migrator = Migrator(database);
        await migrator.UpAsync();
        await Store(database).SaveAsync(Browser("https://web.push.apple.com/a", teamIds: ["432"]));

        await DownToOwnershipAsync();
        await migrator.DownAsync(Ownership);
        Assert.DoesNotContain(Ownership, await migrator.AppliedAsync());
        Assert.Equal(1L, await database.ScalarAsync("select count(*) from push_subscribers"));

        Assert.Equal(DatabaseMigrator.All.Skip(1), await migrator.UpAsync());
        Assert.Equal(["432"], Assert.Single((await Store(database).LoadAllAsync())!).TeamIds);

        // The table itself is never dropped, and only the latest can go.
        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.DownAsync("0001_push_subscribers"));
        await DownToOwnershipAsync();
        await migrator.DownAsync(Ownership);
        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.DownAsync("0001_push_subscribers"));
        Assert.Equal(1L, await database.ScalarAsync("select count(*) from push_subscribers"));

        async Task DownToOwnershipAsync()
        {
            foreach (var name in DatabaseMigrator.All.Skip(2).Reverse())
            {
                await migrator.DownAsync(name);
            }
        }
    }

    [PostgresFact]
    public async Task Before_the_migration_everyone_is_still_notified_and_a_change_is_not_called_stored()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.ScalarAsync(OldTable + OldUpsert);
        var log = new RecordingLogger<PostgresPushSubscriberStore>();
        var store = Store(database, log);

        var loaded = Assert.Single((await store.LoadAllAsync())!);

        Assert.Equal("https://web.push.apple.com/old", loaded.Endpoint);
        Assert.False(await store.SaveAsync(loaded));
        Assert.Contains("migrate up", log.All);
        Assert.DoesNotContain("web.push.apple.com", log.All);
    }

    /// <summary>A deploy first and the migration by hand afterwards: the running server read the table without ids.</summary>
    [PostgresFact]
    public async Task Whoever_was_loaded_before_the_migration_can_be_removed_after_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        await database.ScalarAsync(OldTable + OldUpsert);
        var store = Store(database);
        var loaded = Assert.Single((await store.LoadAllAsync())!);
        Assert.Equal(loaded.Id, Assert.Single((await store.LoadAllAsync())!).Id);
        Assert.False(await store.RemoveAsync(loaded.Id));

        await Migrator(database).UpAsync();

        Assert.True(await store.RemoveAsync(loaded.Id));
        Assert.Equal(0L, await database.ScalarAsync("select count(*) from push_subscribers"));
    }

    [PostgresFact]
    public async Task Migrating_at_the_start_happens_only_if_it_is_asked_for()
    {
        await using var database = await TestDatabase.CreateAsync();

        Assert.Null(await Store(database).LoadAllAsync());
        Assert.Equal(false, await database.ScalarAsync("select to_regclass('push_subscribers') is not null"));

        Assert.Empty((await Store(database, migrateOnStart: true).LoadAllAsync())!);
    }

    [PostgresFact]
    public async Task A_subscriber_is_stored_moved_and_removed()
    {
        await using var database = await TestDatabase.CreateAsync();
        await Migrator(database).UpAsync();
        var store = Store(database);
        var browser = Browser("https://web.push.apple.com/a", teamIds: ["432"]) with { SecretHash = "HASH", MutedMatchIds = new HashSet<string> { "7" } };

        Assert.True(await store.SaveAsync(browser));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(browser));

        var moved = browser with { Endpoint = "https://web.push.apple.com/b" };
        Assert.True(await store.SaveAsync(moved));
        Assert.True(Assert.Single((await store.LoadAllAsync())!).SameAs(moved));

        // Another browser takes the address over: the row is that one's now.
        var other = Browser(moved.Endpoint);
        Assert.True(await store.SaveAsync(other));
        Assert.Equal(other.Id, Assert.Single((await store.LoadAllAsync())!).Id);

        Assert.True(await store.RemoveAsync(other.Id));
        Assert.True(await store.RemoveAsync(other.Id));
        Assert.Empty((await store.LoadAllAsync())!);
    }

    [PostgresFact]
    public async Task A_registry_comes_through_an_outage_and_a_restart()
    {
        await using var database = await TestDatabase.CreateAsync();
        await Migrator(database).UpAsync();
        using var registry = new PushSubscriberRegistry(Store(database), TimeProvider.System);
        await registry.LoadAsync();

        // The table out of reach stands for a database that refuses.
        await database.ScalarAsync("alter table push_subscribers rename to away");
        var made = await registry.RegisterAsync(Browser("https://web.push.apple.com/a", teamIds: ["432"]));
        Assert.Equal(PushStorage.Pending, made.Storage);

        await database.ScalarAsync("alter table away rename to push_subscribers");
        Assert.True(await registry.FlushPendingAsync());

        using var restarted = new PushSubscriberRegistry(Store(database), TimeProvider.System);
        Assert.Equal(1, await restarted.LoadAsync());
        Assert.Equal(PushStorage.Stored, await restarted.RemoveAsync(made.Id, made.Secret));
        Assert.Equal(0L, await database.ScalarAsync("select count(*) from push_subscribers"));
    }

    [PostgresFact]
    public async Task The_command_line_says_what_it_did()
    {
        await using var database = await TestDatabase.CreateAsync();

        Assert.Equal((0, string.Concat(DatabaseMigrator.All.Select(name => $"missing  {name}\n"))), await RunAsync(database.Url, "status"));
        Assert.Equal((0, $"Applied: {string.Join(", ", DatabaseMigrator.All)}\n"), await RunAsync(database.Url, "up"));
        Assert.Equal((0, "Nothing to do.\n"), await RunAsync(database.Url, "up"));
        Assert.Equal((0, "Taken back: 0006_device_settings\n"), await RunAsync(database.Url, "down", "0006_device_settings"));
        Assert.StartsWith("applied  0001_push_subscribers\n", (await RunAsync(database.Url, "status")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync(database.Url, "sideways")).Code);
    }

    // Without a database at all

    [Fact]
    public async Task With_nothing_listening_every_call_says_no_and_gives_nothing_away()
    {
        // A port nobody listens on.
        const string url = "postgresql://owner:very-secret@127.0.0.1:1/neondb";
        var log = new RecordingLogger<PostgresPushSubscriberStore>();
        await using var dataSource = NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(url, isProduction: false));
        var store = Store(dataSource, log);

        Assert.True(store.IsPersistent);
        Assert.Null(await store.LoadAllAsync());
        Assert.False(await store.SaveAsync(Browser("https://web.push.apple.com/secret-address")));
        Assert.False(await store.RemoveAsync(Guid.NewGuid()));

        Assert.Equal(3, log.Lines.Count);
        Assert.DoesNotContain("very-secret", log.All);
        Assert.DoesNotContain("secret-address", log.All);
        Assert.DoesNotContain("127.0.0.1", log.All);

        var (code, output) = await RunAsync(url, "up");
        Assert.Equal(1, code);
        Assert.DoesNotContain("very-secret", output);
        Assert.DoesNotContain("127.0.0.1", output);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("postgresql://owner:very-secret@db.example.org/neondb?sslmode=disable")]
    [InlineData("Host=db.example.org;Password=very-secret")]
    public async Task The_command_line_refuses_an_address_it_should_not_use(string? url)
    {
        var (code, output) = await RunAsync(url, "up");

        Assert.Equal(1, code);
        Assert.Contains("DATABASE_URL", output);
        Assert.DoesNotContain("very-secret", output);
    }

    [Fact]
    public void Migrations_are_numbered_and_every_one_but_the_first_can_be_taken_back()
    {
        Assert.Equal(["0001_push_subscribers", Ownership, "0003_accounts", "0004_push_subscriptions", "0005_followed_players", "0006_device_settings"], DatabaseMigrator.All);
        var files = typeof(DatabaseMigrator).Assembly.GetManifestResourceNames();
        Assert.All(DatabaseMigrator.All.Skip(1), name => Assert.Contains(files, file => file.EndsWith($".{name}.down.sql", StringComparison.Ordinal)));
    }

    private static async Task<(int Code, string Output)> RunAsync(string? url, params string[] arguments)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("DATABASE_URL", url)]).Build();
        await using var output = new StringWriter { NewLine = "\n" };
        var code = await MigrationCommand.RunAsync(arguments, configuration, isProduction: false, output);
        return (code, output.ToString());
    }

    private static DatabaseMigrator Migrator(TestDatabase database) => new(database.DataSource, NullLogger<DatabaseMigrator>.Instance);

    private static PostgresPushSubscriberStore Store(
        TestDatabase database, RecordingLogger<PostgresPushSubscriberStore>? log = null, bool migrateOnStart = false) =>
        Store(database.DataSource, log ?? new(), migrateOnStart);

    private static PostgresPushSubscriberStore Store(
        NpgsqlDataSource dataSource, RecordingLogger<PostgresPushSubscriberStore> log, bool migrateOnStart = false) =>
        new(dataSource, new DatabaseMigrator(dataSource, NullLogger<DatabaseMigrator>.Instance),
            Options.Create(new DatabaseOptions { MigrateOnStart = migrateOnStart }), log);

    private static PushSubscriber Browser(string endpoint, string[]? teamIds = null) =>
        new(endpoint, "p256dh", "auth", "tr", new HashSet<string>(teamIds ?? []), new HashSet<string>(), true, true);
}
