using System.Reflection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// Applies the numbered SQL files under Storage/Migrations, in order and each once; <c>schema_migrations</c> says
/// which are in. Every file runs in a transaction of its own, so one that fails leaves nothing half done, and two
/// servers starting together take turns.
/// </summary>
internal sealed partial class DatabaseMigrator(NpgsqlDataSource dataSource, ILogger<DatabaseMigrator> logger)
{
    /// <summary>Any number, as long as nothing else in this database uses the same for its lock.</summary>
    private const long LockKey = 6_024_917_351;

    private const string UpSuffix = ".up.sql";
    private const string DownSuffix = ".down.sql";

    private static readonly Assembly Assembly = typeof(DatabaseMigrator).Assembly;
    private static readonly string Prefix = $"{typeof(DatabaseMigrator).Namespace}.Migrations.";

    /// <summary>The names of all migrations, oldest first, such as "0002_push_ownership".</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        .. Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(UpSuffix, StringComparison.Ordinal))
            .Select(name => name[Prefix.Length..^UpSuffix.Length])
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>Which migrations are in. Only reads.</summary>
    public async Task<IReadOnlySet<string>> AppliedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await AppliedAsync(connection, null, cancellationToken);
    }

    /// <summary>Applies every migration that isn't in yet.</summary>
    /// <returns>The ones applied now.</returns>
    public async Task<IReadOnlyList<string>> UpAsync(CancellationToken cancellationToken = default)
    {
        // Nearly every start: nothing to do, so no lock, no transaction and no right to change tables is needed.
        var known = await AppliedAsync(cancellationToken);
        var applied = new List<string>();
        foreach (var name in All.Where(name => !known.Contains(name)))
        {
            if (await RunAsync(name, up: true, cancellationToken))
            {
                applied.Add(name);
                LogApplied(name);
            }
        }

        return applied;
    }

    /// <summary>Takes back one migration, which must be the latest that is in.</summary>
    /// <exception cref="InvalidOperationException">It isn't the latest, or can't be taken back.</exception>
    public async Task DownAsync(string name, CancellationToken cancellationToken = default)
    {
        var latest = (await AppliedAsync(cancellationToken)).Order(StringComparer.Ordinal).LastOrDefault();
        if (latest != name)
        {
            throw new InvalidOperationException($"Only the latest migration can be taken back: {latest ?? "none is in"}.");
        }

        if (Read(name, DownSuffix) is null)
        {
            throw new InvalidOperationException($"{name} can't be taken back: that would lose data.");
        }

        if (await RunAsync(name, up: false, cancellationToken))
        {
            LogTakenBack(name);
        }
    }

    /// <returns>False if there was nothing to do.</returns>
    private async Task<bool> RunAsync(string name, bool up, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Better to give up than to keep the running site waiting for a table.
        await ExecuteAsync("set local lock_timeout = '10s'; set local statement_timeout = '60s'");
        await using (var turn = new NpgsqlCommand("select pg_advisory_xact_lock($1)", connection, transaction) { Parameters = { new() { Value = LockKey } } })
        {
            await turn.ExecuteNonQueryAsync(cancellationToken);
        }

        await ExecuteAsync("create table if not exists schema_migrations (name text primary key, applied_at timestamptz not null default now())");
        if ((await AppliedAsync(connection, transaction, cancellationToken)).Contains(name) == up)
        {
            return false;
        }

        await ExecuteAsync(Read(name, up ? UpSuffix : DownSuffix)!);
        await using (var record = new NpgsqlCommand(
            up ? "insert into schema_migrations (name) values ($1)" : "delete from schema_migrations where name = $1", connection, transaction)
        { Parameters = { new() { Value = name } } })
        {
            await record.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<IReadOnlySet<string>> AppliedAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        await using (var exists = new NpgsqlCommand("select to_regclass('schema_migrations') is not null", connection, transaction))
        {
            if (await exists.ExecuteScalarAsync(cancellationToken) is not true)
            {
                return new HashSet<string>();
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand("select name from schema_migrations", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static string? Read(string name, string suffix)
    {
        using var stream = Assembly.GetManifestResourceStream(Prefix + name + suffix);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database migration {Name} applied")]
    private partial void LogApplied(string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database migration {Name} taken back")]
    private partial void LogTakenBack(string name);
}
