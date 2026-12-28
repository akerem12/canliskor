namespace CanliSkor.Core.Notifications;

/// <summary>
/// What somebody who follows a player wants to hear about them, each on its own. Together they are one number, and that
/// number is in the database: values are only ever added, never changed.
/// </summary>
[Flags]
public enum PlayerAlerts
{
    None = 0,

    /// <summary>In the starting eleven.</summary>
    Start = 1,

    Bench = 2,

    /// <summary>Coming on as a substitute.</summary>
    On = 4,

    /// <summary>A goal of theirs, penalties included. An own goal isn't one.</summary>
    Goal = 8,

    Assist = 16,

    /// <summary>Yellow or red.</summary>
    Card = 32,

    /// <summary>Taken off for a substitute. Being sent off is a card.</summary>
    Off = 64,

    /// <summary>The rating once it is final, about an hour after the match.</summary>
    Rating = 128,

    /// <summary>Man of the match.</summary>
    Best = 256,

    All = Start | Bench | On | Goal | Assist | Card | Off | Rating | Best,
}

/// <summary>The names pages use for them.</summary>
public static class PlayerAlertNames
{
    private static readonly (PlayerAlerts Alert, string Name)[] Names =
        [.. Enum.GetValues<PlayerAlerts>().Where(alert => alert is not (PlayerAlerts.None or PlayerAlerts.All)).Select(alert => (alert, alert.ToString().ToLowerInvariant()))];

    public static IReadOnlyList<string> Of(PlayerAlerts alerts) => [.. Names.Where(entry => alerts.HasFlag(entry.Alert)).Select(entry => entry.Name)];

    /// <summary>A name that isn't known is left out: a newer page may know more than this server.</summary>
    public static PlayerAlerts Parse(IEnumerable<string?>? names) =>
        (names ?? []).Aggregate(PlayerAlerts.None, (sum, name) => sum | Names.FirstOrDefault(entry => entry.Name == name).Alert);
}
