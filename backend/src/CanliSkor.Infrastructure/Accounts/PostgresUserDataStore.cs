using System.Text.Json;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Accounts;

/// <summary>Favourites, matches and preferences in Postgres. Every statement is bound to one account.</summary>
internal sealed class PostgresUserDataStore(NpgsqlDataSource dataSource, TimeProvider timeProvider) : IUserDataStore
{
    /// <summary>
    /// Whoever adds something waits for whoever is adding something to the same account. Otherwise two at once would each
    /// see room for one more.
    /// </summary>
    private const string LockAccount = "select 1 from users where id = $1 for no key update";

    /// <summary>Those over are only waiting to be cleaned up. $1 is the account and $6 now.</summary>
    private const string MatchesOf = "select count(*) from user_match_preferences where user_id = $1 and kickoff_at > $6 - interval '1 day'";

    private static readonly UserPreferences NothingChosen = new(null, null, null, 0);

    public Task<UserData> LoadAsync(Guid userId, DateTimeOffset kickedOffSince, CancellationToken cancellationToken = default) => StorageCall.RunAsync(async () =>
    {
        try
        {
            return await LoadAsync(userId, kickedOffSince, withPlayers: true, cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Migration 0005 isn't in: nobody can have followed a player, and the rest is as good as ever.
            return await LoadAsync(userId, kickedOffSince, withPlayers: false, cancellationToken);
        }
    });

    /// <summary>All of it in one trip to the database.</summary>
    private async Task<UserData> LoadAsync(Guid userId, DateTimeOffset kickedOffSince, bool withPlayers, CancellationToken cancellationToken)
    {
        await using var batch = dataSource.CreateBatch();
        Add("select language, theme, show_odds, version from user_preferences where user_id = $1", userId);
        Add("select team_id, league_code from user_favorite_teams where user_id = $1 order by created_at, team_id", userId);
        Add("select league_code from user_favorite_leagues where user_id = $1 order by created_at, league_code", userId);
        Add("select match_id, league_code, kickoff_at, preference from user_match_preferences where user_id = $1 and kickoff_at >= $2 order by kickoff_at, match_id",
            userId, kickedOffSince);
        if (withPlayers)
        {
            Add("select player_id, league_code, alerts, muted from user_favorite_players where user_id = $1 order by created_at, player_id", userId);
        }

        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        var preferences = await reader.ReadAsync(cancellationToken) ? ReadPreferences(reader) : NothingChosen;
        var teams = await NextAsync(() => new FavoriteTeam(reader.GetString(0), reader.GetString(1)));
        var leagues = await NextAsync(() => reader.GetString(0));
        var matches = await NextAsync(() => new MatchPreference(
            reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetString(3)));
        var players = withPlayers
            ? await NextAsync(() => new FavoritePlayer(reader.GetString(0), reader.GetString(1), (PlayerAlerts)reader.GetInt32(2), reader.GetBoolean(3)))
            : [];
        return new UserData(preferences, teams, leagues, matches, players);

        void Add(string sql, params object[] values)
        {
            var command = new NpgsqlBatchCommand(sql);
            foreach (var value in values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            }

            batch.BatchCommands.Add(command);
        }

        async Task<List<T>> NextAsync<T>(Func<T> read)
        {
            await reader.NextResultAsync(cancellationToken);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(read());
            }

            return rows;
        }
    }

    public Task<UserPreferences?> ChangePreferencesAsync(Guid userId, PreferenceChange change, CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            await using var command = dataSource.CreateCommand("""
                insert into user_preferences (user_id, language, theme, show_odds, updated_at) values ($1, $2, $3, $4, $6)
                on conflict (user_id) do update set
                    language = coalesce(excluded.language, user_preferences.language),
                    theme = coalesce(excluded.theme, user_preferences.theme),
                    show_odds = coalesce(excluded.show_odds, user_preferences.show_odds),
                    version = user_preferences.version + 1, updated_at = excluded.updated_at
                where ($5::int is null or user_preferences.version = $5)
                  and (coalesce(excluded.language, user_preferences.language), coalesce(excluded.theme, user_preferences.theme),
                       coalesce(excluded.show_odds, user_preferences.show_odds))
                      is distinct from (user_preferences.language, user_preferences.theme, user_preferences.show_odds)
                returning language, theme, show_odds, version
                """);
            command.Parameters.Add(new() { Value = userId });
            AddPreferences(command.Parameters, change.Language, change.Theme, change.ShowOdds);
            command.Parameters.Add(Version());
            command.Parameters.Add(new() { Value = timeProvider.GetUtcNow() });
            if (await ReadOneAsync(command) is { } changed)
            {
                return changed;
            }

            // Nothing written: either it is like that already, or somebody else was faster and this version is gone.
            await using var current = dataSource.CreateCommand(
                "select language, theme, show_odds, version from user_preferences where user_id = $1 and ($2::int is null or version = $2)");
            current.Parameters.Add(new() { Value = userId });
            current.Parameters.Add(Version());
            return await ReadOneAsync(current);

            NpgsqlParameter Version() => new() { Value = (object?)change.Version ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer };

            async Task<UserPreferences?> ReadOneAsync(NpgsqlCommand from)
            {
                await using var reader = await from.ExecuteReaderAsync(cancellationToken);
                return await reader.ReadAsync(cancellationToken) ? ReadPreferences(reader) : null;
            }
        });

    public Task<bool> AddTeamAsync(Guid userId, string teamId, string leagueCode, int max, CancellationToken cancellationToken = default) =>
        AddAsync("""
            insert into user_favorite_teams (user_id, team_id, league_code, created_at)
            select $1, $2, $3, $4
            where exists (select 1 from user_favorite_teams where user_id = $1 and team_id = $2)
               or (select count(*) from user_favorite_teams where user_id = $1) < $5
            on conflict (user_id, team_id) do update set league_code = excluded.league_code
            """, cancellationToken, userId, teamId, leagueCode, timeProvider.GetUtcNow(), (long)max);

    public Task RemoveTeamAsync(Guid userId, string teamId, CancellationToken cancellationToken = default) =>
        RemoveAsync("delete from user_favorite_teams where user_id = $1 and team_id = $2", cancellationToken, userId, teamId);

    public Task<bool> SetPlayerAsync(Guid userId, FavoritePlayer player, int max, CancellationToken cancellationToken = default) =>
        AddAsync("""
            insert into user_favorite_players (user_id, player_id, league_code, alerts, muted, created_at)
            select $1, $2, $3, $4, $5, $6
            where exists (select 1 from user_favorite_players where user_id = $1 and player_id = $2)
               or (select count(*) from user_favorite_players where user_id = $1) < $7
            on conflict (user_id, player_id) do update set
                league_code = excluded.league_code, alerts = excluded.alerts, muted = excluded.muted
            """, cancellationToken, userId, player.PlayerId, player.LeagueCode, (int)player.Alerts, player.Muted, timeProvider.GetUtcNow(), (long)max);

    public Task RemovePlayerAsync(Guid userId, string playerId, CancellationToken cancellationToken = default) =>
        RemoveAsync("delete from user_favorite_players where user_id = $1 and player_id = $2", cancellationToken, userId, playerId);

    public Task<bool> AddLeagueAsync(Guid userId, string leagueCode, int max, CancellationToken cancellationToken = default) =>
        AddAsync("""
            insert into user_favorite_leagues (user_id, league_code, created_at)
            select $1, $2, $3
            where exists (select 1 from user_favorite_leagues where user_id = $1 and league_code = $2)
               or (select count(*) from user_favorite_leagues where user_id = $1) < $4
            on conflict (user_id, league_code) do update set league_code = excluded.league_code
            """, cancellationToken, userId, leagueCode, timeProvider.GetUtcNow(), (long)max);

    public Task RemoveLeagueAsync(Guid userId, string leagueCode, CancellationToken cancellationToken = default) =>
        RemoveAsync("delete from user_favorite_leagues where user_id = $1 and league_code = $2", cancellationToken, userId, leagueCode);

    public Task<bool> SetMatchAsync(Guid userId, MatchPreference preference, int max, CancellationToken cancellationToken = default) =>
        AddAsync($"""
            insert into user_match_preferences (user_id, match_id, league_code, kickoff_at, preference, updated_at)
            select $1, $2, $3, $4, $5, $6
            where exists (select 1 from user_match_preferences where user_id = $1 and match_id = $2)
               or ({MatchesOf}) < $7
            on conflict (user_id, match_id) do update set
                league_code = excluded.league_code, kickoff_at = excluded.kickoff_at, preference = excluded.preference, updated_at = excluded.updated_at
            """, cancellationToken, userId, preference.MatchId, preference.LeagueCode, preference.Kickoff, preference.Kind, timeProvider.GetUtcNow(), (long)max);

    public Task RemoveMatchAsync(Guid userId, string matchId, CancellationToken cancellationToken = default) =>
        RemoveAsync("delete from user_match_preferences where user_id = $1 and match_id = $2", cancellationToken, userId, matchId);

    public Task<ImportResult?> ImportAsync(
        Guid userId, Guid importId, string payloadHash, UserData data, IReadOnlyList<RejectedEntry> rejected, AccountOptions limits,
        CancellationToken cancellationToken = default) =>
        StorageCall.RunAsync(async () =>
        {
            var now = timeProvider.GetUtcNow();
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            // One change to an account at a time: the same transfer sent twice at once waits here for the first to
            // finish, and nothing is added meanwhile that the limits below wouldn't count.
            await RunAsync(LockAccount, userId);
            await using (var earlier = new NpgsqlCommand(
                "select payload_hash = $3, result::text from data_imports where user_id = $1 and import_id = $2", connection, transaction))
            {
                Fill(earlier.Parameters, userId, importId, payloadHash);
                await using var reader = await earlier.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    return reader.GetBoolean(0) ? JsonSerializer.Deserialize<ImportResult>(reader.GetString(1)) : null;
                }
            }

            var teams = await RunAsync("""
                insert into user_favorite_teams (user_id, team_id, league_code, created_at)
                select $1, team, league, $4 from unnest($2::text[], $3::text[]) with ordinality as sent (team, league, place)
                where not exists (select 1 from user_favorite_teams where user_id = $1 and team_id = team)
                order by place limit greatest(0, $5 - (select count(*) from user_favorite_teams where user_id = $1))
                """, userId, data.Teams.Select(t => t.TeamId).ToArray(), data.Teams.Select(t => t.LeagueCode).ToArray(), now, (long)limits.MaxFavoriteTeams);
            var leagues = await RunAsync("""
                insert into user_favorite_leagues (user_id, league_code, created_at)
                select $1, league, $3 from unnest($2::text[]) with ordinality as sent (league, place)
                where not exists (select 1 from user_favorite_leagues where user_id = $1 and league_code = league)
                order by place limit greatest(0, $4 - (select count(*) from user_favorite_leagues where user_id = $1))
                """, userId, data.Leagues.ToArray(), now, (long)limits.MaxFavoriteLeagues);
            var matches = await RunAsync($"""
                insert into user_match_preferences (user_id, match_id, league_code, kickoff_at, preference, updated_at)
                select $1, match, league, kickoff, kind, $6
                from unnest($2::text[], $3::text[], $4::timestamptz[], $5::text[]) with ordinality as sent (match, league, kickoff, kind, place)
                where not exists (select 1 from user_match_preferences where user_id = $1 and match_id = match)
                order by place limit greatest(0, $7 - ({MatchesOf}))
                """, userId, Of(m => m.MatchId), Of(m => m.LeagueCode), data.Matches.Select(m => m.Kickoff).ToArray(), Of(m => m.Kind), now, (long)limits.MaxMatches);
            await RunAsync("""
                update user_match_preferences set preference = 'mute', updated_at = $3
                where user_id = $1 and preference = 'watch' and match_id = any($2)
                """, userId, data.Matches.Where(m => m.Kind == MatchPreference.Mute).Select(m => m.MatchId).ToArray(), now);

            // Without any this works before migration 0005, too.
            var players = data.Players.Count == 0 ? 0 : await RunAsync("""
                insert into user_favorite_players (user_id, player_id, league_code, alerts, muted, created_at)
                select $1, player, league, wanted, silent, $6
                from unnest($2::text[], $3::text[], $4::int[], $5::boolean[]) with ordinality as sent (player, league, wanted, silent, place)
                where not exists (select 1 from user_favorite_players where user_id = $1 and player_id = player)
                order by place limit greatest(0, $7 - (select count(*) from user_favorite_players where user_id = $1))
                """, userId, data.Players.Select(p => p.PlayerId).ToArray(), data.Players.Select(p => p.LeagueCode).ToArray(),
                data.Players.Select(p => (int)p.Alerts).ToArray(), data.Players.Select(p => p.Muted).ToArray(), now, (long)limits.MaxFavoritePlayers);

            await using (var preferences = new NpgsqlCommand("""
                insert into user_preferences (user_id, language, theme, show_odds, updated_at) select $1, $2, $3, $4, $5
                where num_nonnulls($2::text, $3::text, $4::boolean) > 0
                on conflict (user_id) do update set
                    language = coalesce(user_preferences.language, excluded.language),
                    theme = coalesce(user_preferences.theme, excluded.theme),
                    show_odds = coalesce(user_preferences.show_odds, excluded.show_odds),
                    version = user_preferences.version + 1, updated_at = excluded.updated_at
                """, connection, transaction))
            {
                preferences.Parameters.Add(new() { Value = userId });
                AddPreferences(preferences.Parameters, data.Preferences.Language, data.Preferences.Theme, data.Preferences.ShowOdds);
                preferences.Parameters.Add(new() { Value = now });
                await preferences.ExecuteNonQueryAsync(cancellationToken);
            }

            var result = new ImportResult(new ImportCounts(teams, leagues, matches, players), [.. rejected, .. await MissingAsync()]);
            await RunAsync(
                "insert into data_imports (user_id, import_id, payload_hash, completed_at, result) values ($1, $2, $3, $4, $5)",
                userId, importId, payloadHash, now, new NpgsqlParameter { Value = JsonSerializer.Serialize(result), NpgsqlDbType = NpgsqlDbType.Jsonb });
            await transaction.CommitAsync(cancellationToken);
            return result;

            string[] Of(Func<MatchPreference, string> field) => [.. data.Matches.Select(field)];

            // What was sent and still isn't there: it was beyond the limits.
            async Task<List<RejectedEntry>> MissingAsync()
            {
                var sql = """
                    select 'team', id from unnest($2::text[]) id where not exists (select 1 from user_favorite_teams where user_id = $1 and team_id = id)
                    union all
                    select 'league', id from unnest($3::text[]) id where not exists (select 1 from user_favorite_leagues where user_id = $1 and league_code = id)
                    union all
                    select 'match', id from unnest($4::text[]) id where not exists (select 1 from user_match_preferences where user_id = $1 and match_id = id)
                    """;
                await using var command = new NpgsqlCommand("", connection, transaction);
                Fill(command.Parameters, userId, data.Teams.Select(t => t.TeamId).ToArray(), data.Leagues.ToArray(), Of(m => m.MatchId));
                if (data.Players.Count > 0)
                {
                    sql += """

                        union all
                        select 'player', id from unnest($5::text[]) id where not exists (select 1 from user_favorite_players where user_id = $1 and player_id = id)
                        """;
                    command.Parameters.Add(new() { Value = data.Players.Select(p => p.PlayerId).ToArray() });
                }

                command.CommandText = sql;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var missing = new List<RejectedEntry>();
                while (await reader.ReadAsync(cancellationToken))
                {
                    missing.Add(new RejectedEntry(reader.GetString(0), reader.GetString(1), "too_many"));
                }

                return missing;
            }

            async Task<int> RunAsync(string sql, params object[] values)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                Fill(command.Parameters, values);
                return await command.ExecuteNonQueryAsync(cancellationToken);
            }
        });

    public Task<IReadOnlyList<ImportInfo>> ImportsAsync(Guid userId, CancellationToken cancellationToken = default) => StorageCall.RunAsync<IReadOnlyList<ImportInfo>>(async () =>
    {
        await using var command = dataSource.CreateCommand("select import_id, completed_at from data_imports where user_id = $1 order by completed_at");
        command.Parameters.Add(new() { Value = userId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var imports = new List<ImportInfo>();
        while (await reader.ReadAsync(cancellationToken))
        {
            imports.Add(new ImportInfo(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1)));
        }

        return imports;
    });

    /// <param name="values">The account's id first.</param>
    /// <returns>False if there was no room.</returns>
    private Task<bool> AddAsync(string sql, CancellationToken cancellationToken, params object[] values) => StorageCall.RunAsync(async () =>
    {
        // Two statements in one trip and one transaction: the second sees what whoever held the lock has added.
        await using var batch = dataSource.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(LockAccount) { Parameters = { new NpgsqlParameter { Value = values[0] } } });
        var insert = new NpgsqlBatchCommand(sql);
        Fill(insert.Parameters, values);
        batch.BatchCommands.Add(insert);
        return await batch.ExecuteNonQueryAsync(cancellationToken) > 0;
    });

    private Task RemoveAsync(string sql, CancellationToken cancellationToken, params object[] values) => StorageCall.RunAsync(async () =>
    {
        await using var command = dataSource.CreateCommand(sql);
        Fill(command.Parameters, values);
        await command.ExecuteNonQueryAsync(cancellationToken);
    });

    private static UserPreferences ReadPreferences(NpgsqlDataReader reader) => new(
        reader.IsDBNull(0) ? null : reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetBoolean(2),
        reader.GetInt32(3));

    private static void AddPreferences(NpgsqlParameterCollection parameters, string? language, string? theme, bool? showOdds)
    {
        parameters.Add(new() { Value = (object?)language ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        parameters.Add(new() { Value = (object?)theme ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        parameters.Add(new() { Value = (object?)showOdds ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Boolean });
    }

    private static void Fill(NpgsqlParameterCollection parameters, params object[] values)
    {
        foreach (var value in values)
        {
            parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value });
        }
    }
}
