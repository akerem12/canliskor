namespace CanliSkor.Api.Security;

/// <summary>
/// "iPhone · Safari": what somebody recognises their own device by in the list of sessions. Made up of a few known
/// words; the browser's full description of itself, which can tell people apart, is never kept.
/// </summary>
public static class DeviceNames
{
    // The order matters: Edge and Opera also call themselves Chrome, and Chrome calls itself Safari.
    private static readonly (string Sign, string Name)[] Browsers =
    [
        ("Edg", "Edge"), ("OPR/", "Opera"), ("SamsungBrowser", "Samsung Internet"), ("Firefox", "Firefox"), ("FxiOS", "Firefox"),
        ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari"),
    ];

    private static readonly (string Sign, string Name)[] Systems =
    [
        ("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"), ("Macintosh", "Mac"), ("CrOS", "Chromebook"), ("Linux", "Linux"),
    ];

    public static string? From(string? userAgent, bool isApp)
    {
        var system = Find(Systems, userAgent);
        var browser = isApp ? "CanlıSkor" : Find(Browsers, userAgent);
        return (system, browser) switch
        {
            (null, null) => null,
            (null, _) => browser,
            (_, null) => system,
            _ => $"{system} · {browser}",
        };
    }

    private static string? Find((string Sign, string Name)[] known, string? userAgent) =>
        userAgent is null ? null : known.FirstOrDefault(entry => userAgent.Contains(entry.Sign, StringComparison.Ordinal)).Name;
}
