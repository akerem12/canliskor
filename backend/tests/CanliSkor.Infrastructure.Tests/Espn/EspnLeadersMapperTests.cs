using System.Text.Json;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;

namespace CanliSkor.Infrastructure.Tests.Espn;

public class EspnLeadersMapperTests
{
    [Fact]
    public void ParseLeagueRoot_reads_name_and_prefers_season_type_leaders_ref()
    {
        using var doc = JsonDocument.Parse("""
        {
          "displayName": "Turkish Super Lig",
          "season": {
            "leaders": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/leaders" },
            "type": {
              "leaders": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/types/1/leaders?lang=en&region=us" }
            }
          }
        }
        """);

        var (name, url) = EspnLeadersMapper.ParseLeagueRoot(doc.RootElement, "tur.1");

        Assert.Equal("Turkish Super Lig", name);
        Assert.Equal("https://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/types/1/leaders?lang=en&region=us", url);
    }

    [Fact]
    public void ExtractRawLeaders_parses_goalsLeaders_and_assistsLeaders_with_short_and_long_formats()
    {
        using var doc = JsonDocument.Parse("""
        {
          "categories": [
            {
              "name": "goalsLeaders",
              "leaders": [
                {
                  "displayValue": "Matches: 16, Goals: 16",
                  "shortDisplayValue": "M: 16, G: 16: A: 4",
                  "value": 16.0,
                  "athlete": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/athletes/356402?lang=en" },
                  "team": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/teams/132335?lang=en" }
                },
                {
                  "displayValue": "Matches: 10, Goals: 0",
                  "value": 0.0,
                  "athlete": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/athletes/999?lang=en" },
                  "team": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/teams/1?lang=en" }
                }
              ]
            },
            {
              "name": "assistsLeaders",
              "leaders": [
                {
                  "displayValue": "Matches: 16, Assists: 7",
                  "value": 7.0,
                  "athlete": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/athletes/268478?lang=en" },
                  "team": { "$ref": "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/teams/432?lang=en" }
                }
              ]
            }
          ]
        }
        """);

        var (scorers, assisters) = EspnLeadersMapper.ExtractRawLeaders(doc.RootElement);

        var scorer = Assert.Single(scorers);
        Assert.Equal("356402", scorer.PlayerId);
        Assert.Equal("132335", scorer.TeamId);
        Assert.Equal(16, scorer.Appearances);
        Assert.Equal(16, scorer.Goals);
        Assert.Equal(4, scorer.Assists);
        Assert.StartsWith("https://", scorer.AthleteUrl);

        var assister = Assert.Single(assisters);
        Assert.Equal("268478", assister.PlayerId);
        Assert.Equal("432", assister.TeamId);
        Assert.Equal(16, assister.Appearances);
        Assert.Equal(0, assister.Goals);
        Assert.Equal(7, assister.Assists);
    }

    [Fact]
    public void ExtractRawLeaders_falls_back_to_goals_and_assists_and_caps_at_15()
    {
        var items = string.Join(",", Enumerable.Range(1, 20).Select(i => $$"""
            {
              "displayValue": "{{21 - i}}",
              "value": {{21 - i}},
              "athlete": { "$ref": "https://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/athletes/{{i}}" },
              "team": { "$ref": "https://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons/2026/teams/432" }
            }
            """));
        using var doc = JsonDocument.Parse($$"""
        {
          "categories": [
            { "name": "goals", "leaders": [{{items}}] },
            { "name": "assists", "leaders": [{{items}}] }
          ]
        }
        """);

        var (scorers, assisters) = EspnLeadersMapper.ExtractRawLeaders(doc.RootElement);

        Assert.Equal(EspnLeadersMapper.MaxLeadersPerCategory, scorers.Count);
        Assert.Equal(EspnLeadersMapper.MaxLeadersPerCategory, assisters.Count);
        Assert.Equal(20, scorers[0].Goals);
        Assert.Equal(20, assisters[0].Assists);
    }

    [Fact]
    public void ParseAthlete_and_ParseTeam_extract_names_positions_and_default_logo()
    {
        using var athleteDoc = JsonDocument.Parse("""
        {
          "displayName": "Gift Orban",
          "position": { "abbreviation": "F" }
        }
        """);
        using var teamDoc = JsonDocument.Parse("""
        {
          "id": "132335",
          "displayName": "Amed SFK",
          "shortDisplayName": "Amed SFK",
          "logos": [
            { "href": "https://logo/dark.png", "rel": ["full", "dark"] },
            { "href": "https://logo/default.png", "rel": ["full", "default"] }
          ]
        }
        """);

        var athlete = EspnLeadersMapper.ParseAthlete(athleteDoc.RootElement);
        var team = EspnLeadersMapper.ParseTeam(teamDoc.RootElement, "fallback");

        Assert.Equal(("Gift Orban", PlayerPosition.Forward), athlete);
        Assert.Equal(new Team("132335", "Amed SFK", "Amed SFK", "https://logo/default.png"), team);
    }

    [Fact]
    public void BuildLeaders_skips_unresolved_entries_and_EspnCorrections_fixes_gabriel_sara()
    {
        var galatasaray = new Team("432", "Galatasaray", "Galatasaray", "https://logo/432.png");
        var wrongClub = new Team("999", "FC Imabari", "FC Imabari", null);

        var built = EspnLeadersMapper.BuildLeaders(
            "tur.1",
            "Turkish Super Lig",
            [new("1", "https://a/1", "999", "https://t/999", 10, 8, 1), new("missing", "https://a/m", "432", "https://t/432", 5, 4, 0)],
            [new("268478", "https://a/268478", "999", "https://t/999", 16, 3, 7)],
            new Dictionary<string, (string, PlayerPosition?)>
            {
                ["1"] = ("Striker One", PlayerPosition.Forward),
                ["268478"] = ("Gabriel Gomes", PlayerPosition.Defender),
            },
            new Dictionary<string, Team> { ["999"] = wrongClub, ["432"] = galatasaray });

        Assert.Single(built.Scorers);
        var fixedLeaders = EspnCorrections.Apply(built);

        var assister = Assert.Single(fixedLeaders.Assisters);
        Assert.Equal("Gabriel Sara", assister.PlayerName);
        Assert.Equal(PlayerPosition.Midfielder, assister.Position);
        Assert.Equal("Galatasaray", assister.Team.Name);
        Assert.Equal(7, assister.Assists);
    }
}
