#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CW.Assistant.Generated;

internal static class Rule17RoomFillPolicy
{
    internal static bool IsMissingRoomText(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "--", StringComparison.Ordinal);

    internal static bool HasMissingSourceValues(IEnumerable<(string RoomName, string RoomNumber)> values) =>
        values.Any(value => IsMissingRoomText(value.RoomName) || IsMissingRoomText(value.RoomNumber));

    internal static bool HasConflictingSourceValues(IEnumerable<(string RoomName, string RoomNumber)> values)
    {
        var materialized = values.ToArray();
        return materialized.Select(value => value.RoomName).Distinct(StringComparer.Ordinal).Skip(1).Any()
            || materialized.Select(value => value.RoomNumber).Distinct(StringComparer.Ordinal).Skip(1).Any();
    }

    internal static (string RoomName, string RoomNumber) FillMissingValues(
        string targetRoomName,
        string targetRoomNumber,
        string sourceRoomName,
        string sourceRoomNumber) =>
        (IsMissingRoomText(targetRoomName) ? sourceRoomName : targetRoomName,
            IsMissingRoomText(targetRoomNumber) ? sourceRoomNumber : targetRoomNumber);

    internal static T[] SelectConnected<T>(
        IEnumerable<T> candidates,
        Func<T, long> elementId,
        IEnumerable<long> connectedElementIds)
    {
        var connectedIds = connectedElementIds.ToHashSet();
        return candidates
            .Where(candidate => connectedIds.Contains(elementId(candidate)))
            .OrderBy(elementId)
            .ToArray();
    }
}
