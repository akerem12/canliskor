using System.Text;
using CanliSkor.Api.Contracts;
using CanliSkor.Core.Domain;

namespace CanliSkor.Api.Tests;

public class MatchCalendarTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 5, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = new(2027, 1, 17, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_match_is_one_entry_of_two_hours()
    {
        var file = MatchCalendar.Write(Detail(Match(), new MatchInfo("RAMS Park", "Istanbul", null, null, null)), "https://example.org/", Now);

        Assert.Equal(
            """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//CanliSkor//Matches//EN
            BEGIN:VEVENT
            UID:match-77@canliskor
            DTSTAMP:20261228T090507Z
            DTSTART:20270117T170000Z
            DTEND:20270117T190000Z
            SUMMARY:Galatasaray - Fenerbahçe
            LOCATION:RAMS Park\, Istanbul
            DESCRIPTION:https://example.org/?league=tur.1&match=77
            URL:https://example.org/?league=tur.1&match=77
            END:VEVENT
            END:VCALENDAR

            """.ReplaceLineEndings("\r\n"), file);
    }

    [Fact]
    public void What_is_not_known_is_left_out_and_the_score_never_said()
    {
        var file = MatchCalendar.Write(Detail(Match() with { Status = MatchStatus.Live, Score = new Score(4, 3) }), siteUrl: null, Now)!;

        Assert.DoesNotContain("LOCATION", file, StringComparison.Ordinal);
        Assert.DoesNotContain("URL", file, StringComparison.Ordinal);
        Assert.DoesNotContain("4", file.Split("SUMMARY")[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MatchStatus.Postponed, true)]
    [InlineData(MatchStatus.Cancelled, true)]
    [InlineData(MatchStatus.Scheduled, false)]
    public void A_match_without_a_time_of_its_own_is_no_entry(MatchStatus status, bool isTimeSet) =>
        Assert.Null(MatchCalendar.Write(Detail(Match() with { Status = status, IsTimeSet = isTimeSet }), null, Now));

    [Fact]
    public void Names_can_not_add_lines_of_their_own_and_long_ones_are_folded()
    {
        var name = $"{new string('ş', 60)}\r\nATTENDEE:x; y, z\\";
        var file = MatchCalendar.Write(Detail(Match() with { HomeTeam = new Team("1", name, name, null) }), null, Now)!;

        var lines = file.Split("\r\n");
        Assert.DoesNotContain(lines, line => line.StartsWith("ATTENDEE", StringComparison.Ordinal));
        Assert.All(lines, line => Assert.InRange(Encoding.UTF8.GetByteCount(line), 0, 75));
        Assert.Contains($"SUMMARY:{new string('ş', 60)}  ATTENDEE:x\\; y\\, z\\\\ - Fenerbahçe", file.Replace("\r\n ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static MatchDetail Detail(Match match, MatchInfo? info = null) => new(match, [], [], Info: info);

    private static Match Match() => new(
        "77", "tur.1", Kickoff, MatchStatus.Scheduled, null,
        new Team("432", "Galatasaray", "Galatasaray", null), new Team("436", "Fenerbahçe", "Fenerbahçe", null), null);
}
