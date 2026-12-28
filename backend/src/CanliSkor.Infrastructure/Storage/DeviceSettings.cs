using CanliSkor.Core.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// The columns the tables of subscribers got later: whom a subscriber follows (migration 0005), when it is not to be
/// disturbed and whether it may hear a score (0006). A database that hasn't had one of the migrations yet is read and
/// written all the same, only without what that one brings.
/// </summary>
internal static class DeviceSettings
{
    /// <summary>To be read with <see cref="Read"/>; {0} is the table. As part of the whole row, so a column that isn't there is just null.</summary>
    public const string Columns =
        "(to_jsonb({0}) ->> 'quiet_from')::int, (to_jsonb({0}) ->> 'quiet_to')::int, coalesce((to_jsonb({0}) ->> 'hide_scores')::boolean, false)";

    private const int WithPlayers = 5;
    private const int WithSettings = 6;

    /// <param name="column">The first of the three.</param>
    public static (QuietHours? Quiet, bool HideScores) Read(NpgsqlDataReader reader, int column) => (
        QuietHours.Between(reader.IsDBNull(column) ? null : reader.GetInt32(column), reader.IsDBNull(column + 1) ? null : reader.GetInt32(column + 1)),
        reader.GetBoolean(column + 2));

    public static NpgsqlParameter[] Write(PushSubscriber subscriber) =>
    [
        new() { Value = (object?)subscriber.Quiet?.From ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Smallint },
        new() { Value = (object?)subscriber.Quiet?.To ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Smallint },
        new() { Value = subscriber.HideScores },
    ];

    /// <summary>
    /// Writes a subscriber with as many of the later columns as there are.
    /// </summary>
    /// <param name="write">Gets whether to write the players, and whether the settings.</param>
    /// <returns>
    /// Whether something the subscriber has was left out. It is lost with a restart, until the browser's next visit.
    /// </returns>
    public static async Task<bool> WriteAsync(PushSubscriber subscriber, Func<bool, bool, Task> write)
    {
        for (var migration = WithSettings; ; migration--)
        {
            try
            {
                await write(migration >= WithPlayers, migration >= WithSettings);
                return (migration < WithPlayers && subscriber.Players.Count > 0)
                    || (migration < WithSettings && (subscriber.Quiet is not null || subscriber.HideScores));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedColumn && migration >= WithPlayers)
            {
            }
        }
    }
}
