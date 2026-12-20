using System.Globalization;
using System.Text;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Transfermarkt;

/// <summary>Pure helpers mapping ESPN league/club/player identities to Transfermarkt records.</summary>
internal static class TransfermarktMatcher
{
    private static readonly Dictionary<string, string> CompetitionCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tur.1"] = "TR1",
        ["eng.1"] = "GB1",
        ["esp.1"] = "ES1",
        ["uefa.champions"] = "CL",
        ["uefa.europa"] = "EL",
        ["uefa.europa.conf"] = "UCOL",
        ["conmebol.libertadores"] = "CLI",
        ["conmebol.sudamericana"] = "CS",
        ["arg.1"] = "AR1N",
        ["bra.1"] = "BRA1",
        ["col.1"] = "COLP",
        ["chi.1"] = "CLPD",
    };

    private static readonly HashSet<string> ClubNoiseWords = new(StringComparer.Ordinal)
    {
        "fc", "cf", "sk", "sc", "as", "ac", "ca", "cd", "fk", "jk", "club", "spor", "kulubu",
        "deportivo", "atletico", "sporting", "afc", "rc", "rcd", "ud", "sd", "sv", "bv", "ss", "ssc",
        "asociacion", "futbol", "football", "athletic", "clube",
    };

    public static string? ToCompetitionCode(string? espnLeagueCode) =>
        espnLeagueCode is not null && CompetitionCodes.TryGetValue(espnLeagueCode, out var code) ? code : null;

    /// <summary>Lowercase ASCII-folded alphanumeric string (handles Turkish ı/İ/ş/ğ/ç/ö/ü and European/South American accents).</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var replaced = value
            .Replace('ı', 'i')
            .Replace('İ', 'I')
            .Replace('ß', 's')
            .Replace('ø', 'o')
            .Replace('Ø', 'O');

        var decomposed = replaced.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                builder.Append(' ');
                lastWasSpace = true;
            }
        }

        return builder.ToString().Trim();
    }

    private static string[] CoreClubTokens(string normalized)
    {
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var filtered = tokens.Where(t => !ClubNoiseWords.Contains(t)).ToArray();
        return filtered.Length > 0 ? filtered : tokens;
    }

    public static string? MatchClubId(string espnTeamName, IReadOnlyList<TmQuickTeam> candidates)
    {
        var targetNorm = Normalize(espnTeamName);
        if (targetNorm.Length == 0 || candidates.Count == 0)
        {
            return null;
        }

        var targetTokens = CoreClubTokens(targetNorm);
        var targetCore = string.Join(' ', targetTokens);

        string? bestId = null;
        var bestScore = 0.0;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate.Id) || string.IsNullOrWhiteSpace(candidate.Name))
            {
                continue;
            }

            var candNorm = Normalize(candidate.Name);
            var candTokens = CoreClubTokens(candNorm);
            var candCore = string.Join(' ', candTokens);

            double score;
            if (candNorm == targetNorm)
            {
                score = 1.0;
            }
            else if (candCore == targetCore)
            {
                score = 0.96;
            }
            else if (targetCore.Length >= 4 && candCore.Length >= 4 && (candCore.Contains(targetCore, StringComparison.Ordinal) || targetCore.Contains(candCore, StringComparison.Ordinal)))
            {
                var minLen = Math.Min(candCore.Length, targetCore.Length);
                var maxLen = Math.Max(candCore.Length, targetCore.Length);
                score = 0.72 + (0.2 * minLen / maxLen);
            }
            else
            {
                var overlap = targetTokens.Intersect(candTokens, StringComparer.Ordinal).Count();
                var union = targetTokens.Union(candTokens, StringComparer.Ordinal).Count();
                score = union > 0 ? (double)overlap / union : 0.0;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestId = candidate.Id;
            }
        }

        return bestScore >= 0.5 ? bestId : null;
    }

    public static string? MatchPlayerId(string espnPlayerName, string? jersey, IReadOnlyList<TmQuickPlayer> candidates)
    {
        var targetNorm = Normalize(espnPlayerName);
        if (targetNorm.Length == 0 || candidates.Count == 0)
        {
            return null;
        }

        var targetTokens = targetNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cleanJersey = string.IsNullOrWhiteSpace(jersey) ? null : jersey.Trim();

        string? bestId = null;
        var bestScore = 0.0;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate.Id) || string.IsNullOrWhiteSpace(candidate.Name))
            {
                continue;
            }

            var candNorm = Normalize(candidate.Name);
            var candTokens = candNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var jerseyMatches = cleanJersey is not null
                && !string.IsNullOrWhiteSpace(candidate.ShirtNumber)
                && string.Equals(cleanJersey, candidate.ShirtNumber.Trim(), StringComparison.Ordinal);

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

            if (score > bestScore)
            {
                bestScore = score;
                bestId = candidate.Id;
            }
        }

        return bestScore >= 0.6 ? bestId : null;
    }

    public static string? FormatMoney(TmCompactMoney? money)
    {
        if (money is null || string.IsNullOrWhiteSpace(money.Content))
        {
            return null;
        }

        var formatted = $"{money.Prefix}{money.Content}{money.Suffix}".Trim();
        return formatted.Length > 0 ? formatted : null;
    }

    public static string? ValidPortraitUrl(string? url)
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
            ? null
            : trimmed;
    }

    /// <summary>Earliest date a player joined their current club (prefers earlier of loan debut and contract start).</summary>
    public static DateOnly? ExtractJoinedClubDate(IReadOnlyList<TmClubAssignment>? assignments)
    {
        if (assignments is null || assignments.Count == 0)
        {
            return null;
        }

        var current = assignments.FirstOrDefault(a => string.Equals(a.Type, "current", StringComparison.OrdinalIgnoreCase))
            ?? assignments[0];

        DateOnly? earliest = null;
        foreach (var raw in new[] { current.Start, current.Debut })
        {
            if (raw is { Length: >= 10 } && DateOnly.TryParseExact(raw[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                if (earliest is null || parsed < earliest.Value)
                {
                    earliest = parsed;
                }
            }
        }

        return earliest;
    }

    private static readonly Dictionary<string, string> CompetitionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TR1"] = "Süper Lig",
        ["TR2"] = "1. Lig",
        ["TRPO"] = "Turkish Cup",
        ["TRS"] = "Turkish Super Cup",
        ["GB1"] = "Premier League",
        ["FAC"] = "FA Cup",
        ["CGB"] = "EFL Cup",
        ["ES1"] = "La Liga",
        ["CDR"] = "Copa del Rey",
        ["L1"] = "Bundesliga",
        ["IT1"] = "Serie A",
        ["FR1"] = "Ligue 1",
        ["CL"] = "UEFA Champions League",
        ["CLQ"] = "Champions League Qualifiers",
        ["EL"] = "UEFA Europa League",
        ["UCOL"] = "UEFA Conference League",
        ["UNLA"] = "UEFA Nations League",
        ["UNLB"] = "UEFA Nations League",
        ["UNLC"] = "UEFA Nations League",
        ["UNLD"] = "UEFA Nations League",
        ["WMQ1"] = "World Cup Qualifiers",
        ["WMQ2"] = "World Cup Qualifiers",
        ["WMQ3"] = "World Cup Qualifiers",
        ["WMQ4"] = "World Cup Qualifiers",
        ["WMQ5"] = "World Cup Qualifiers",
        ["WMQ6"] = "World Cup Qualifiers",
        ["EMQ"] = "Euro Qualifiers",
        ["EM"] = "UEFA Euro",
        ["WM"] = "FIFA World Cup",
        ["CLI"] = "Copa Libertadores",
        ["CS"] = "Copa Sudamericana",
        ["AR1N"] = "Liga Profesional",
        ["BRA1"] = "Série A",
        ["COLP"] = "Primera A",
        ["CLPD"] = "Primera División",
    };

    public static string? CompetitionName(string? tmCompetitionId)
    {
        if (string.IsNullOrWhiteSpace(tmCompetitionId))
        {
            return null;
        }

        var trimmed = tmCompetitionId.Trim();
        return CompetitionNames.TryGetValue(trimmed, out var friendly) ? friendly : trimmed;
    }

    public static AbsenceCategory ClassifyAbsence(string name, bool fromAbsenceEndpoint)
    {
        if (!fromAbsenceEndpoint)
        {
            return AbsenceCategory.Injury;
        }

        if (name.Contains("red card", StringComparison.OrdinalIgnoreCase)
            || name.Contains("indirect card", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ban", StringComparison.OrdinalIgnoreCase))
        {
            return AbsenceCategory.RedCardSuspension;
        }

        if (name.Contains("yellow card", StringComparison.OrdinalIgnoreCase))
        {
            return AbsenceCategory.YellowCardSuspension;
        }

        return AbsenceCategory.Absence;
    }

    public static IReadOnlyList<PlayerInjury> MergeInjuries(
        IReadOnlyList<TmInjuryRecord>? injuries,
        IReadOnlyList<TmInjuryRecord>? absences,
        DateOnly? today = null)
    {
        var cutoff = (today ?? DateOnly.FromDateTime(DateTime.UtcNow)).AddMonths(-18);

        List<PlayerInjury> MapList(IReadOnlyList<TmInjuryRecord>? source, bool isAbsenceEndpoint)
        {
            var bucket = new List<PlayerInjury>();
            if (source is null) return bucket;

            foreach (var r in source)
            {
                if (string.IsNullOrWhiteSpace(r.Name)) continue;

                var cleanName = r.Name.Trim();
                var start = string.IsNullOrWhiteSpace(r.Start) ? null : r.Start.Trim();
                var end = string.IsNullOrWhiteSpace(r.End) ? null : r.End.Trim();
                var parsedStart = start is not null && DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null;
                var isCurrent = end is null && parsedStart is { } sd && sd >= cutoff;
                var rawDuration = r.DurationDetails?.DaysDisplay?.Trim();
                var duration = string.IsNullOrWhiteSpace(rawDuration) || string.Equals(rawDuration, "Unknown", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : rawDuration;

                bucket.Add(new PlayerInjury(
                    cleanName,
                    start,
                    end,
                    duration,
                    r.MissedGamesCount,
                    isCurrent,
                    isAbsenceEndpoint,
                    ClassifyAbsence(cleanName, isAbsenceEndpoint),
                    isAbsenceEndpoint ? CompetitionName(r.CompetitionId) : null));
            }

            return bucket
                .OrderByDescending(i => i.IsCurrent)
                .ThenByDescending(i => i.StartDate ?? string.Empty, StringComparer.Ordinal)
                .Take(8)
                .ToList();
        }

        // Keep up to 8 injuries and up to 8 suspensions/absences independently so neither hides the other.
        return [.. MapList(injuries, isAbsenceEndpoint: false), .. MapList(absences, isAbsenceEndpoint: true)];
    }

    public static IReadOnlyList<PlayerTransfer> MapTransfers(
        IReadOnlyList<TmTransferItem>? items,
        IReadOnlyDictionary<string, TmClubBrief> clubs)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        var mapped = new List<PlayerTransfer>();
        foreach (var item in items)
        {
            var fromBrief = item.TransferSource?.ClubId is { Length: > 0 } fromId && clubs.TryGetValue(fromId, out var fb) ? fb : null;
            var toBrief = item.TransferDestination?.ClubId is { Length: > 0 } toId && clubs.TryGetValue(toId, out var tb) ? tb : null;
            if (fromBrief?.Name is null && toBrief?.Name is null)
            {
                continue;
            }

            var date = item.Details?.Date is { Length: >= 10 } d ? d[..10] : null;
            var season = string.IsNullOrWhiteSpace(item.Details?.Season?.Display) ? null : item.Details.Season.Display.Trim();
            var fee = FormatMoney(item.Details?.Fee?.Compact)
                ?? (string.IsNullOrWhiteSpace(item.TypeDetails?.FeeDescription) ? null : item.TypeDetails.FeeDescription.Trim())
                ?? (string.IsNullOrWhiteSpace(item.TypeDetails?.Name) ? null : item.TypeDetails.Name.Trim());
            var isLoan = item.TypeDetails?.Type?.Contains("LOAN", StringComparison.OrdinalIgnoreCase) == true;

            mapped.Add(new PlayerTransfer(
                season,
                date,
                fromBrief?.Name?.Trim(),
                ValidPortraitUrl(fromBrief?.CrestUrl),
                toBrief?.Name?.Trim(),
                ValidPortraitUrl(toBrief?.CrestUrl),
                fee,
                isLoan));
        }

        return mapped
            .OrderByDescending(t => t.Date ?? string.Empty, StringComparer.Ordinal)
            .Take(10)
            .ToList();
    }
}
