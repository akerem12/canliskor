using System.Globalization;
using System.Text;
using CanliSkor.Core.Domain;

namespace CanliSkor.Api.Contracts;

/// <summary>
/// A match as an entry for the calendar of a phone or computer (iCalendar, RFC 5545). It never says the score: somebody
/// may add a match they are going to watch later.
/// </summary>
public static class MatchCalendar
{
    /// <summary>Both halves, the break and what is added on; nobody knows of extra time before.</summary>
    private static readonly TimeSpan Length = TimeSpan.FromHours(2);

    /// <summary>What a line may have, in bytes and without its end.</summary>
    private const int MaxLineBytes = 75;

    /// <returns>Null for a match that isn't played as planned, or whose time hasn't been set.</returns>
    /// <param name="siteUrl">The site's own address, for a link to the match; null leaves it out.</param>
    public static string? Write(MatchDetail detail, string? siteUrl, DateTimeOffset now)
    {
        var match = detail.Match;
        if (!match.IsTimeSet || match.Status is MatchStatus.Postponed or MatchStatus.Cancelled)
        {
            return null;
        }

        var place = string.Join(", ", new[] { detail.Info?.Venue ?? match.Venue, detail.Info?.City }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var link = siteUrl is null
            ? null
            : $"{siteUrl.TrimEnd('/')}/?league={Uri.EscapeDataString(match.LeagueCode)}&match={Uri.EscapeDataString(match.Id)}";

        var file = new StringBuilder();
        void Line(string name, string value) => AppendFolded(file, $"{name}:{value}");

        Line("BEGIN", "VCALENDAR");
        Line("VERSION", "2.0");
        Line("PRODID", "-//CanliSkor//Matches//EN");
        Line("BEGIN", "VEVENT");
        // The same for as long as the match exists: added again after it was moved, it takes the old entry's place.
        Line("UID", $"match-{match.Id}@canliskor");
        Line("DTSTAMP", Moment(now));
        Line("DTSTART", Moment(match.KickoffUtc));
        Line("DTEND", Moment(match.KickoffUtc + Length));
        Line("SUMMARY", Text($"{match.HomeTeam.Name} - {match.AwayTeam.Name}"));
        if (place.Length > 0)
        {
            Line("LOCATION", Text(place));
        }

        if (link is not null)
        {
            Line("DESCRIPTION", Text(link));
            Line("URL", link);
        }

        Line("END", "VEVENT");
        Line("END", "VCALENDAR");
        return file.ToString();
    }

    private static string Moment(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Names come from the data source: none of them can end a line and begin one of its own.</summary>
    private static string Text(string value) => string.Concat(value.Select(c => c switch
    {
        '\\' or ';' or ',' => $"\\{c}",
        _ when char.IsControl(c) => " ",
        _ => c.ToString(),
    }));

    /// <summary>A longer line goes on in the next one after a space, never in the middle of a character.</summary>
    private static void AppendFolded(StringBuilder file, string line)
    {
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > MaxLineBytes)
            {
                file.Append("\r\n ");
                bytes = 1;
            }

            file.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }

        file.Append("\r\n");
    }
}
