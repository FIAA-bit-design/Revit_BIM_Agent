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

        bool markMissing = Rule17RoomFillPolicy.IsMissingRoomText(currentMark);
        if (!markMissing && !StringComparer.Ordinal.Equals(currentMark, fasitMark))
            throw new InvalidDataException("Elementet har en annen utfylt merkestreng enn fasitrepresentanten.");

        bool roomNameMissing = Rule17RoomFillPolicy.IsMissingRoomText(currentRoomName);
        bool roomNumberMissing = Rule17RoomFillPolicy.IsMissingRoomText(currentRoomNumber);
        if (!roomNameMissing && !StringComparer.Ordinal.Equals(currentRoomName, sourceRoomName))
            throw new InvalidDataException("Elementets utfylte Romnavn er i konflikt med representanten.");
        if (!roomNumberMissing && !StringComparer.Ordinal.Equals(currentRoomNumber, sourceRoomNumber))
            throw new InvalidDataException("Elementets utfylte dRofus_RoomfunctionNo er i konflikt med representanten.");

        return new Rule17ConduitRunMemberPlan(
            markMissing ? fasitMark : currentMark,
            roomNameMissing ? sourceRoomName : currentRoomName,
            roomNumberMissing ? sourceRoomNumber : currentRoomNumber,
            markMissing,
            roomNameMissing,
            roomNumberMissing);
    }

    internal static bool IsConfirmedOccurrencePair(int occurrenceId, string mark,
        IReadOnlyDictionary<int, string> confirmedOccurrences) =>
        Rule17OccurrenceResetPolicy.IsConfirmedPair(occurrenceId, mark, confirmedOccurrences);

    internal static bool IsFasitConfirmedMark(string mark, IReadOnlySet<string> confirmedMarks) =>
        !Rule17RoomFillPolicy.IsMissingRoomText(mark) && confirmedMarks.Contains(mark);

    internal static bool ShouldRestoreColorOverride(bool ownedByRule17, bool stillMatchesRule17Alert) =>
        ownedByRule17 && stillMatchesRule17Alert;
}
