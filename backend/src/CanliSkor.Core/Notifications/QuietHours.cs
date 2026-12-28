using CanliSkor.Core.Time;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// The hours in which a device isn't notified, on Istanbul's clock like every other time on the site: from the beginning
/// of <paramref name="From"/> to the beginning of <paramref name="To"/>, across midnight if that is earlier.
/// </summary>
public sealed record QuietHours(int From, int To)
{
    /// <returns>Null unless both are hours of the day and differ: the same twice could mean the whole day or none of it.</returns>
    public static QuietHours? Between(int? from, int? to) =>
        from is >= 0 and <= 23 && to is >= 0 and <= 23 && from != to ? new QuietHours(from.Value, to.Value) : null;

    public bool Contains(DateTimeOffset moment)
    {
        var hour = IstanbulTime.ToIstanbul(moment).Hour;
        return From < To ? hour >= From && hour < To : hour >= From || hour < To;
    }
}
