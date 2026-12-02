using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace CW.Assistant.Generated;

internal sealed class Rule14ExceptionRule
{
    private const string DescriptionPrefix = "Alle familier som begynner med ";
    private const string TypeDescriptionPrefix = "Alle typenavn som begynner med ";
    private const string FamilyAndTypeDescriptionPrefix = "Alle familier og typenavn som begynner med ";
    internal const string NumberedDetailArrowTypePrefix = "3D Detaljpil nummer ";
    internal const string ConduitTwentyFiveMmDescription = "Alle typenavn for Conduit som inneholder 25mm eller har Size 25mm";
    internal const string ConduitBendTwentyFiveMmDescription = "Alle trekkerør bend som er 25 mm";

    internal string Description { get; }
    internal string FamilyPrefix { get; }
    internal string TypePrefix { get; }
    internal string RuleKey { get; }

    private Rule14ExceptionRule(string description, string familyPrefix, string typePrefix, string ruleKey)
    {
        Description = description;
        FamilyPrefix = familyPrefix;
        TypePrefix = typePrefix;
        RuleKey = ruleKey;
    }

    internal static Rule14ExceptionRule Parse(string description)
    {
        string normalized = description?.Trim() ?? string.Empty;
        if (normalized.StartsWith(FamilyAndTypeDescriptionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string prefix = normalized.Substring(FamilyAndTypeDescriptionPrefix.Length).Trim();
            if (string.IsNullOrWhiteSpace(prefix))
                throw new InvalidDataException("Unntaksregelen mangler familie-/typenavnprefiks.");
            return new Rule14ExceptionRule(normalized, prefix, prefix, "familie-type:" + prefix);
        }

        if (normalized.StartsWith(DescriptionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string familyPrefix = normalized.Substring(DescriptionPrefix.Length).Trim();
            if (string.IsNullOrWhiteSpace(familyPrefix))
                throw new InvalidDataException("Unntaksregelen mangler familienavnprefiks.");
            return new Rule14ExceptionRule(normalized, familyPrefix, string.Empty, "familie:" + familyPrefix);
        }

        if (normalized.StartsWith(TypeDescriptionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string typePrefix = normalized.Substring(TypeDescriptionPrefix.Length).Trim();
            if (string.IsNullOrWhiteSpace(typePrefix))
                throw new InvalidDataException("Unntaksregelen mangler typenavnprefiks.");
            if (string.Equals(typePrefix, NumberedDetailArrowTypePrefix.TrimEnd(), StringComparison.OrdinalIgnoreCase))
                typePrefix = NumberedDetailArrowTypePrefix;
            return new Rule14ExceptionRule(normalized, string.Empty, typePrefix, "type:" + typePrefix);
        }

        if (string.Equals(normalized, ConduitTwentyFiveMmDescription, StringComparison.OrdinalIgnoreCase))
            return new Rule14ExceptionRule(normalized, string.Empty, string.Empty, "conduit-size-25mm");

        if (string.Equals(normalized, ConduitBendTwentyFiveMmDescription, StringComparison.OrdinalIgnoreCase))
            return new Rule14ExceptionRule(normalized, string.Empty, string.Empty, "conduit-bend-size-25mm");

        throw new InvalidDataException("Ukjent format i unntaksfanen: " + normalized);
    }

    internal bool MatchesFamily(string familyName) =>
        FamilyPrefix.Length > 0
        && (familyName ?? string.Empty).Trim().StartsWith(FamilyPrefix, StringComparison.OrdinalIgnoreCase);

    internal bool MatchesElement(string familyName, bool isConduit, bool isConduitFitting, string typeName, string? sizeValue)
    {
        bool familyMatch = FamilyPrefix.Length > 0 && MatchesFamily(familyName);
        bool typeMatch = TypePrefix.Length > 0
            && (typeName ?? string.Empty).Trim().StartsWith(TypePrefix, StringComparison.OrdinalIgnoreCase);
        if (FamilyPrefix.Length > 0 || TypePrefix.Length > 0) return familyMatch || typeMatch;

        if (RuleKey == "conduit-bend-size-25mm")
        {
            bool isTrekkerorBend = (familyName ?? string.Empty).IndexOf("Trekkerør bend", StringComparison.OrdinalIgnoreCase) >= 0
                || (typeName ?? string.Empty).IndexOf("Trekkerør bend", StringComparison.OrdinalIgnoreCase) >= 0;
            return isConduitFitting && isTrekkerorBend
                && (ContainsTwentyFiveMm(typeName) || ContainsTwentyFiveMm(sizeValue));
        }

        return isConduit && (ContainsTwentyFiveMm(typeName) || ContainsTwentyFiveMm(sizeValue));
    }

    private static bool ContainsTwentyFiveMm(string? value)
    {
        string text = value ?? string.Empty;
        for (int index = 0; index + 1 < text.Length; index++)
        {
            if (text[index] != '2' || text[index + 1] != '5'
                || (index > 0 && char.IsDigit(text[index - 1])))
                continue;

            int unitIndex = index + 2;
            while (unitIndex < text.Length && char.IsWhiteSpace(text[unitIndex])) unitIndex++;
            if (unitIndex + 1 >= text.Length
                || char.ToLowerInvariant(text[unitIndex]) != 'm'
                || char.ToLowerInvariant(text[unitIndex + 1]) != 'm')
                continue;

            int endIndex = unitIndex + 2;
            if (endIndex == text.Length || !char.IsDigit(text[endIndex])) return true;
        }

        return false;
    }
}

internal static class Rule14ExceptionRules
{
    internal const string WorkbookFileName = "Mangler_rominformasjon.xlsx";
    private const string WorksheetName = "Unntak";
    private const string MainNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";

    internal static string GetWorkbookPath(string workspaceRoot) =>
        Path.Combine(workspaceRoot, "config", WorkbookFileName);

    internal static List<Rule14ExceptionRule> ReadWorkbookExceptions(string workbookPath)
    {
        if (!File.Exists(workbookPath))
            throw new FileNotFoundException("Fant ikke arbeidsboken med Regel 14-unntak: " + workbookPath, workbookPath);

        using var file = File.OpenRead(workbookPath);
        object archive = OpenArchive(file);
        try
        {
            object workbook = ReadXml(archive, "xl/workbook.xml");
            object relationships = ReadXml(archive, "xl/_rels/workbook.xml.rels");
            object? sheet = GetNamedElements(workbook, "Descendants", "sheet", MainNamespace)
                .SingleOrDefault(element => string.Equals(
                    GetAttributeValue(element, "name", string.Empty), WorksheetName, StringComparison.Ordinal));
            if (sheet is null)
                throw new InvalidDataException("Arbeidsboken mangler arket '" + WorksheetName + "'.");

            string relationshipId = GetAttributeValue(sheet, "id", DocumentRelationshipNamespace)
                ?? throw new InvalidDataException("Unntaksarket mangler relasjons-ID.");
            object? relationship = GetNamedElements(relationships, "Descendants", "Relationship", PackageRelationshipNamespace)
                .SingleOrDefault(element => string.Equals(
                    GetAttributeValue(element, "Id", string.Empty), relationshipId, StringComparison.Ordinal));
            if (relationship is null)
                throw new InvalidDataException("Fant ikke relasjonen til unntaksarket.");
            string target = GetAttributeValue(relationship, "Target", string.Empty)
                ?? throw new InvalidDataException("Relasjonen til unntaksarket mangler mål.");

            object worksheet = ReadXml(archive, ResolveWorksheetPath(target));
            List<string> sharedStrings = ReadSharedStrings(archive);
            var rules = new List<Rule14ExceptionRule>();
            foreach (object row in GetNamedElements(worksheet, "Descendants", "row", MainNamespace))
            {
                object? firstColumnCell = GetNamedElements(row, "Elements", "c", MainNamespace)
                    .FirstOrDefault(cell => GetColumnNumber(GetAttributeValue(cell, "r", string.Empty)) == 1);
                if (firstColumnCell is null) continue;
                string value = ReadCellValue(firstColumnCell, sharedStrings).Trim();
                if (value.Length == 0) continue;
                rules.Add(Rule14ExceptionRule.Parse(value));
            }

            if (rules.Count == 0)
                throw new InvalidDataException("Unntaksarket inneholder ingen familieprefikser.");
            if (rules.Select(rule => rule.RuleKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rules.Count)
                throw new InvalidDataException("Unntaksarket inneholder dupliserte regler.");
            return rules;
        }
        finally
        {
            ((IDisposable)archive).Dispose();
        }
    }

    private static object OpenArchive(Stream stream)
    {
        Assembly compression = Assembly.Load("System.IO.Compression");
        Type archiveType = compression.GetType("System.IO.Compression.ZipArchive", true)!;
        Type modeType = compression.GetType("System.IO.Compression.ZipArchiveMode", true)!;
        ConstructorInfo constructor = archiveType.GetConstructor(new[] { typeof(Stream), modeType, typeof(bool) })
            ?? throw new InvalidOperationException("Fant ikke ZipArchive-konstruktøren.");
        return constructor.Invoke(new[] { stream, Enum.Parse(modeType, "Read"), (object)false });
    }

    private static object? GetZipEntry(object archive, string path)
    {
        MethodInfo getEntry = archive.GetType().GetMethod("GetEntry", new[] { typeof(string) })
            ?? throw new InvalidOperationException("Fant ikke ZipArchive.GetEntry.");
        return getEntry.Invoke(archive, new object[] { path });
    }

    private static Stream OpenZipEntry(object entry)
    {
        MethodInfo open = entry.GetType().GetMethod("Open", Type.EmptyTypes)
            ?? throw new InvalidOperationException("Fant ikke ZipArchiveEntry.Open.");
        return (Stream)(open.Invoke(entry, null)
            ?? throw new InvalidOperationException("ZipArchiveEntry.Open returnerte ingen strøm."));
    }

    private static object ReadXml(object archive, string path)
    {
        object entry = GetZipEntry(archive, path)
            ?? throw new InvalidDataException("Arbeidsboken mangler " + path + ".");
        using Stream stream = OpenZipEntry(entry);
        Assembly xml = Assembly.Load("System.Xml.XDocument");
        Type documentType = xml.GetType("System.Xml.Linq.XDocument", true)!;
        MethodInfo load = documentType.GetMethod("Load", new[] { typeof(Stream) })
            ?? throw new InvalidOperationException("Fant ikke XDocument.Load(Stream).");
        return load.Invoke(null, new object[] { stream })
            ?? throw new InvalidDataException("Kunne ikke lese " + path + " fra arbeidsboken.");
    }

    private static List<string> ReadSharedStrings(object archive)
    {
        object? entry = GetZipEntry(archive, "xl/sharedStrings.xml");
        if (entry is null) return new List<string>();
        using Stream stream = OpenZipEntry(entry);
        object document = LoadXml(stream);
        return GetNamedElements(document, "Descendants", "si", MainNamespace)
            .Select(item => string.Concat(GetNamedElements(item, "Descendants", "t", MainNamespace)
                .Select(GetValue)))
            .ToList();
    }

    private static string ReadCellValue(object cell, List<string> sharedStrings)
    {
        string? type = GetAttributeValue(cell, "t", string.Empty);
        if (string.Equals(type, "inlineStr", StringComparison.Ordinal))
            return string.Concat(GetNamedElements(cell, "Descendants", "t", MainNamespace).Select(GetValue));

        object? valueElement = GetNamedElement(cell, "v", MainNamespace);
        string? value = valueElement is null ? null : GetValue(valueElement);
        if (string.Equals(type, "s", StringComparison.Ordinal))
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index < 0 || index >= sharedStrings.Count)
                throw new InvalidDataException("Ugyldig delt tekstindeks i unntaksarket.");
            return sharedStrings[index];
        }
        return value ?? string.Empty;
    }

    private static object LoadXml(Stream stream)
    {
        Assembly xml = Assembly.Load("System.Xml.XDocument");
        Type documentType = xml.GetType("System.Xml.Linq.XDocument", true)!;
        MethodInfo load = documentType.GetMethod("Load", new[] { typeof(Stream) })
            ?? throw new InvalidOperationException("Fant ikke XDocument.Load(Stream).");
        return load.Invoke(null, new object[] { stream })
            ?? throw new InvalidDataException("Kunne ikke lese XML-innhold fra arbeidsboken.");
    }

    private static IEnumerable<object> GetNamedElements(object parent, string methodName, string localName, string namespaceName)
    {
        Type nameType = GetXNameType();
        MethodInfo method = parent.GetType().GetMethod(methodName, new[] { nameType })
            ?? throw new InvalidOperationException("Fant ikke XML-metoden " + methodName + "(XName).");
        object name = GetXName(localName, namespaceName);
        object result = method.Invoke(parent, new[] { name })
            ?? throw new InvalidDataException("XML-metoden " + methodName + " returnerte ikke en samling.");
        if (result is not IEnumerable items)
            throw new InvalidDataException("XML-metoden " + methodName + " returnerte ugyldig innhold.");
        foreach (object? item in items)
            if (item is not null) yield return item;
    }

    private static object? GetNamedElement(object parent, string localName, string namespaceName)
    {
        Type nameType = GetXNameType();
        MethodInfo method = parent.GetType().GetMethod("Element", new[] { nameType })
            ?? throw new InvalidOperationException("Fant ikke XML-metoden Element(XName).");
        return method.Invoke(parent, new[] { GetXName(localName, namespaceName) });
    }

    private static string? GetAttributeValue(object element, string localName, string namespaceName)
    {
        Type nameType = GetXNameType();
        MethodInfo method = element.GetType().GetMethod("Attribute", new[] { nameType })
            ?? throw new InvalidOperationException("Fant ikke XML-metoden Attribute(XName).");
        object? attribute = method.Invoke(element, new[] { GetXName(localName, namespaceName) });
        return attribute is null ? null : GetValue(attribute);
    }

    private static string GetValue(object xmlObject)
    {
        PropertyInfo property = xmlObject.GetType().GetProperty("Value")
            ?? throw new InvalidOperationException("Fant ikke XML-egenskapen Value.");
        return property.GetValue(xmlObject) as string
            ?? throw new InvalidDataException("XML-egenskapen Value inneholder ikke tekst.");
    }

    private static Type GetXNameType()
    {
        Assembly xml = Assembly.Load("System.Xml.XDocument");
        return xml.GetType("System.Xml.Linq.XName", true)!;
    }

    private static object GetXName(string localName, string namespaceName)
    {
        Type nameType = GetXNameType();
        MethodInfo getName = nameType.GetMethod("Get", new[] { typeof(string), typeof(string) })
            ?? throw new InvalidOperationException("Fant ikke XName.Get(string, string).");
        return getName.Invoke(null, new object[] { localName, namespaceName })
            ?? throw new InvalidOperationException("XName.Get returnerte ikke et navn.");
    }

    private static int GetColumnNumber(string? cellReference)
    {
        if (string.IsNullOrEmpty(cellReference)) return -1;
        int columnNumber = 0;
        foreach (char character in cellReference)
        {
            if (character is < 'A' or > 'Z' && character is < 'a' or > 'z') break;
            char normalized = char.ToUpperInvariant(character);
            columnNumber = checked(columnNumber * 26 + normalized - 'A' + 1);
        }
        return columnNumber;
    }

    private static string ResolveWorksheetPath(string target)
    {
        var segments = new List<string>();
        string normalized = target.Replace('\\', '/').TrimStart('/');
        if (!target.StartsWith("/", StringComparison.Ordinal)) segments.Add("xl");
        foreach (string segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) throw new InvalidDataException("Ugyldig sti til unntaksarket.");
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return string.Join("/", segments);
    }
}