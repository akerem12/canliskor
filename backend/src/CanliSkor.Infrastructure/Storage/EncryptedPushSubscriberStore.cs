using System.Diagnostics;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// Subscribers in the tables "devices" and "push_subscriptions", addresses and keys encrypted. Used once there is an
/// encryption key; until then <see cref="PostgresPushSubscriberStore"/> goes on with the table from before.
/// <para>
/// Moving over: at each start whoever is only in the old table is copied. The old row stays, so a server from before
/// still knows everybody it knew; only somebody who doesn't want to be notified any more is taken out of both.
/// </para>
/// </summary>
internal sealed partial class EncryptedPushSubscriberStore(
    NpgsqlDataSource dataSource,
    DatabaseMigrator migrator,
    DataEncryption encryption,
    PostgresPushSubscriberStore before,
    IOptions<DatabaseOptions> options,
    ILogger<EncryptedPushSubscriberStore> logger)
    : IPushSubscriberStore
{
    // What an account's device is told about is in the account's tables, and only there: the row's own columns are from
    // before it was signed in on.
    private const string Select = """
        select d.id, d.secret_hash, d.last_seen_at, p.channel, p.encrypted_endpoint, p.encrypted_keys,
               coalesce((select u.language from user_preferences u where u.user_id = d.user_id), p.language),
               case when d.user_id is null then p.team_ids
                    else array(select t.team_id from user_favorite_teams t where t.user_id = d.user_id) end,
               case when d.user_id is null then p.match_ids
                    else array(select m.match_id from user_match_preferences m where m.user_id = d.user_id and m.preference = 'watch') end,
               case when d.user_id is null then p.muted_match_ids
                    else array(select m.match_id from user_match_preferences m where m.user_id = d.user_id and m.preference = 'mute') end,
               p.kickoff_reminder, p.lineup_alerts, p.label, d.user_id, {0}, {1}
        from push_subscriptions p join devices d on d.id = p.device_id
        """;

    // Read as part of the whole row: the column isn't there before migration 0005.
    private const string DevicePlayers = "case when d.user_id is null then to_jsonb(p) ->> 'player_alerts' end";

    private const string AllPlayers = """
        case when d.user_id is null then p.player_alerts::text
             else (select jsonb_object_agg(f.player_id, f.alerts)::text from user_favorite_players f
                   where f.user_id = d.user_id and not f.muted and f.alerts <> 0) end
        """;

    // Apart from the rest, which a table without the column takes all the same.
    private const string SetPlayers = "update push_subscriptions set player_alerts = $2 where device_id = $1";

    private const string SetSettings = "update push_subscriptions set quiet_from = $2, quiet_to = $3, hide_scores = $4 where device_id = $1";

    // The address may be another's until now, for instance one whose row can't be read since the key was lost.
    private const string FreeAddress = """
        with gone as (delete from push_subscriptions where endpoint_hash = $1 and device_id <> $2 returning device_id)
        delete from devices where user_id is null and id in (select device_id from gone)
        """;

    private const string UpsertDevice = """
        insert into devices (id, platform, secret_hash, created_at, last_seen_at, user_id) values ($1, $2, $3, $4, $4, $5)
        on conflict (id) do update set secret_hash = excluded.secret_hash, last_seen_at = excluded.last_seen_at, user_id = excluded.user_id
        """;

    private const string UpsertSubscription = """
        insert into push_subscriptions (device_id, channel, endpoint_hash, encrypted_endpoint, encrypted_keys, language,
            team_ids, match_ids, muted_match_ids, kickoff_reminder, lineup_alerts, label)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
        on conflict (device_id) do update set
            channel = excluded.channel, endpoint_hash = excluded.endpoint_hash, encrypted_endpoint = excluded.encrypted_endpoint,
            encrypted_keys = excluded.encrypted_keys, language = excluded.language, team_ids = excluded.team_ids,
            match_ids = excluded.match_ids, muted_match_ids = excluded.muted_match_ids, kickoff_reminder = excluded.kickoff_reminder,
            lineup_alerts = excluded.lineup_alerts, label = excluded.label, updated_at = now()
        """;

    /// <summary>Whether the table from before is still there; known once the subscribers have been loaded.</summary>
    private bool _hasOldTable;

    public bool IsPersistent => true;

    public async Task<IReadOnlyList<PushSubscriber>?> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Two very different waits: a database that was asleep takes seconds to answer at all, what is asked
            // of it then milliseconds. The log tells which of them a slow start was.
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

            bool hasPlayers;
            await using (var exists = dataSource.CreateCommand("select to_regclass('push_subscriptions') is not null, to_regclass('push_subscribers') is not null, to_regclass('user_favorite_players') is not null"))
            await using (var reader = await exists.ExecuteReaderAsync(cancellationToken))
            {
                await reader.ReadAsync(cancellationToken);
                _hasOldTable = reader.GetBoolean(1);
                hasPlayers = reader.GetBoolean(2);
                if (!reader.GetBoolean(0))
                {
                    LogNotMigrated("Loading the subscribers");
                    return _hasOldTable ? await before.LoadAllAsync(cancellationToken) : null;
                }
            }

            var subscribers = await ReadAsync(hasPlayers, cancellationToken);
            if (_hasOldTable)
            {
                await CopyFromBeforeAsync(subscribers, cancellationToken);
            }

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

    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var batch = dataSource.CreateBatch();
            Add(batch, "delete from push_subscriptions where device_id = $1", id);
            // An account's device stays: somebody may be signed in on it.
            Add(batch, "delete from devices where id = $1 and user_id is null", id);
            if (_hasOldTable)
            {
                Add(batch, "delete from push_subscribers where id = $1", id);
            }

            await batch.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (IsStorageProblem(ex, cancellationToken))
        {
            LogProblem(ex, "Removing a subscriber");
            return false;
        }
    }

    private async Task<List<PushSubscriber>> ReadAsync(bool hasPlayers, CancellationToken cancellationToken)
    {
        var subscribers = new List<PushSubscriber>();
        var outdated = new List<PushSubscriber>();
        var unreadable = 0;
        await using (var command = dataSource.CreateCommand(SelectWith(hasPlayers)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                // A channel this version doesn't know was written by a newer one: not ours to send to.
                if (!Enum.TryParse<PushChannel>(reader.GetString(3), out var channel))
                {
                    continue;
                }

                var id = reader.GetGuid(0);
                var encrypted = reader.GetString(4);
                var endpoint = encryption.Decrypt(encrypted, EndpointOf(id));
                var keys = reader.IsDBNull(5) ? " " : encryption.Decrypt(reader.GetString(5), KeysOf(id));
                if (endpoint is null || keys?.Split(' ') is not [var p256dh, var auth])
                {
                    unreadable++;
                    continue;
                }

                var (quiet, hideScores) = DeviceSettings.Read(reader, 15);
                var subscriber = new PushSubscriber(
                    endpoint, p256dh, auth, reader.GetString(6),
                    new HashSet<string>(reader.GetFieldValue<string[]>(7)),
                    new HashSet<string>(reader.GetFieldValue<string[]>(8)),
                    reader.GetBoolean(10), reader.GetBoolean(11), channel,
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    new HashSet<string>(reader.GetFieldValue<string[]>(9)))
                {
                    Id = id,
                    SecretHash = reader.IsDBNull(1) ? null : reader.GetString(1),
                    AccountId = reader.IsDBNull(13) ? null : reader.GetGuid(13),
                    LastSeenAt = reader.GetFieldValue<DateTimeOffset>(2),
                    Players = FollowedPlayers.Read(reader, 14),
                    Quiet = quiet,
                    HideScores = hideScores,
                };
                subscribers.Add(subscriber);
                if (!encryption.IsCurrent(encrypted))
                {
                    outdated.Add(subscriber);
                }
            }
        }

        if (unreadable > 0)
        {
            LogUnreadable(unreadable);
        }

        foreach (var subscriber in outdated)
        {
            await WriteAsync(subscriber, cancellationToken);
        }

        if (outdated.Count > 0)
        {
            LogKeyChanged(outdated.Count);
        }

        return subscribers;
    }

    /// <summary>One at a time, each complete in itself: stopped halfway, the next start goes on with the rest.</summary>
    private async Task CopyFromBeforeAsync(List<PushSubscriber> subscribers, CancellationToken cancellationToken)
    {
        // Rows that can't be read count as there; copying would bring back what has changed since.
        HashSet<Guid> ids = [];
        HashSet<string> addresses = [];
        await using (var command = dataSource.CreateCommand("select device_id, endpoint_hash from push_subscriptions"))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                ids.Add(reader.GetGuid(0));
                addresses.Add(reader.GetString(1));
            }
        }

        var copied = 0;
        foreach (var subscriber in await before.ReadAsync(cancellationToken))
        {
            if (!ids.Contains(subscriber.Id) && !addresses.Contains(OpaqueToken.Hash(subscriber.Endpoint)))
            {
                await WriteAsync(subscriber, cancellationToken);
                subscribers.Add(subscriber);
                copied++;
            }
        }

        if (copied > 0)
        {
            LogCopied(copied);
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
        var hash = OpaqueToken.Hash(subscriber.Endpoint);
        await using var batch = dataSource.CreateBatch();
        Add(batch, FreeAddress, hash, subscriber.Id);
        Add(batch, UpsertDevice, subscriber.Id, subscriber.Channel == PushChannel.Fcm ? "android" : "web", Text(subscriber.SecretHash), subscriber.LastSeenAt,
            new NpgsqlParameter { Value = (object?)subscriber.AccountId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        Add(batch, UpsertSubscription,
            subscriber.Id,
            subscriber.Channel.ToString(),
            hash,
            encryption.Encrypt(subscriber.Endpoint, EndpointOf(subscriber.Id)),
            Text(subscriber.Channel == PushChannel.Web ? encryption.Encrypt($"{subscriber.P256dh} {subscriber.Auth}", KeysOf(subscriber.Id)) : null),
            subscriber.Language,
            subscriber.TeamIds.ToArray(),
            subscriber.MatchIds.ToArray(),
            subscriber.Muted.ToArray(),
            subscriber.KickoffReminder,
            subscriber.LineupAlerts,
            Text(subscriber.DeviceId));
        if (withPlayers)
        {
            Add(batch, SetPlayers, subscriber.Id, FollowedPlayers.Write(subscriber.Players));
        }

        if (withSettings)
        {
            Add(batch, SetSettings, [subscriber.Id, .. DeviceSettings.Write(subscriber)]);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string SelectWith(bool hasPlayers) => Select
        .Replace("{0}", hasPlayers ? AllPlayers : DevicePlayers, StringComparison.Ordinal)
        .Replace("{1}", DeviceSettings.Columns.Replace("{0}", "p", StringComparison.Ordinal), StringComparison.Ordinal);

    private static string EndpointOf(Guid id) => $"push endpoint {id:N}";

    private static string KeysOf(Guid id) => $"push keys {id:N}";

    private static void Add(NpgsqlBatch batch, string sql, params object[] values)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value });
        }

        batch.BatchCommands.Add(command);
    }

    private static NpgsqlParameter Text(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text };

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
            LogFailed(action, PostgresPushSubscriberStore.Describe(exception));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} in the database failed: {Problem}")]
    private partial void LogFailed(string action, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Action}: the database's tables are not up to date; run \"migrate up\" or set Database__MigrateOnStart=true. Until then changes are kept in memory only")]
    private partial void LogNotMigrated(string action);

    [LoggerMessage(Level = LogLevel.Information, Message = "First connection to the database after {Milliseconds:F0} ms")]
    private partial void LogConnected(double milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tables checked and subscribers read in {Milliseconds:F0} ms")]
    private partial void LogRead(double milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Copied {Count} subscribers into the encrypted table")]
    private partial void LogCopied(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Encrypted {Count} subscribers anew with the current key")]
    private partial void LogKeyChanged(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Count} subscribers can't be read with the keys there are (Encryption__Key, Encryption__PreviousKeys). They stay in the database; each is replaced when its browser opens the site")]
    private partial void LogUnreadable(int count);
}
