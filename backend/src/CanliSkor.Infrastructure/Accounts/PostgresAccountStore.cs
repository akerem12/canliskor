using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Accounts;

/// <summary>
/// Sessions, devices and links in Postgres. Nothing here is cached: a session that is ended is over with the next
/// request, and only requests about an account ever ask.
/// </summary>
internal sealed class PostgresAccountStore(NpgsqlDataSource dataSource, IOptionsMonitor<AccountOptions> options) : IAccountStore
{
    /// <summary>What makes a session good. $1 is now and $2 the latest visit that is too long ago.</summary>
    private const string IsGood = """
        s.revoked_at is null and s.expires_at > $1 and (s.remembered or s.last_seen_at > $2) and s.security_stamp = u.security_stamp
        """;

    /// <summary>Sets the locks of <see cref="AddLinkAsync"/> apart from others that are taken by two numbers.</summary>
    private const int LinkTurns = 1;

    private const string FromSessions = "from user_sessions s join users u on u.id = s.user_id join devices d on d.id = s.device_id";

    public Task<AccountSession?> FindSessionAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            await using var command = Command($"""
                select s.id, s.user_id, s.device_id, u.email, u.created_at, s.csrf_token, s.remembered, s.last_seen_at, s.expires_at
                {FromSessions} where s.token_hash = $3 and {IsGood}
                """, now, now - options.CurrentValue.SessionIdle, tokenHash);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken)
                ? new AccountSession(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), Time(reader, 4), reader.GetString(5),
                    reader.GetBoolean(6), Time(reader, 7), Time(reader, 8))
                : null;
        });

    public Task<Guid> AddSessionAsync(NewSession session, Guid? deviceId = null, CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            var id = Guid.NewGuid();
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            var device = deviceId ?? Guid.NewGuid();
            await RunAsync("""
                insert into devices (id, user_id, platform, name, created_at, last_seen_at) values ($1, $2, $3, $4, $5, $5)
                on conflict (id) do update set last_seen_at = excluded.last_seen_at where devices.user_id = excluded.user_id
                """, device, session.UserId, session.Platform, Text(session.DeviceName), session.Now);
            await RunAsync("""
                insert into user_sessions (id, user_id, device_id, token_hash, csrf_token, security_stamp, remembered, created_at, last_seen_at, expires_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $8, $9)
                """, id, session.UserId, device, session.TokenHash, session.CsrfToken, session.SecurityStamp, session.Remembered, session.Now, session.ExpiresAt);
            await RunAsync("""
                update user_sessions set revoked_at = $2 where id in (
                    select id from user_sessions where user_id = $1 and revoked_at is null and expires_at > $2
                    order by last_seen_at desc, created_at desc offset $3)
                """, session.UserId, session.Now, session.MaxSessions);

            await transaction.CommitAsync(cancellationToken);
            return id;

            async Task RunAsync(string sql, params object[] values)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                Fill(command.Parameters, values);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        });

    public Task TouchSessionAsync(Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default) => ExecuteAsync("""
        with seen as (update user_sessions set last_seen_at = $2 where id = $1 and revoked_at is null returning device_id)
        update devices set last_seen_at = $2 where id in (select device_id from seen)
        """, cancellationToken, sessionId, now);

    public Task<EndedSession?> EndSessionAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        EndAsync("token_hash = $2", cancellationToken, now, tokenHash);

    public Task<EndedSession?> EndSessionAsync(Guid userId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        EndAsync("user_id = $2 and id = $3", cancellationToken, now, userId, sessionId);

    /// <summary>One statement, so nobody is signed out and still notified because the database went away in between.</summary>
    private async Task<EndedSession?> EndAsync(string which, CancellationToken cancellationToken, params object[] values) =>
        (await ReadAsync(
            $"""
            with ended as (update user_sessions set revoked_at = $1 where {which} and revoked_at is null returning user_id, device_id),
                 silenced as (delete from push_subscriptions where device_id in (select device_id from ended))
            select user_id, device_id from ended
            """,
            reader => new EndedSession(reader.GetGuid(0), reader.GetGuid(1)), cancellationToken, values)).SingleOrDefault();

    public Task StopNotificationsAsync(Guid userId, Guid? exceptDeviceId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "delete from push_subscriptions where device_id in (select id from devices where user_id = $1 and id <> $2)",
            cancellationToken, userId, exceptDeviceId ?? Guid.Empty);

    public Task<bool> UseDeviceAsync(Guid sessionId, Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            Guid userId, before;
            await using (var session = new NpgsqlCommand(
                $"select s.user_id, s.device_id {FromSessions} where s.id = $3 and {IsGood} for update of s", connection, transaction))
            {
                Fill(session.Parameters, [now, now - options.CurrentValue.SessionIdle, sessionId]);
                await using var reader = await session.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return false;
                }

                (userId, before) = (reader.GetGuid(0), reader.GetGuid(1));
            }

            if (before == deviceId)
            {
                return true;
            }

            // The name comes along: only signing in finds out what kind of device it is.
            if (await RunAsync("""
                update devices set user_id = $1, name = (select name from devices where id = $3), last_seen_at = $4
                where id = $2 and (user_id is null or user_id = $1)
                """, userId, deviceId, before, now) == 0)
            {
                return false;
            }

            await RunAsync("update user_sessions set device_id = $2 where id = $1", sessionId, deviceId);
            await RunAsync("""
                delete from devices where id = $1
                and not exists (select 1 from user_sessions s where s.device_id = $1)
                and not exists (select 1 from push_subscriptions p where p.device_id = $1)
                """, before);
            await transaction.CommitAsync(cancellationToken);
            return true;

            async Task<int> RunAsync(string sql, params object[] values)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                Fill(command.Parameters, values);
                return await command.ExecuteNonQueryAsync(cancellationToken);
            }
        });

    public Task<IReadOnlyList<SessionInfo>> SessionsAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ReadAsync(
            $"""
            select s.id, s.device_id, d.platform, d.name, s.created_at, s.last_seen_at, s.expires_at
            {FromSessions} where s.user_id = $3 and {IsGood} order by s.last_seen_at desc, s.created_at desc
            """,
            reader => new SessionInfo(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), TextAt(reader, 3), Time(reader, 4), Time(reader, 5), Time(reader, 6)),
            cancellationToken, now, now - options.CurrentValue.SessionIdle, userId);

    // A device whose last session is over is of no interest any more, unless it is notified.
    public Task<IReadOnlyList<DeviceInfo>> DevicesAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ReadAsync(
            $"""
            select * from (
                select d.id, d.platform, d.name, d.created_at, d.last_seen_at,
                    (select count(*)::int from user_sessions s join users u on u.id = s.user_id where s.device_id = d.id and {IsGood}) as sessions,
                    exists (select 1 from push_subscriptions p where p.device_id = d.id) as notified
                from devices d where d.user_id = $3) own
            where sessions > 0 or notified order by last_seen_at desc
            """,
            reader => new DeviceInfo(reader.GetGuid(0), reader.GetString(1), TextAt(reader, 2), Time(reader, 3), Time(reader, 4), reader.GetInt32(5), reader.GetBoolean(6)),
            cancellationToken, now, now - options.CurrentValue.SessionIdle, userId);

    public async Task<bool> RemoveDeviceAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken = default) =>
        await ExecuteAsync("delete from devices where user_id = $1 and id = $2", cancellationToken, userId, deviceId) > 0;

    public Task<int> CountLinksAsync(DateTimeOffset since, CancellationToken cancellationToken = default) => StorageCall.RunAsync(async () =>
    {
        await using var command = Command("select count(*)::int from auth_tokens where created_at > $1", since);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))!;
    });

    public Task<string?> AddLinkAsync(NewLink link, CancellationToken cancellationToken = default) => StorageCall.RunAsync(async () =>
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Requests about one address take turns until the commit. At the same time, none would see the others' links, and
        // each would find itself within the limits. By the address and not by the account's row: an address without an
        // account is treated the same.
        await using (var turn = new NpgsqlCommand("select pg_advisory_xact_lock($1, hashtext($2))", connection, transaction))
        {
            Fill(turn.Parameters, [LinkTurns, link.NormalizedEmail]);
            await turn.ExecuteNonQueryAsync(cancellationToken);
        }

        // A statement of its own, as a statement only sees what was committed before it began.
        await using var command = new NpgsqlCommand("""
            with owner as (
                select id, email, security_stamp from users u
                where normalized_email = $1 and ($2 <> 'verify_email' or email_verified_at is null)
                  and not exists (select 1 from auth_tokens t where t.user_id = u.id and t.purpose = $2 and t.created_at > $6)
                  and (select count(*) from auth_tokens t where t.user_id = u.id and t.created_at > $7) < $8),
            link as (
                insert into auth_tokens (token_hash, user_id, purpose, security_stamp, created_at, expires_at)
                select $3, id, $2, security_stamp, $4, $5 from owner returning user_id)
            select email from owner join link on link.user_id = owner.id
            """, connection, transaction);
        Fill(
            command.Parameters,
            [link.NormalizedEmail, Name(link.Purpose), link.TokenHash, link.Now, link.ExpiresAt, link.Now - link.Cooldown, link.Now.AddDays(-1), (long)link.PerDay]);
        var to = (string?)await command.ExecuteScalarAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return to;
    });

    public Task RestampLinkAsync(string tokenHash, string securityStamp, CancellationToken cancellationToken = default) =>
        ExecuteAsync("update auth_tokens set security_stamp = $2 where token_hash = $1", cancellationToken, tokenHash, securityStamp);

    public Task<Guid?> FindLinkAsync(string tokenHash, LinkPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            await using var command = Command("""
                select t.user_id from auth_tokens t join users u on u.id = t.user_id
                where t.token_hash = $1 and t.purpose = $2 and t.expires_at > $3 and t.used_at is null and t.security_stamp = u.security_stamp
                """, tokenHash, Name(purpose), now);
            return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
        });

    public Task MarkLinkUsedAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ExecuteAsync("update auth_tokens set used_at = $2 where token_hash = $1 and used_at is null", cancellationToken, tokenHash, now);

    public Task DeleteAccountAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ExecuteAsync("delete from users where id = $1", cancellationToken, userId);

    public async Task<int> CleanUpAsync(CleanUpLimits limits, int batch, CancellationToken cancellationToken = default)
    {
        // Links stay for a day at least: the limits on mails count them.
        var linksBefore = limits.EndedBefore < limits.Now.AddDays(-1) ? limits.EndedBefore : limits.Now.AddDays(-1);
        return await DeleteAsync("auth_tokens", "token_hash", "expires_at < $1 and created_at < $1", linksBefore)
            + await DeleteAsync("user_sessions", "id", "expires_at < $1 or revoked_at < $1", limits.EndedBefore)
            + await DeleteAsync("users", "id", "email_verified_at is null and created_at < $1", limits.UnverifiedBefore)
            + await DeleteAsync("user_match_preferences", "ctid", "kickoff_at < $1", limits.KickedOffBefore)
            // An account's device that nothing hangs on any more. Those without an account are the notifications'.
            + await DeleteAsync("devices", "id", """
                user_id is not null and last_seen_at < $1
                and not exists (select 1 from user_sessions s where s.device_id = devices.id)
                and not exists (select 1 from push_subscriptions p where p.device_id = devices.id)
                """, limits.EndedBefore);

        Task<int> DeleteAsync(string table, string key, string condition, DateTimeOffset before) =>
            ExecuteAsync($"delete from {table} where {key} in (select {key} from {table} where {condition} limit $2)", cancellationToken, before, batch);
    }

    private static string Name(LinkPurpose purpose) => purpose == LinkPurpose.VerifyEmail ? "verify_email" : "reset_password";

    private NpgsqlCommand Command(string sql, params object[] values)
    {
        var command = dataSource.CreateCommand(sql);
        Fill(command.Parameters, values);
        return command;
    }

    private Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params object[] values) => StorageCall.RunAsync(async () =>
    {
        await using var command = Command(sql, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    });

    private Task<IReadOnlyList<T>> ReadAsync<T>(
        string sql, Func<NpgsqlDataReader, T> read, CancellationToken cancellationToken, params object[] values) => StorageCall.RunAsync<IReadOnlyList<T>>(async () =>
    {
        await using var command = Command(sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(read(reader));
        }

        return rows;
    });

    private static void Fill(NpgsqlParameterCollection parameters, object[] values)
    {
        foreach (var value in values)
        {
            parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value });
        }
    }

    private static NpgsqlParameter Text(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text };

    private static string? TextAt(NpgsqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static DateTimeOffset Time(NpgsqlDataReader reader, int column) => reader.GetFieldValue<DateTimeOffset>(column);
}
