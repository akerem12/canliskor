using System.Text.Json;
using CanliSkor.Core.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>The players a subscriber follows, as they are in a "player_alerts" column: {"45843": 511}.</summary>
internal static class FollowedPlayers
{
    private static readonly Dictionary<string, PlayerAlerts> Nobody = [];

    public static NpgsqlParameter Write(IReadOnlyDictionary<string, PlayerAlerts> players) =>
        new() { Value = JsonSerializer.Serialize(players.ToDictionary(player => player.Key, player => (int)player.Value)), NpgsqlDbType = NpgsqlDbType.Jsonb };

    /// <param name="column">Which column; empty in it is nobody, and so is a table without it.</param>
    public static IReadOnlyDictionary<string, PlayerAlerts> Read(NpgsqlDataReader reader, int column) => reader.IsDBNull(column)
        ? Nobody
        : JsonSerializer.Deserialize<Dictionary<string, int>>(reader.GetString(column))!.ToDictionary(player => player.Key, player => (PlayerAlerts)player.Value);
}
