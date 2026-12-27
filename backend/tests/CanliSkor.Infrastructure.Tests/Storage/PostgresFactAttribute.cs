using System.Collections.Concurrent;
using CanliSkor.Infrastructure.Storage;
using Npgsql;

namespace CanliSkor.Infrastructure.Tests.Storage;

/// <summary>
/// Needs a PostgreSQL of its own: skipped unless TEST_DATABASE_URL names one (see "Tests" in the README). Only one on
/// this computer is accepted, so these tests can never reach the live database by mistake.
/// </summary>
internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (TestDatabase.ServerUrl is null)
        {
            Skip = "TEST_DATABASE_URL is not set to a PostgreSQL on this computer.";
        }
    }
}

/// <summary>
/// An empty database for one test at a time. Making one takes most of a second, so a used one is emptied and handed to
/// the next test. The test runner ends too abruptly to drop them, so the next run drops the ones from an hour before.
/// </summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private const string Prefix = "canliskor_test_";
    private const string Empty = "drop schema public cascade; create schema public";

    private static readonly ConcurrentBag<string> Free = [];
    private static readonly Lazy<Task> Swept = new(DropOldOnesAsync);

    private readonly string _name;

    private TestDatabase(string name, NpgsqlDataSource dataSource)
    {
        _name = name;
        DataSource = dataSource;
    }

    public static Uri? ServerUrl { get; } =
        Uri.TryCreate(Environment.GetEnvironmentVariable("TEST_DATABASE_URL"), UriKind.Absolute, out var url)
        && url.Host is "localhost" or "127.0.0.1" ? url : null;

    public NpgsqlDataSource DataSource { get; }

    /// <summary>This database's address, as DATABASE_URL would hold it.</summary>
    public string Url => new UriBuilder(ServerUrl!) { Path = _name }.Uri.ToString();

    public static async Task<TestDatabase> CreateAsync()
    {
        await Swept.Value;
        if (!Free.TryTake(out var name))
        {
            name = $"{Prefix}{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid():N}";
            await OnServerAsync($"create database {name}");
        }

        var url = new UriBuilder(ServerUrl!) { Path = name }.Uri.ToString();
        return new TestDatabase(name, NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(url, isProduction: false)));
    }

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var command = DataSource.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>An outage: nobody gets in, and whoever was in is thrown out.</summary>
    public async Task SetReachableAsync(bool reachable)
    {
        await OnServerAsync($"alter database {_name} allow_connections {(reachable ? "true" : "false")}");
        if (!reachable)
        {
            await OnServerAsync($"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{_name}'");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await SetReachableAsync(false); // Whatever a test's server still has open.
        await SetReachableAsync(true);
        await using (var command = DataSource.CreateCommand(Empty))
        {
            DataSource.Clear();
            await command.ExecuteNonQueryAsync();
        }

        await DataSource.DisposeAsync();
        Free.Add(_name);
    }

    private static async Task DropOldOnesAsync()
    {
        var names = new List<string>();
        await using (var server = NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(ServerUrl!.ToString(), isProduction: false)))
        await using (var command = server.CreateCommand($"select datname from pg_database where datname like '{Prefix}%'"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                names.Add(reader.GetString(0));
            }
        }

        var hourAgo = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds();
        foreach (var name in names)
        {
            if (long.TryParse(name[Prefix.Length..].Split('_')[0], out var made) && made < hourAgo)
            {
                await OnServerAsync($"drop database if exists {name} with (force)");
            }
        }
    }

    private static async Task OnServerAsync(string sql)
    {
        await using var server = NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(ServerUrl!.ToString(), isProduction: false));
        await using var command = server.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}

/// <inheritdoc cref="PostgresFactAttribute"/>
internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (TestDatabase.ServerUrl is null)
        {
            Skip = "TEST_DATABASE_URL is not set to a PostgreSQL on this computer.";
        }
    }
}
