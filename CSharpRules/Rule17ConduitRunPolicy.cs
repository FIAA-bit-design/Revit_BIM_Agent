#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace CW.Assistant.Generated;

internal sealed record Rule17ConduitRunMemberPlan(
    string Mark,
    string RoomName,
    string RoomNumber,
    bool WriteMark,
    bool WriteRoomName,
    bool WriteRoomNumber);

internal static class Rule17ConduitRunPolicy
{
    internal static Rule17ConduitRunMemberPlan PlanMember(
        string currentMark,
        string currentRoomName,
        string currentRoomNumber,
        string fasitMark,
        string sourceRoomName,
        string sourceRoomNumber)
    {
        if (Rule17RoomFillPolicy.IsMissingRoomText(fasitMark))
            throw new InvalidDataException("Fasitmerkestrengen er blank eller ugyldig.");
        if (Rule17RoomFillPolicy.IsMissingRoomText(sourceRoomName)
            || Rule17RoomFillPolicy.IsMissingRoomText(sourceRoomNumber))
            throw new InvalidDataException("Representanten mangler gyldig romnavn eller romnummer.");

        // Fasitrepresentanten overstyrer medlemmer; tomme og avvikende verdier skrives over.
        return new Rule17ConduitRunMemberPlan(
            fasitMark,
            sourceRoomName,
            sourceRoomNumber,
            !StringComparer.Ordinal.Equals(currentMark, fasitMark),
            !StringComparer.Ordinal.Equals(currentRoomName, sourceRoomName),
            !StringComparer.Ordinal.Equals(currentRoomNumber, sourceRoomNumber));
    }

    internal static bool IsConfirmedOccurrencePair(int occurrenceId, string mark,
        IReadOnlyDictionary<int, string> confirmedOccurrences) =>
        Rule17OccurrenceResetPolicy.IsConfirmedPair(occurrenceId, mark, confirmedOccurrences);

    internal static bool IsFasitConfirmedMark(string mark, IReadOnlySet<string> confirmedMarks) =>
        !Rule17RoomFillPolicy.IsMissingRoomText(mark) && confirmedMarks.Contains(mark);

    internal static string GetActiveViewRouteStatus(bool markMatchesRoute, bool markConfirmed, bool roomIssue)
    {
        if (!markMatchesRoute) return "Avklaring: merkestreng avviker fra registrert strekk";
        if (!markConfirmed && roomIssue) return "Ikke godkjent: merkestreng og rominformasjon avviker";
        if (!markConfirmed) return "Ikke godkjent: merkestreng finnes ikke i fasiten";
        if (roomIssue) return "Ikke godkjent: rominformasjon mangler eller er ugyldig";
        return "Godkjent";
    }

    internal static bool ShouldRestoreColorOverride(bool ownedByRule17, bool stillMatchesRule17Alert) =>
        ownedByRule17 && stillMatchesRule17Alert;
}
