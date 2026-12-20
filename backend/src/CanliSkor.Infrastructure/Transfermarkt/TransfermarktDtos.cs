using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanliSkor.Infrastructure.Transfermarkt;

// Minimal DTOs mirroring the verified Transfermarkt quickselect and tmapi-alpha JSON payloads.

internal sealed record TmEnvelope<T>(bool Success, T? Data);

// Quickselect responses return id as a number on Transfermarkt web endpoints; accept string or number safely.
internal sealed record TmQuickTeam(
    [property: JsonConverter(typeof(TmFlexibleIdConverter))] string? Id,
    string? Name);

internal sealed record TmQuickPlayer(
    [property: JsonConverter(typeof(TmFlexibleIdConverter))] string? Id,
    string? Name,
    string? ShirtNumber);

internal sealed record TmCompactMoney(string? Prefix, string? Content, string? Suffix);

internal sealed record TmMoneyValue(TmCompactMoney? Compact);

internal sealed record TmClubData(string? Id, string? Name, TmSquadDetails? SquadDetails);

internal sealed record TmSquadDetails(TmMoneyValue? CurrentMarketValue);

internal sealed record TmClubCoachData(string? CoachId, string? ClubId, string? StartDate);

internal sealed record TmLifeDates(int? Age);

internal sealed record TmCoachLicense(string? Name);

internal sealed record TmCoachAttributes(TmCoachLicense? License);

internal sealed record TmCoachData(
    string? Id,
    string? Name,
    TmLifeDates? LifeDates,
    string? PortraitUrl,
    TmCoachAttributes? Attributes);

internal sealed record TmNamedValue(string? Name);

internal sealed record TmPlayerAttributes(TmNamedValue? PreferredFoot, string? ContractUntil);

internal sealed record TmMarketValueDetails(TmMoneyValue? Current);

internal sealed record TmClubAssignment(string? ClubId, string? Type, string? Debut, string? Start);

internal sealed record TmPlayerData(
    string? Id,
    string? Name,
    string? PortraitUrl,
    TmPlayerAttributes? Attributes,
    TmMarketValueDetails? MarketValueDetails,
    IReadOnlyList<TmClubAssignment>? ClubAssignments = null);

internal sealed record TmDurationDetails(string? DaysDisplay);

internal sealed record TmInjuryRecord(
    string? Name,
    string? Start,
    string? End,
    int? MissedGamesCount,
    TmDurationDetails? DurationDetails,
    string? CompetitionId = null);

internal sealed record TmInjuriesData(IReadOnlyList<TmInjuryRecord>? Injuries);

internal sealed record TmAbsencesData(IReadOnlyList<TmInjuryRecord>? Absences);

internal sealed record TmTransferHistoryData(TmTransferHistoryGroup? History);

internal sealed record TmTransferHistoryGroup(IReadOnlyList<TmTransferItem>? Terminated);

internal sealed record TmTransferParty(string? ClubId);

internal sealed record TmTransferSeason(string? Display);

internal sealed record TmTransferDetails(string? Date, TmMoneyValue? Fee, TmTransferSeason? Season);

internal sealed record TmTransferType(string? Type, string? Name, string? FeeDescription);

internal sealed record TmTransferItem(
    TmTransferParty? TransferSource,
    TmTransferParty? TransferDestination,
    TmTransferDetails? Details,
    TmTransferType? TypeDetails);

internal sealed record TmClubBrief(string? Id, string? Name, string? CrestUrl);

internal sealed class TmFlexibleIdConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.TryGetInt64(out var n) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            JsonTokenType.Null => null,
            _ => null,
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value);
    }
}
