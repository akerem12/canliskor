using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Portraits;

namespace CanliSkor.Infrastructure.Tests.Portraits;

public class PortraitMatcherTests
{
    [Fact]
    public void Matches_ea_teams_with_league_preference_diacritics_and_aliases()
    {
        List<EaTeamIndexEntry> teams =
        [
            new(325, "Galatasaray", "68"),
            new(326, "Fenerbahçe", "68"),
            new(11, "Manchester Utd", "13"),
            new(10, "Manchester City", "13"),
            new(18, "Spurs", "13"),
            new(999, "Galatasaray", "99"),
        ];

        Assert.Equal(325, PortraitMatcher.MatchEaTeamId("Galatasaray", "tur.1", teams));
        Assert.Equal(326, PortraitMatcher.MatchEaTeamId("Fenerbahce", "tur.1", teams));
        Assert.Equal(11, PortraitMatcher.MatchEaTeamId("Manchester United", "eng.1", teams));
        Assert.Equal(10, PortraitMatcher.MatchEaTeamId("Manchester City", "eng.1", teams));
        Assert.Equal(18, PortraitMatcher.MatchEaTeamId("Tottenham Hotspur", "eng.1", teams));
        Assert.Null(PortraitMatcher.MatchEaTeamId("Completely Fictional Club", "tur.1", teams));
    }

    [Fact]
    public void Matches_tsdb_soccer_teams_and_ignores_other_sports()
    {
        List<TsdbTeamItem> items =
        [
            new("900", "Galatasaray", null, "Basketball"),
            new("133804", "Galatasaray", "Galatasaray SK, Gala", "Soccer"),
            new("133604", "Arsenal", "Arsenal FC, Gunners", "Soccer"),
        ];

        Assert.Equal("133804", PortraitMatcher.MatchTsdbTeamId("Galatasaray", items));
        Assert.Equal("133604", PortraitMatcher.MatchTsdbTeamId("Arsenal FC", items));
        Assert.Null(PortraitMatcher.MatchTsdbTeamId("Unknown FC", items));
    }

    [Fact]
    public void Matches_players_by_common_name_diacritics_jersey_and_prefers_shoulders_cutout()
    {
        List<PortraitCandidate> candidates =
        [
            new("Victor Osimhen", null, null, "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p232293.png", IsShouldersCutout: false),
            new("Victor Osimhen", null, "45", "https://r2.thesportsdb.com/images/media/player/cutout/lw0qcf1769177786.png", IsShouldersCutout: true),
            new("António Simão Muanza", "Maestro", null, "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p700001.png", IsShouldersCutout: false),
            new("Barış Alper Yılmaz", null, "53", "https://r2.thesportsdb.com/images/media/player/cutout/bmtzkn1717532810.png", IsShouldersCutout: true),
            new("Ali Akbaba", null, "7", "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p100.png", IsShouldersCutout: false),
            new("Emre Akbaba", null, "20", "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p200.png", IsShouldersCutout: false),
        ];

        var osimhen = PortraitMatcher.MatchPlayerCutout("Victor Osimhen", "45", candidates);
        Assert.NotNull(osimhen);
        Assert.True(osimhen.IsShouldersCutout);
        Assert.Contains("thesportsdb.com", osimhen.PhotoUrl, StringComparison.Ordinal);

        var maestro = PortraitMatcher.MatchPlayerCutout("Maestro", null, candidates);
        Assert.NotNull(maestro);
        Assert.Equal("António Simão Muanza", maestro.Name);

        var baris = PortraitMatcher.MatchPlayerCutout("Baris Alper Yilmaz", "53", candidates);
        Assert.NotNull(baris);
        Assert.True(baris.IsShouldersCutout);

        var akbaba = PortraitMatcher.MatchPlayerCutout("A. Akbaba", "7", candidates);
        Assert.NotNull(akbaba);
        Assert.Equal("Ali Akbaba", akbaba.Name);
    }

    [Fact]
    public void Picks_tsdb_search_cutout_skipping_retired_and_preferring_matching_club()
    {
        List<TsdbPlayerItem> items =
        [
            new("Baris Alper Yilmaz", "_Retired-Soccer", "Soccer", null, "https://r2.thesportsdb.com/images/media/player/cutout/retired.png"),
            new("Barış Alper Yılmaz", "Other Club", "Soccer", null, "https://r2.thesportsdb.com/images/media/player/cutout/other.png"),
            new("Barış Alper Yılmaz", "Galatasaray", "Soccer", "53", "https://r2.thesportsdb.com/images/media/player/cutout/gs.png"),
            new("Barış Alper Yılmaz", "Galatasaray", "Basketball", null, "https://r2.thesportsdb.com/images/media/player/cutout/bball.png"),
            new("Barış Alper Yılmaz", "Galatasaray", "Soccer", "53", null),
        ];

        var url = PortraitMatcher.PickTsdbSearchCutout("Baris Alper Yilmaz", "Galatasaray", items);
        Assert.Equal("https://r2.thesportsdb.com/images/media/player/cutout/gs.png", url);
    }

    [Fact]
    public void Applies_cutouts_to_lineups_and_squad_keeping_transfermarkt_fallback()
    {
        var tmFallback = "https://img.a.transfermarkt.technology/portrait/big/999-1.jpg";
        var eaCutout = "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p232293.png";
        var tsdbCutout = "https://r2.thesportsdb.com/images/media/player/cutout/bmtzkn1717532810.png";
        var coachPhoto = "https://img.a.transfermarkt.technology/portrait/big/coach-1.jpg";

        var emptyStats = new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var matchedStarter = new LineupPlayer("1", "Victor Osimhen", "Osimhen", "45", PlayerPosition.Forward, null, null, emptyStats, null, 90, tmFallback);
        var unmatchedBench = new LineupPlayer("2", "Youth Player", "Youth", "88", PlayerPosition.Midfielder, null, null, emptyStats, null, null, tmFallback);
        var homeLineup = new TeamLineup("4-2-3-1", "#a90432", [[matchedStarter]], [unmatchedBench], new CoachInfo("Okan Buruk", 52, coachPhoto, null, null));
        var awayLineup = new TeamLineup("4-4-2", "#ffffff", [], [], null);

        var homeTeam = new Team("1", "Galatasaray", "GAL", null);
        var awayTeam = new Team("2", "Alanyaspor", "ALA", null);
        var match = new Match("m1", "tur.1", DateTimeOffset.UtcNow, MatchStatus.Finished, null, homeTeam, awayTeam, new Score(1, 0));
        var detail = new MatchDetail(match, [], [], new MatchLineups(homeLineup, awayLineup));

        List<PortraitCandidate> cutouts =
        [
            new("Victor Osimhen", null, "45", eaCutout, IsShouldersCutout: false),
            new("Barış Alper Yılmaz", null, "53", tsdbCutout, IsShouldersCutout: true),
        ];

        var updatedDetail = PlayerPortraitService.ApplyToMatchDetail(detail, cutouts, []);
        Assert.Equal(eaCutout, updatedDetail.Lineups!.Home.Rows[0][0].PhotoUrl);
        Assert.Equal(tmFallback, updatedDetail.Lineups.Home.Bench[0].PhotoUrl);
        Assert.Equal(coachPhoto, updatedDetail.Lineups.Home.Coach!.PhotoUrl);

        var squad = new Squad("tur.1", "1", "Galatasaray",
        [
            new SquadPlayer("10", "Barış Alper Yılmaz", "53", PlayerPosition.Forward, 26, "Türkiye", null, null, tmFallback, null),
            new SquadPlayer("11", "Youth Player", "88", PlayerPosition.Midfielder, 18, "Türkiye", null, null, tmFallback, null),
        ]);

        var updatedSquad = PlayerPortraitService.ApplyToSquad(squad, cutouts);
        Assert.Equal(tsdbCutout, updatedSquad.Players[0].PhotoUrl);
        Assert.Equal(tmFallback, updatedSquad.Players[1].PhotoUrl);
    }

    [Fact]
    public void Extracts_tsdb_upload_dates_and_ea_season_cutoffs()
    {
        Assert.Equal(
            new DateOnly(2025, 8, 9),
            PortraitMatcher.ExtractTsdbUploadDate("https://r2.thesportsdb.com/images/media/player/cutout/ywp4b51754727860.png"));
        Assert.Equal(
            new DateOnly(2018, 2, 11),
            PortraitMatcher.ExtractTsdbUploadDate("https://r2.thesportsdb.com/images/media/player/cutout/sztk8j1518383943.png"));
        Assert.Equal(
            new DateOnly(2026, 1, 23),
            PortraitMatcher.ExtractTsdbUploadDate("https://r2.thesportsdb.com/images/media/player/cutout/lw0qcf1769177786.png"));
        Assert.Equal(
            new DateOnly(2024, 8, 15),
            PortraitMatcher.ExtractEaSeasonCutoff("https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p232293.png?padding=0.7"));
        Assert.Equal(
            new DateOnly(2025, 8, 15),
            PortraitMatcher.ExtractEaSeasonCutoff("https://ratings-images-prod.pulse.ea.com/FC26/full/player-portraits/p232293.png"));
    }

    [Fact]
    public void Rejects_stale_jerseys_before_club_join_date_or_too_old()
    {
        var today = new DateOnly(2026, 12, 20);
        var batrakovOld = new PortraitCandidate("Aleksey Batrakov", null, "83", "https://r2.thesportsdb.com/images/media/player/cutout/ywp4b51754727860.png", IsShouldersCutout: true);
        var fatihOld = new PortraitCandidate("Fatih Aksoy", null, "20", "https://r2.thesportsdb.com/images/media/player/cutout/sztk8j1518383943.png", IsShouldersCutout: true);
        var osimhenCurrent = new PortraitCandidate("Victor Osimhen", null, "45", "https://r2.thesportsdb.com/images/media/player/cutout/lw0qcf1769177786.png", IsShouldersCutout: true);
        var ugurcanEa25 = new PortraitCandidate("Uğurcan Çakır", null, "1", "https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p226300.png?padding=0.7", IsShouldersCutout: false);

        Assert.False(PortraitMatcher.IsCutoutFreshForClub(batrakovOld, new DateOnly(2026, 8, 20), today));
        Assert.False(PortraitMatcher.IsCutoutFreshForClub(fatihOld, null, today));
        Assert.False(PortraitMatcher.IsCutoutFreshForClub(ugurcanEa25, new DateOnly(2025, 9, 1), today));
        Assert.True(PortraitMatcher.IsCutoutFreshForClub(osimhenCurrent, new DateOnly(2024, 9, 14), today));
        Assert.Null(PortraitMatcher.MatchPlayerCutout("Aleksey Batrakov", "83", [batrakovOld], new DateOnly(2026, 8, 20), today));
    }

    [Fact]
    public void Picks_fotmob_id_strictly_matching_club_and_coach_flag()
    {
        var response = new FotMobSuggestResponse(
        [
            new FotMobSuggestGroup(
            [
                new FotMobSuggestOption("Aleksey Batrakov|1504343", new FotMobSuggestPayload("1504343", "Galatasaray", IsCoach: false)),
                new FotMobSuggestOption("Ruan Pablo|1664010", new FotMobSuggestPayload("1664010", "Bahia", IsCoach: false)),
                new FotMobSuggestOption("Okan Buruk|39781", new FotMobSuggestPayload("39781", "Galatasaray", IsCoach: true)),
            ]),
        ]);

        Assert.Equal("1504343", PortraitMatcher.PickFotMobId("Alexey Batrakov", "Galatasaray", isCoach: false, response));
        Assert.Null(PortraitMatcher.PickFotMobId("Ruan", "Alanyaspor", isCoach: false, response));
        Assert.Equal("39781", PortraitMatcher.PickFotMobId("Okan Buruk", "Galatasaray", isCoach: true, response));
        Assert.Null(PortraitMatcher.PickFotMobId("Okan Buruk", "Galatasaray", isCoach: false, response));
    }
}
