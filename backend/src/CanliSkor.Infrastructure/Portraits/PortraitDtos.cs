using System.Text.Json.Serialization;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure.Portraits;

internal sealed record PortraitCandidate(
    string Name,
    string? CommonName,
    string? Jersey,
    string PhotoUrl,
    bool IsShouldersCutout);

internal sealed record EaFiltersResponse(IReadOnlyList<EaTeamGroup>? TeamGroups);

internal sealed record EaTeamGroup(
    string? Id,
    string? Label,
    EaGender? Gender,
    IReadOnlyList<EaTeamEntry>? Teams);

internal sealed record EaGender(int Id);

internal sealed record EaTeamEntry(int Id, string? Label);

internal sealed record EaTeamIndexEntry(int Id, string Label, string? LeagueId);

internal sealed record EaPlayersResponse(IReadOnlyList<EaPlayerItem>? Items);

internal sealed record EaPlayerItem(
    int Id,
    string? FirstName,
    string? LastName,
    string? CommonName,
    string? AvatarUrl);

internal sealed record TsdbTeamsResponse(IReadOnlyList<TsdbTeamItem>? Teams);

internal sealed record TsdbTeamItem(
    string? IdTeam,
    string? StrTeam,
    string? StrTeamAlternate,
    string? StrSport);

internal sealed record TsdbPlayersResponse(IReadOnlyList<TsdbPlayerItem>? Player);

internal sealed record TsdbPlayerItem(
    string? StrPlayer,
    string? StrTeam,
    string? StrSport,
    string? StrNumber,
    string? StrCutout);

internal sealed record FotMobSuggestResponse(IReadOnlyList<FotMobSuggestGroup>? SquadMemberSuggest);

internal sealed record FotMobSuggestGroup(IReadOnlyList<FotMobSuggestOption>? Options);

internal sealed record FotMobSuggestOption(string? Text, FotMobSuggestPayload? Payload);

internal sealed record FotMobSuggestPayload(
    [property: JsonConverter(typeof(TmFlexibleIdConverter))] string? Id,
    string? TeamName,
    bool IsCoach);
