using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure.Tests.Transfermarkt;

public class TransfermarktMatcherTests
{
    [Fact]
    public void Matches_turkish_european_and_south_american_club_names()
    {
        List<TmQuickTeam> candidates =
        [
            new("141", "Galatasaray"),
            new("114", "Beşiktaş JK"),
            new("36", "Fenerbahçe"),
            new("131", "FC Barcelona"),
            new("11", "Arsenal FC"),
        ];

        Assert.Equal("141", TransfermarktMatcher.MatchClubId("Galatasaray", candidates));
        Assert.Equal("114", TransfermarktMatcher.MatchClubId("Besiktas", candidates));
        Assert.Equal("36", TransfermarktMatcher.MatchClubId("Fenerbahce", candidates));
        Assert.Equal("131", TransfermarktMatcher.MatchClubId("Barcelona", candidates));
        Assert.Equal("11", TransfermarktMatcher.MatchClubId("Arsenal", candidates));
    }

    [Fact]
    public void Matches_players_across_accents_initials_and_jersey_numbers()
    {
        List<TmQuickPlayer> squad =
        [
            new("401923", "Victor Osimhen", "45"),
            new("357164", "Rafael Leão", "10"),
            new("100", "Emre Akbaba", "20"),
            new("200", "Ali Akbaba", "7"),
        ];

        Assert.Equal("401923", TransfermarktMatcher.MatchPlayerId("Victor Osimhen", "45", squad));
        Assert.Equal("357164", TransfermarktMatcher.MatchPlayerId("Rafael Leao", null, squad));
        Assert.Equal("200", TransfermarktMatcher.MatchPlayerId("A. Akbaba", "7", squad));
        Assert.Null(TransfermarktMatcher.MatchPlayerId("Completely Unknown Player", "99", squad));
    }

    [Fact]
    public void Maps_supported_espn_leagues_to_transfermarkt_codes()
    {
        Assert.Equal("TR1", TransfermarktMatcher.ToCompetitionCode("tur.1"));
        Assert.Equal("GB1", TransfermarktMatcher.ToCompetitionCode("eng.1"));
        Assert.Equal("ES1", TransfermarktMatcher.ToCompetitionCode("esp.1"));
        Assert.Equal("CL", TransfermarktMatcher.ToCompetitionCode("uefa.champions"));
        Assert.Null(TransfermarktMatcher.ToCompetitionCode("fifa.friendly"));
    }

    [Fact]
    public void Formats_compact_money_and_filters_default_portraits()
    {
        Assert.Equal("€65.00M", TransfermarktMatcher.FormatMoney(new TmCompactMoney("€", "65.00", "M")));
        Assert.Null(TransfermarktMatcher.FormatMoney(new TmCompactMoney("€", "", "M")));
        Assert.Equal(
            "https://img.a.transfermarkt.technology/portrait/big/401923-1.jpg",
            TransfermarktMatcher.ValidPortraitUrl("https://img.a.transfermarkt.technology/portrait/big/401923-1.jpg"));
        Assert.Null(TransfermarktMatcher.ValidPortraitUrl("https://img.a.transfermarkt.technology/portrait/big/default.jpg"));
        Assert.Null(TransfermarktMatcher.ValidPortraitUrl("http://insecure.example/a.jpg"));
    }

    [Fact]
    public void Merges_injuries_and_absences_marking_recent_unclosed_entries_current()
    {
        var today = new DateOnly(2026, 12, 19);
        var injuries = new List<TmInjuryRecord>
        {
            new("Arthroscopy", "2026-11-03", null, 8, new TmDurationDetails("Unknown")),
            new("Old unclosed issue", "2022-01-10", null, 2, new TmDurationDetails("Unknown")),
            new("Groin strain", "2026-09-04", "2026-10-06", 3, new TmDurationDetails("1 Month, 2 Days")),
        };
        var absences = new List<TmInjuryRecord>
        {
            new("Red card suspension", "2026-12-09", null, 0, new TmDurationDetails("Unknown"), "CL"),
            new("Yellow card suspension", "2026-05-10", "2026-05-18", 1, new TmDurationDetails("8 Days"), "TR1"),
            new("special leave", "2026-05-16", "2026-05-18", 1, new TmDurationDetails("2 Days"), "TR1"),
        };

        var merged = TransfermarktMatcher.MergeInjuries(injuries, absences, today);

        Assert.Equal(6, merged.Count);
        Assert.Contains(merged, i => i.Name == "Arthroscopy" && i.IsCurrent && i.Category == AbsenceCategory.Injury && i.Competition is null);
        Assert.Contains(merged, i => i.Name == "Old unclosed issue" && !i.IsCurrent && i.Category == AbsenceCategory.Injury);
        Assert.Contains(merged, i => i.Name == "Red card suspension" && i.IsCurrent && i.Category == AbsenceCategory.RedCardSuspension && i.Competition == "UEFA Champions League");
        Assert.Contains(merged, i => i.Name == "Yellow card suspension" && !i.IsCurrent && i.Category == AbsenceCategory.YellowCardSuspension && i.Competition == "Süper Lig");
        Assert.Contains(merged, i => i.Name == "special leave" && !i.IsCurrent && i.Category == AbsenceCategory.Absence && i.Competition == "Süper Lig");
    }

    [Fact]
    public void Maps_transfer_history_with_club_logos_fees_and_loan_flags()
    {
        var clubs = new Dictionary<string, TmClubBrief>
        {
            ["141"] = new("141", "Galatasaray", "https://tmssl.akamaized.net/images/wappen/head/141.png"),
            ["6195"] = new("6195", "SSC Napoli", "https://tmssl.akamaized.net/images/wappen/head/6195.png"),
        };
        List<TmTransferItem> items =
        [
            new(
                new TmTransferParty("6195"),
                new TmTransferParty("141"),
                new TmTransferDetails("2025-07-31T00:00:00+02:00", new TmMoneyValue(new TmCompactMoney("€", "75.00", "M")), new TmTransferSeason("25/26")),
                new TmTransferType("STANDARD", "", "")),
            new(
                new TmTransferParty("6195"),
                new TmTransferParty("141"),
                new TmTransferDetails("2024-09-04T00:00:00+02:00", null, new TmTransferSeason("24/25")),
                new TmTransferType("ACTIVE_LOAN_TRANSFER", "loan transfer", "loan transfer")),
        ];

        var mapped = TransfermarktMatcher.MapTransfers(items, clubs);

        Assert.Equal(2, mapped.Count);
        Assert.Equal("25/26", mapped[0].Season);
        Assert.Equal("2025-07-31", mapped[0].Date);
        Assert.Equal("SSC Napoli", mapped[0].FromClub);
        Assert.Equal("Galatasaray", mapped[0].ToClub);
        Assert.Equal("€75.00M", mapped[0].Fee);
        Assert.False(mapped[0].IsLoan);
        Assert.True(mapped[1].IsLoan);
        Assert.Equal("loan transfer", mapped[1].Fee);
    }

    [Fact]
    public void Extracts_earliest_joined_club_date_from_current_assignment()
    {
        List<TmClubAssignment> assignments =
        [
            new("6195", "previous", "2020-09-20", "2020-09-01"),
            new("141", "current", "2024-09-14", "2025-07-31"),
        ];

        Assert.Equal(new DateOnly(2024, 9, 14), TransfermarktMatcher.ExtractJoinedClubDate(assignments));
        Assert.Equal(new DateOnly(2026, 8, 20), TransfermarktMatcher.ExtractJoinedClubDate([new("141", "current", "2026-08-29", "2026-08-20")]));
        Assert.Null(TransfermarktMatcher.ExtractJoinedClubDate([]));
        Assert.Null(TransfermarktMatcher.ExtractJoinedClubDate(null));
    }
}
