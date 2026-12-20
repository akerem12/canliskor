using System.Text.RegularExpressions;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure.Portraits;

/// <summary>Pure helpers matching ESPN clubs and players to transparent cutout portrait sources.</summary>
internal static partial class PortraitMatcher
{
    private const long MinTsdbUnixSeconds = 1_262_304_000; // 2010-01-01
    private const long MaxTsdbUnixSeconds = 2_208_988_800; // 2040-01-01

    [GeneratedRegex(@"(?<ts>\d{10})\.(?:png|jpe?g|webp)(?:$|\?)", RegexOptions.IgnoreCase)]
    private static partial Regex TsdbTimestampRegex();

    [GeneratedRegex(@"/FC(?<yy>\d{2})/", RegexOptions.IgnoreCase)]
    private static partial Regex EaSeasonRegex();
    private static readonly Dictionary<string, string> EaLeagueIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tur.1"] = "68",
        ["eng.1"] = "13",
        ["esp.1"] = "53",
        ["arg.1"] = "353",
        ["conmebol.libertadores"] = "1003",
        ["conmebol.sudamericana"] = "1014",
    };

    private static readonly HashSet<string> ClubNoiseWords = new(StringComparer.Ordinal)
    {
        "fc", "cf", "sk", "sc", "as", "ac", "ca", "cd", "fk", "jk", "club", "spor", "kulubu",
        "deportivo", "atletico", "sporting", "afc", "rc", "rcd", "ud", "sd", "sv", "bv", "ss", "ssc",
        "asociacion", "futbol", "football", "athletic", "clube",
    };

    private static readonly Dictionary<string, string> ClubAliases = new(StringComparer.Ordinal)
    {
        ["utd"] = "united",
        ["spurs"] = "tottenham",
        ["st"] = "saint",
    };

    public static string? ToEaLeagueId(string? espnLeagueCode) =>
        espnLeagueCode is not null && EaLeagueIds.TryGetValue(espnLeagueCode, out var id) ? id : null;

    public static string[] NormalizeClubTokens(string? name)
    {
        var normalized = TransfermarktMatcher.Normalize(name);
        if (normalized.Length == 0)
        {
            return [];
        }

        var tokens = normalized
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => ClubAliases.GetValueOrDefault(token, token))
            .ToArray();
        var filtered = tokens.Where(token => !ClubNoiseWords.Contains(token)).ToArray();
        return filtered.Length > 0 ? filtered : tokens;
    }

    public static int? MatchEaTeamId(string espnTeamName, string? espnLeagueCode, IReadOnlyList<EaTeamIndexEntry> teams)
    {
        var targetTokens = NormalizeClubTokens(espnTeamName);
        if (targetTokens.Length == 0 || teams.Count == 0)
        {
            return null;
        }

        var targetNorm = TransfermarktMatcher.Normalize(espnTeamName);
        var targetCore = string.Join(' ', targetTokens);
        var preferredLeagueId = ToEaLeagueId(espnLeagueCode);

        // Prefer a clean match inside the mapped EA league before scanning all men's leagues.
        if (preferredLeagueId is not null)
        {
            var inLeague = FindBestEaTeam(targetNorm, targetTokens, targetCore, teams.Where(t => string.Equals(t.LeagueId, preferredLeagueId, StringComparison.Ordinal)));
            if (inLeague.Id is not null && inLeague.Score >= 0.6)
            {
                return inLeague.Id;
            }
        }

        var overall = FindBestEaTeam(targetNorm, targetTokens, targetCore, teams);
        return overall.Score >= 0.6 ? overall.Id : null;
    }

    private static (int? Id, double Score) FindBestEaTeam(
        string targetNorm,
        string[] targetTokens,
        string targetCore,
        IEnumerable<EaTeamIndexEntry> candidates)
    {
        int? bestId = null;
        var bestScore = 0.0;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Label))
            {
                continue;
            }

            var score = ScoreClubName(targetNorm, targetTokens, targetCore, candidate.Label);
            if (score > bestScore)
            {
                bestScore = score;
                bestId = candidate.Id;
            }
        }

        return (bestId, bestScore);
    }

    public static string? MatchTsdbTeamId(string espnTeamName, IReadOnlyList<TsdbTeamItem> teams)
    {
        var targetTokens = NormalizeClubTokens(espnTeamName);
        if (targetTokens.Length == 0 || teams.Count == 0)
        {
            return null;
        }

        var targetNorm = TransfermarktMatcher.Normalize(espnTeamName);
        var targetCore = string.Join(' ', targetTokens);

        string? bestId = null;
        var bestScore = 0.0;

        foreach (var team in teams)
        {
            if (string.IsNullOrWhiteSpace(team.IdTeam)
                || !string.Equals(team.StrSport, "Soccer", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var names = new List<string>();
            if (!string.IsNullOrWhiteSpace(team.StrTeam))
            {
                names.Add(team.StrTeam);
            }

            if (!string.IsNullOrWhiteSpace(team.StrTeamAlternate))
            {
                names.AddRange(team.StrTeamAlternate.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            var score = names.Count > 0
                ? names.Max(name => ScoreClubName(targetNorm, targetTokens, targetCore, name))
                : 0.0;
            if (score > bestScore)
            {
                bestScore = score;
                bestId = team.IdTeam.Trim();
            }
        }

        return bestScore >= 0.65 ? bestId : null;
    }

    public static PortraitCandidate? MatchPlayerCutout(
        string playerName,
        string? jersey,
        IReadOnlyList<PortraitCandidate> candidates,
        DateOnly? joinedClubDate = null,
        DateOnly? todayUtc = null)
    {
        var targetNorm = TransfermarktMatcher.Normalize(playerName);
        if (targetNorm.Length == 0 || candidates.Count == 0)
        {
            return null;
        }

        var targetTokens = targetNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cleanJersey = string.IsNullOrWhiteSpace(jersey) ? null : jersey.Trim();

        var scored = new List<(PortraitCandidate Candidate, double Score)>();
        var bestScore = 0.0;

        foreach (var candidate in candidates)
        {
            if (ValidCutoutUrl(candidate.PhotoUrl) is null
                || !IsCutoutFreshForClub(candidate, joinedClubDate, todayUtc))
            {
                continue;
            }

            var jerseyMatches = cleanJersey is not null
                && !string.IsNullOrWhiteSpace(candidate.Jersey)
                && string.Equals(cleanJersey, candidate.Jersey.Trim(), StringComparison.Ordinal);

            var score = ScorePlayerName(targetNorm, targetTokens, candidate.Name, jerseyMatches);
            if (!string.IsNullOrWhiteSpace(candidate.CommonName))
            {
                score = Math.Max(score, ScorePlayerName(targetNorm, targetTokens, candidate.CommonName, jerseyMatches));
            }

            if (score > bestScore)
            {
                bestScore = score;
            }

            if (score >= 0.6)
            {
                scored.Add((candidate, score));
            }
        }

        if (bestScore < 0.6 || scored.Count == 0)
        {
            return null;
        }

        // Prefer full-shoulders cutouts (TheSportsDB) when both sources match cleanly.
        var shouldersBest = scored
            .Where(entry => entry.Candidate.IsShouldersCutout && entry.Score >= 0.72 && bestScore - entry.Score <= 0.15)
            .OrderByDescending(entry => entry.Score)
            .FirstOrDefault();
        if (shouldersBest.Candidate is not null)
        {
            return shouldersBest.Candidate;
        }

        return scored
            .OrderByDescending(entry => entry.Score)
            .ThenByDescending(entry => entry.Candidate.IsShouldersCutout)
            .First()
            .Candidate;
    }

    public static string? PickTsdbSearchCutout(
        string playerName,
        string? teamName,
        IReadOnlyList<TsdbPlayerItem> items)
    {
        var targetNorm = TransfermarktMatcher.Normalize(playerName);
        if (targetNorm.Length == 0 || items.Count == 0)
        {
            return null;
        }

        var targetTokens = targetNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var teamNorm = TransfermarktMatcher.Normalize(teamName);
        var teamTokens = NormalizeClubTokens(teamName);
        var teamCore = string.Join(' ', teamTokens);

        string? bestUrl = null;
        var bestRank = -1.0;

        foreach (var item in items)
        {
            if (!string.Equals(item.StrSport, "Soccer", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.StrTeam, "_Retired-Soccer", StringComparison.OrdinalIgnoreCase)
                || ValidCutoutUrl(item.StrCutout) is not { } url
                || string.IsNullOrWhiteSpace(item.StrPlayer))
            {
                continue;
            }

            var nameScore = ScorePlayerName(targetNorm, targetTokens, item.StrPlayer, jerseyMatches: false);
            if (nameScore < 0.72)
            {
                continue;
            }

            var clubBonus = 0.0;
            if (teamTokens.Length > 0 && !string.IsNullOrWhiteSpace(item.StrTeam))
            {
                var clubScore = ScoreClubName(teamNorm, teamTokens, teamCore, item.StrTeam);
                if (clubScore >= 0.65)
                {
                    clubBonus = 1.0 + clubScore * 0.2;
                }
            }

            var rank = nameScore + clubBonus;
            if (rank > bestRank)
            {
                bestRank = rank;
                bestUrl = url;
            }
        }

        return bestUrl;
    }

    public static DateOnly? ExtractTsdbUploadDate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.Contains("thesportsdb.com/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = TsdbTimestampRegex().Match(url);
        if (!match.Success
            || !long.TryParse(match.Groups["ts"].Value, out var unixSeconds)
            || unixSeconds < MinTsdbUnixSeconds
            || unixSeconds > MaxTsdbUnixSeconds)
        {
            return null;
        }

        return DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime);
    }

    public static DateOnly? ExtractEaSeasonCutoff(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.Contains("pulse.ea.com/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = EaSeasonRegex().Match(url);
        if (!match.Success || !int.TryParse(match.Groups["yy"].Value, out var yy))
        {
            return null;
        }

        var year = 2000 + yy - 1;
        return new DateOnly(year, 8, 15);
    }

    /// <summary>Rejects outdated jersey cutouts taken before the player joined their current club or too long ago.</summary>
    public static bool IsCutoutFreshForClub(
        PortraitCandidate candidate,
        DateOnly? joinedClubDate,
        DateOnly? todayUtc = null)
    {
        if (candidate.IsShouldersCutout)
        {
            var uploadDate = ExtractTsdbUploadDate(candidate.PhotoUrl);
            if (uploadDate is not null)
            {
                if (joinedClubDate is not null && uploadDate.Value < joinedClubDate.Value.AddDays(-21))
                {
                    return false;
                }

                if (joinedClubDate is null)
                {
                    var reference = todayUtc ?? DateOnly.FromDateTime(DateTime.UtcNow);
                    if (uploadDate.Value < reference.AddYears(-3))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        var eaCutoff = ExtractEaSeasonCutoff(candidate.PhotoUrl);
        if (eaCutoff is not null && joinedClubDate is not null && joinedClubDate.Value > eaCutoff.Value)
        {
            return false;
        }

        return true;
    }

    public static string? PickFotMobId(
        string playerName,
        string? teamName,
        bool isCoach,
        FotMobSuggestResponse? response)
    {
        var targetNorm = TransfermarktMatcher.Normalize(playerName);
        if (targetNorm.Length == 0 || response?.SquadMemberSuggest is null)
        {
            return null;
        }

        var targetTokens = targetNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var teamNorm = TransfermarktMatcher.Normalize(teamName);
        var teamTokens = NormalizeClubTokens(teamName);
        var teamCore = string.Join(' ', teamTokens);

        string? bestId = null;
        var bestScore = 0.0;

        foreach (var group in response.SquadMemberSuggest)
        {
            if (group.Options is null)
            {
                continue;
            }

            foreach (var option in group.Options)
            {
                var payload = option.Payload;
                if (payload is null || payload.IsCoach != isCoach || string.IsNullOrWhiteSpace(payload.Id))
                {
                    continue;
                }

                var displayName = option.Text?.Split('|', 2)[0].Trim();
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    continue;
                }

                var nameScore = ScorePlayerName(targetNorm, targetTokens, displayName, jerseyMatches: false);
                if (nameScore < 0.72)
                {
                    continue;
                }

                if (teamTokens.Length > 0)
                {
                    if (string.IsNullOrWhiteSpace(payload.TeamName))
                    {
                        continue;
                    }

                    var clubScore = ScoreClubName(teamNorm, teamTokens, teamCore, payload.TeamName);
                    if (clubScore < 0.60)
                    {
                        continue;
                    }

                    nameScore += clubScore * 0.25;
                }

                if (nameScore > bestScore)
                {
                    bestScore = nameScore;
                    bestId = payload.Id.Trim();
                }
            }
        }

        return bestId;
    }

    public static string? ValidCutoutUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        if (!trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed.Contains("/default.", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("/default_", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    private static double ScoreClubName(string targetNorm, string[] targetTokens, string targetCore, string candidateName)
    {
        var candNorm = TransfermarktMatcher.Normalize(candidateName);
        if (candNorm.Length == 0)
        {
            return 0.0;
        }

        var candTokens = NormalizeClubTokens(candidateName);
        var candCore = string.Join(' ', candTokens);

        if (candNorm == targetNorm)
        {
            return 1.0;
        }

        if (candCore == targetCore)
        {
            return 0.96;
        }

        if (targetCore.Length >= 4
            && candCore.Length >= 4
            && (candCore.Contains(targetCore, StringComparison.Ordinal) || targetCore.Contains(candCore, StringComparison.Ordinal)))
        {
            var minLen = Math.Min(candCore.Length, targetCore.Length);
            var maxLen = Math.Max(candCore.Length, targetCore.Length);
            return 0.72 + (0.2 * minLen / maxLen);
        }

        var overlap = targetTokens.Intersect(candTokens, StringComparer.Ordinal).Count();
        var union = targetTokens.Union(candTokens, StringComparer.Ordinal).Count();
        return union > 0 ? (double)overlap / union : 0.0;
    }

    private static double ScorePlayerName(string targetNorm, string[] targetTokens, string candidateName, bool jerseyMatches)
    {
        var candNorm = TransfermarktMatcher.Normalize(candidateName);
        if (candNorm.Length == 0)
        {
            return 0.0;
        }

        var candTokens = candNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double score;

        if (candNorm == targetNorm)
        {
            score = 1.0;
        }
        else if (candTokens.Length > 0 && targetTokens.Length > 0)
        {
            var overlap = targetTokens.Intersect(candTokens, StringComparer.Ordinal).Count();
            var union = targetTokens.Union(candTokens, StringComparer.Ordinal).Count();
            var jaccard = union > 0 ? (double)overlap / union : 0.0;
            var surnameMatch = targetTokens[^1] == candTokens[^1] && targetTokens[^1].Length >= 3;

            if (surnameMatch && overlap >= 2)
            {
                score = 0.85;
            }
            else if (surnameMatch && (targetTokens[0][0] == candTokens[0][0] || jerseyMatches))
            {
                score = jerseyMatches ? 0.82 : 0.72;
            }
            else if (surnameMatch && (targetTokens.Length == 1 || candTokens.Length == 1))
            {
                score = 0.68;
            }
            else
            {
                score = jaccard;
            }
        }
        else
        {
            score = 0.0;
        }

        if (jerseyMatches && score >= 0.45)
        {
            score = Math.Min(1.05, score + 0.08);
        }

        return score;
    }
}
