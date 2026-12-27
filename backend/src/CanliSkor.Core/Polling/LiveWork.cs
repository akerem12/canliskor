namespace CanliSkor.Core.Polling;

/// <summary>
/// Marks what runs for the live scores and the notifications, so the requests it makes to a data source are told
/// apart from those a visitor's page makes. Visitors opening many pages must never use up what the live scores need.
/// </summary>
public static class LiveWork
{
    private static readonly AsyncLocal<bool> Current = new();

    /// <summary>True inside <see cref="Begin"/>, also in the calls made from there.</summary>
    public static bool IsCurrent => Current.Value;

    /// <summary>Dispose the result at the end of the round.</summary>
    public static IDisposable Begin()
    {
        var before = Current.Value;
        Current.Value = true;
        return new Scope(before);
    }

    private sealed class Scope(bool before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
