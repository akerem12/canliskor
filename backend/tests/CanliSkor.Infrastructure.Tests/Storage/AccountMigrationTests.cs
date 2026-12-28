using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CanliSkor.Infrastructure.Tests.Storage;

/// <summary>The tables for accounts: put in, taken out, and who may touch them.</summary>
public class AccountMigrationTests
{
    private const string AddUser = "insert into users (id, email, normalized_email, security_stamp) values (gen_random_uuid(), 'a@b.co', 'A@B.CO', 's')";

    [PostgresFact]
    public async Task They_can_be_taken_out_while_empty_and_put_in_again()
    {
        await using var database = await TestDatabase.CreateAsync();
        var migrator = Migrator(database);
        await migrator.UpAsync();

        await migrator.DownAsync("0006_device_settings");
        await migrator.DownAsync("0005_followed_players");
        await migrator.DownAsync("0004_push_subscriptions");
        await migrator.DownAsync("0003_accounts");

        Assert.Equal(["push_subscribers", "schema_migrations"], await TablesAsync(database));
        Assert.Equal(["0003_accounts", "0004_push_subscriptions", "0005_followed_players", "0006_device_settings"], await migrator.UpAsync());
        Assert.Contains("users", await TablesAsync(database));
    }

    [PostgresFact]
    public async Task With_somebody_in_them_they_stay()
    {
        await using var database = await TestDatabase.CreateAsync();
        var migrator = Migrator(database);
        await migrator.UpAsync();
        await database.ScalarAsync(AddUser);
        await database.ScalarAsync("""
            with device as (insert into devices (platform) values ('web') returning id)
            insert into push_subscriptions (device_id, channel, endpoint_hash, encrypted_endpoint, language, team_ids, match_ids, muted_match_ids, kickoff_reminder, lineup_alerts)
            select id, 'Web', 'h', 'e', 'tr', '{}', '{}', '{}', true, true from device
            """);

        await database.ScalarAsync("insert into user_favorite_players (user_id, player_id, league_code, alerts) select id, '9', 'tur.1', 511 from users");
        await migrator.DownAsync("0006_device_settings");
        await Assert.ThrowsAsync<PostgresException>(() => migrator.DownAsync("0005_followed_players"));
        await database.ScalarAsync("delete from user_favorite_players");
        await migrator.DownAsync("0005_followed_players");
        await Assert.ThrowsAsync<PostgresException>(() => migrator.DownAsync("0004_push_subscriptions"));
        await database.ScalarAsync("delete from push_subscriptions");
        await migrator.DownAsync("0004_push_subscriptions");
        await Assert.ThrowsAsync<PostgresException>(() => migrator.DownAsync("0003_accounts"));

        Assert.Equal(1L, await database.ScalarAsync("select count(*) from users"));
        Assert.Contains("0003_accounts", await migrator.AppliedAsync());
    }

    /// <summary>backend/database/app-role.sql, as somebody would run it.</summary>
    [PostgresFact]
    public async Task The_servers_own_role_works_with_rows_and_cannot_touch_a_table()
    {
        var role = $"app_{Guid.NewGuid():N}";
        await using var database = await TestDatabase.CreateAsync();
        await Migrator(database).UpAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Storage", "app-role.sql"));
        await database.ScalarAsync(script.Replace("canliskor_app", role, StringComparison.Ordinal));
        try
        {
            var url = new UriBuilder(database.Url) { UserName = role, Password = "CHANGE-ME" }.Uri.ToString();
            await using var server = NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(url, isProduction: false) + ";Pooling=false");
            // A later migration's table is the server's to use without anybody thinking of it.
            await database.ScalarAsync("create table later (id integer)");

            Assert.Equal(1, await RunAsync(server, AddUser));
            Assert.Equal(1, await RunAsync(server, "delete from users"));
            Assert.Equal(1, await RunAsync(server, "insert into later values (1)"));
            foreach (var forbidden in new[]
            {
                "create table mine (id integer)", "drop table users", "alter table users add column x text", "truncate users",
                "delete from schema_migrations", "create index on users (email)",
            })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(server, forbidden));
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
            }

            // Everything is in, so even a server told to migrate has nothing it would need more rights for.
            Assert.Empty(await new DatabaseMigrator(server, NullLogger<DatabaseMigrator>.Instance).UpAsync());
        }
        finally
        {
            await database.ScalarAsync($"drop owned by {role}; drop role {role}");
        }
    }

    [PostgresFact]
    public async Task Migrations_use_the_owners_address_if_there_is_one()
    {
        await using var database = await TestDatabase.CreateAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            [new("DATABASE_URL", "postgresql://nobody@127.0.0.1:1/none"), new("MIGRATION_DATABASE_URL", database.Url)]).Build();
        await using var output = new StringWriter { NewLine = "\n" };

        Assert.Equal(0, await MigrationCommand.RunAsync(["up"], configuration, isProduction: false, output));

        Assert.Equal(DatabaseMigrator.All, (await Migrator(database).AppliedAsync()).Order());
    }

    private static async Task<int> RunAsync(NpgsqlDataSource dataSource, string sql)
    {
        await using var command = dataSource.CreateCommand(sql);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<IReadOnlyList<string>> TablesAsync(TestDatabase database) =>
        (string[])(await database.ScalarAsync("select array_agg(tablename::text order by tablename) from pg_tables where schemaname = 'public'"))!;

    private static DatabaseMigrator Migrator(TestDatabase database) => new(database.DataSource, NullLogger<DatabaseMigrator>.Instance);
}
