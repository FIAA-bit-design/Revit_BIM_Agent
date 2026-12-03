using System;
using System.Collections.Generic;

namespace CW.Assistant.Generated;

public static class Rule17OccurrenceResetPolicy
{
    public static bool IsConfirmedPair(
        int? occurrenceId,
        string mark,
        IReadOnlyDictionary<int, string> confirmedOccurrences) =>
        occurrenceId.HasValue
        && confirmedOccurrences.TryGetValue(occurrenceId.Value, out string? confirmedMark)
        && StringComparer.Ordinal.Equals(mark, confirmedMark);

    public static bool ShouldResetToZero(
        int? occurrenceId,
        string mark,
        bool markReadable,
        IReadOnlyDictionary<int, string> confirmedOccurrences) =>
        occurrenceId.HasValue
        && occurrenceId.Value != 0
        && (!markReadable || !IsConfirmedPair(occurrenceId, mark, confirmedOccurrences));
}
