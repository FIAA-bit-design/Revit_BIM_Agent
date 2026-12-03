using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CW.Assistant.Generated;

internal static class Rule14RoomValueValidator
{
    private const string MissingMarker = "--";

    internal static bool HasSizeBelow50Mm(string? sizeValue)
        => TryReadMillimeterSizes(sizeValue, out var sizes) && sizes.All(size => size.Value < 50m);

    internal static bool HasSizeAtLeast50Mm(string? sizeValue)
        => TryReadMillimeterSizes(sizeValue, out var sizes) && sizes.Any(size => size.Value >= 50m);

    internal static bool HasValidMillimeterSizes(string? sizeValue)
        => TryReadMillimeterSizes(sizeValue, out _);

    private static bool TryReadMillimeterSizes(string? sizeValue, out List<MillimeterSize> sizes)
    {
        sizes = new List<MillimeterSize>();
        if (string.IsNullOrWhiteSpace(sizeValue)) return false;
        sizes = FindMillimeterSizes(sizeValue);
        if (sizes.Count == 0) return false;

        var matchedCharacters = new bool[sizeValue.Length];
        foreach (MillimeterSize size in sizes)
            for (int index = size.Start; index < size.End; index++)
                matchedCharacters[index] = true;

        for (int index = 0; index < sizeValue.Length; index++)
        {
            if (matchedCharacters[index]) continue;
            char character = sizeValue[index];
            if (!char.IsWhiteSpace(character)
                && character is not ('ø' or 'Ø' or '⌀' or '=' or 'x' or 'X' or '×' or '/'))
                return false;
        }

        return sizes.All(size => size.Value > 0m);
    }

    internal static bool RequiresConduitPlaceholder(string? enterprise, string? sizeValue) =>
        !string.Equals(enterprise, "K5B", StringComparison.Ordinal)
        || !HasSizeAtLeast50Mm(sizeValue);

    private static List<MillimeterSize> FindMillimeterSizes(string value)
    {
        var sizes = new List<MillimeterSize>();
        for (int index = 0; index < value.Length; index++)
        {
            int numberEnd = index;
            if (value[numberEnd] is '+' or '-') numberEnd++;
            int digitStart = numberEnd;
            while (numberEnd < value.Length && char.IsDigit(value[numberEnd])) numberEnd++;
            if (numberEnd == digitStart) continue;

            if (numberEnd + 1 < value.Length && value[numberEnd] is '.' or ','
                && char.IsDigit(value[numberEnd + 1]))
            {
                numberEnd += 2;
                while (numberEnd < value.Length && char.IsDigit(value[numberEnd])) numberEnd++;
            }

            if (index > 0 && value[index - 1] is >= '0' and <= '9' or '.' or ',' or '+' or '-') continue;

            string numberText = value.Substring(index, numberEnd - index).Replace(',', '.');
            if (!decimal.TryParse(numberText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out decimal size))
                continue;

            int unitStart = numberEnd;
            while (unitStart < value.Length && char.IsWhiteSpace(value[unitStart])) unitStart++;
            if (unitStart + 1 >= value.Length
                || !char.ToLowerInvariant(value[unitStart]).Equals('m')
                || !char.ToLowerInvariant(value[unitStart + 1]).Equals('m'))
                continue;

            int unitEnd = unitStart + 2;
            if (!HasValidMillimeterSuffix(value, unitEnd)) continue;

            sizes.Add(new MillimeterSize(index, unitEnd, size));
            index = unitEnd - 1;
        }

        return sizes;
    }

    private static bool HasValidMillimeterSuffix(string value, int index)
    {
        if (index >= value.Length || !IsAsciiLetter(value[index])) return true;
        if (value[index] is not ('x' or 'X')) return false;

        index++;
        while (index < value.Length && char.IsWhiteSpace(value[index])) index++;
        if (index < value.Length && value[index] is 'ø' or 'Ø' or '⌀')
        {
            index++;
            while (index < value.Length && char.IsWhiteSpace(value[index])) index++;
            if (index < value.Length && value[index] == '=')
            {
                index++;
                while (index < value.Length && char.IsWhiteSpace(value[index])) index++;
            }
        }
        if (index < value.Length && value[index] is '+' or '-') index++;
        return index < value.Length && char.IsDigit(value[index]);
    }

    private static bool IsAsciiLetter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private readonly record struct MillimeterSize(int Start, int End, decimal Value);

    internal static string? FindParameterIssue(
        IReadOnlyList<(string StorageType, string? Value)> parameters, bool requiresPlaceholder)
    {
        if (parameters.Count == 0) return "parameter mangler";
        var issues = new List<string>();
        foreach (var parameter in parameters)
        {
            string? issue = FindValueIssue(parameter.StorageType, parameter.Value, requiresPlaceholder);
            if (issue is null) return null;
            issues.Add(issue);
        }
        return parameters.Count == 1
            ? issues[0]
            : "ingen gyldig verdi blant " + parameters.Count.ToString(CultureInfo.InvariantCulture)
                + " instansparametere: " + string.Join(" / ", issues.Distinct(StringComparer.Ordinal));
    }

    internal static bool HasRoomInformationIssue(
        IReadOnlyList<(string StorageType, string? Value)> roomNames,
        IReadOnlyList<(string StorageType, string? Value)> roomFunctionNumbers,
        bool requiresPlaceholder) =>
        FindParameterIssue(roomNames, requiresPlaceholder) is not null
        || FindParameterIssue(roomFunctionNumbers, requiresPlaceholder) is not null;

    private static string? FindValueIssue(string storageType, string? value, bool requiresPlaceholder)
    {
        if (!string.Equals(storageType, "String", StringComparison.Ordinal))
            return "feil lagringstype " + (storageType ?? "ukjent");

        if (requiresPlaceholder)
            return string.Equals(value, MissingMarker, StringComparison.Ordinal)
                ? null
                : "krever nøyaktig '--'";

        if (string.IsNullOrWhiteSpace(value)) return "blank verdi";
        return string.Equals(value.Trim(), MissingMarker, StringComparison.Ordinal)
            ? "verdien '--' er ikke gyldig"
            : null;
    }
}