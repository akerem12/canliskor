using System.Diagnostics;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// Subscribers in a Postgres table, one row each. It is read once at startup and written only when a subscriber
/// really changes, so the database is asleep most of the time (the free plan counts the hours it is awake).
/// The table itself comes from the files under Storage/Migrations.
/// <para>Addresses are readable in it. With an encryption key <see cref="EncryptedPushSubscriberStore"/> takes over.</para>
/// </summary>
internal sealed partial class PostgresPushSubscriberStore(
    NpgsqlDataSource dataSource,
    DatabaseMigrator migrator,
    IOptions<DatabaseOptions> options,
    ILogger<PostgresPushSubscriberStore> logger)
    : IPushSubscriberStore
{
    // id, secret_hash and what came after them are read as part of the whole row, so a table that isn't migrated yet can still
    // be read and everyone in it is notified. A row without an id gets the very one the migration will give it.
    private static readonly string Select = $"""
        select endpoint, p256dh, auth, language, team_ids, match_ids, kickoff_reminder, lineup_alerts, channel, device_id, muted_match_ids,
               coalesce((to_jsonb(s) ->> 'id')::uuid, md5(endpoint)::uuid), to_jsonb(s) ->> 'secret_hash', updated_at,
               to_jsonb(s) ->> 'player_alerts', {DeviceSettings.Columns.Replace("{0}", "s", StringComparison.Ordinal)}
        from push_subscribers s
        """;

    // The subscription at the address it had before, if that has changed.
    private const string DeleteOldAddress = "delete from push_subscribers where id = $1 and endpoint <> $2";

    private const string Upsert = """
        insert into push_subscribers (endpoint, p256dh, auth, language, team_ids, match_ids, kickoff_reminder, lineup_alerts, channel, device_id, muted_match_ids, id, secret_hash, updated_at)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
        on conflict (endpoint) do update set
            p256dh = excluded.p256dh, auth = excluded.auth, language = excluded.language,
            team_ids = excluded.team_ids, match_ids = excluded.match_ids,
            kickoff_reminder = excluded.kickoff_reminder, lineup_alerts = excluded.lineup_alerts,
            channel = excluded.channel, device_id = excluded.device_id,
            muted_match_ids = excluded.muted_match_ids,
            id = excluded.id, secret_hash = excluded.secret_hash, updated_at = excluded.updated_at
        """;

    // Apart from the rest, which a table without the column takes all the same.
    private const string SetPlayers = "update push_subscribers set player_alerts = $2 where id = $1";

    private const string SetSettings = "update push_subscribers set quiet_from = $2, quiet_to = $3, hide_scores = $4 where id = $1";

    public bool IsPersistent => true;

    public async Task<IReadOnlyList<PushSubscriber>?> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Apart, so the log tells a database that was asleep from one that is slow.
            var began = Stopwatch.GetTimestamp();
            await using (var first = await dataSource.OpenConnectionAsync(cancellationToken))
            {
                LogConnected(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            }

            began = Stopwatch.GetTimestamp();
            if (options.Value.MigrateOnStart)
            {
                await migrator.UpAsync(cancellationToken);
            }

            var subscribers = await ReadAsync(cancellationToken);
            LogRead(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            return subscribers;
        }
        catch (Exception ex) when (IsStorageProblem(ex, cancellationToken))
        {
            LogProblem(ex, "Loading the subscribers");
            return null;
        }
    }

    public async Task<bool> SaveAsync(PushSubscriber subscriber, CancellationToken cancellationToken = default)
    {
        try
        {
            await WriteAsync(subscriber, cancellationToken);
            return true;
        }
        catch (Exception ex) when (IsStorageProblem(ex, cancellationToken))
        {
            LogProblem(ex, "Saving a subscriber");
            return false;
        }
    }

    private async Task WriteAsync(PushSubscriber subscriber, CancellationToken cancellationToken)
    {
        if (await DeviceSettings.WriteAsync(subscriber, (withPlayers, withSettings) => WriteAsync(subscriber, withPlayers, withSettings, cancellationToken)))
        {
            LogNotMigrated("Saving all a subscriber has chosen");
        }
    }

    /// <summary>All of it or nothing: a batch runs as one transaction.</summary>
    private async Task WriteAsync(PushSubscriber subscriber, bool withPlayers, bool withSettings, CancellationToken cancellationToken)
    {
        await using var batch = dataSource.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(DeleteOldAddress)
        {
            Parameters = { new() { Value = subscriber.Id }, new() { Value = subscriber.Endpoint } },
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand(Upsert)
        {
            Parameters =
            {
                new() { Value = subscriber.Endpoint },
                new() { Value = subscriber.P256dh },
                new() { Value = subscriber.Auth },
                new() { Value = subscriber.Language },
                new() { Value = subscriber.TeamIds.ToArray() },
                new() { Value = subscriber.MatchIds.ToArray() },
                new() { Value = subscriber.KickoffReminder },
                new() { Value = subscriber.LineupAlerts },
                new() { Value = subscriber.Channel.ToString() },
                new() { Value = (object?)subscriber.DeviceId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text },
                new() { Value = subscriber.Muted.ToArray() },
                new() { Value = subscriber.Id },
                new() { Value = (object?)subscriber.SecretHash ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text },
                new() { Value = subscriber.LastSeenAt },
            },
        });
        if (withPlayers)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(SetPlayers)
            {
                Parameters = { new() { Value = subscriber.Id }, FollowedPlayers.Write(subscriber.Players) },
            });
        }

        if (withSettings)
        {
            var command = new NpgsqlBatchCommand(SetSettings) { Parameters = { new() { Value = subscriber.Id } } };
            command.Parameters.AddRange(DeviceSettings.Write(subscriber));
            batch.BatchCommands.Add(command);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = dataSource.CreateCommand("delete from push_subscribers where id = $1");
            command.Parameters.Add(new() { Value = id });
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (IsStorageProblem(ex, cancellationToken))
        {
            LogProblem(ex, "Removing a subscriber");
            return false;
        }
    }

    /// <summary>Everybody in the table; unlike <see cref="LoadAllAsync"/> it lets the driver's exceptions through.</summary>
    internal async Task<IReadOnlyList<PushSubscriber>> ReadAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Select);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var subscribers = new List<PushSubscriber>();
        while (await reader.ReadAsync(cancellationToken))
        {
            // A channel this version doesn't know was written by a newer one: not ours to send to.
            if (!Enum.TryParse<PushChannel>(reader.GetString(8), out var channel))
            {
                continue;
            }

            var (quiet, hideScores) = DeviceSettings.Read(reader, 15);
            subscribers.Add(new PushSubscriber(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                new HashSet<string>(reader.GetFieldValue<string[]>(4)),
                new HashSet<string>(reader.GetFieldValue<string[]>(5)),
                reader.GetBoolean(6),
                reader.GetBoolean(7),
                channel,
                reader.IsDBNull(9) ? null : reader.GetString(9),
                new HashSet<string>(reader.GetFieldValue<string[]>(10)))
            {
                Id = reader.GetGuid(11),
                SecretHash = reader.IsDBNull(12) ? null : reader.GetString(12),
                LastSeenAt = reader.GetFieldValue<DateTimeOffset>(13),
                Players = FollowedPlayers.Read(reader, 14),
                Quiet = quiet,
                HideScores = hideScores,
            });
        }

        return subscribers;
    }

    /// <summary>
    /// What went wrong, without the driver's own words: those can name the server, the user or the values of a row.
    /// A SQL state such as 28P01 (wrong password) says enough to look it up.
    /// </summary>
    internal static string Describe(Exception exception) =>
        exception is PostgresException postgres
            ? $"SQL state {postgres.SqlState}"
            : exception.InnerException is { } inner ? $"{exception.GetType().Name}, {inner.GetType().Name}" : exception.GetType().Name;

    // Everything but our own shutdown: the database asleep or unreachable, a timeout, a dropped connection.
    private static bool IsStorageProblem(Exception exception, CancellationToken cancellationToken) =>
        exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested;

    private void LogProblem(Exception exception, string action)
    {
        if (exception is PostgresException { SqlState: PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable })
        {
            LogNotMigrated(action);
        }
        else
        {
            LogFailed(action, Describe(exception));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "First connection to the database after {Milliseconds:F0} ms")]
    private partial void LogConnected(double milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tables checked and subscribers read in {Milliseconds:F0} ms")]
    private partial void LogRead(double milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} in the database failed: {Problem}")]
    private partial void LogFailed(string action, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Action} failed because the database's tables are not up to date: run \"migrate up\" or set Database__MigrateOnStart=true. Until then changes are kept in memory only")]
    private partial void LogNotMigrated(string action);
}
