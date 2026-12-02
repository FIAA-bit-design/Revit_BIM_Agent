#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;

namespace CW.Assistant.Generated;

// Lesende rapport: unike kombinasjoner av familienavn og parameterverdier for K5B-elementer.
internal sealed class Rule15K5BFamilyReport
{
    internal const string Version = "0.0.2";
    internal const string StaModelTitle = "U_F_BAS_FBU_RIE_XXX";
    internal const string StaModelPath = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";

    internal static readonly string[] Headers =
    {
        "Familienavn", "Familietype", "PGF_Spesialbeskrivelse", "FOB_ENTstatus", "FOB_Leverandorprosjektering", "FOB_Mengdelistepost", "Antall"
    };

    private static readonly IReadOnlyDictionary<string, double> ColumnWidths =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Familienavn"] = 44,
            ["Familietype"] = 36,
            ["PGF_Spesialbeskrivelse"] = 40,
            ["FOB_ENTstatus"] = 24,
            ["FOB_Leverandorprosjektering"] = 30,
            ["FOB_Mengdelistepost"] = 36,
            ["Antall"] = 10
        };

    // Samme utvalg som Regel 3: elektriske kategorier, uten senterlinjer, IFC-ekskluderte, midlertidig varelevering (lenker brukes ikke).
    private const string IfcExcludeParameterName = "MC Exclude From IFC View";
    private const string UsedMarkStringText = "Brukt merkestreng";
    private const string ExcludedFamilyPrefix = "3D Detaljpil RIE";
    private static readonly System.Text.RegularExpressions.Regex MarkStringPattern =
        new(@"^[A-Z][A-Z0-9]*-\d+-[A-Z]+-\d+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly HashSet<long> ExcludedCategoryIds = new(
        new[] { BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_ConduitFitting }
            .Select(category => new ElementId(category).Value));

    private static readonly string[] ExcludedBoxTexts = { "veggboks", "takboks" };
    private const string ExcludedFamilyPrefix2 = "Slokkeanlegg";
    private const string ExcludedFamilyText = "gass";
    private const string ReportFileName = "BAS FBU K5B Parametere entreprenør avklaring .xlsx";
    private const string BasModelTitle = "U_F_BAS_FBU_RIE_XXX";
    private const string TemporaryDeliveryWorkset = "RIE Temp Varelevering";

    private static readonly HashSet<long> ElectricalCategoryIds = new(
        new[]
        {
            BuiltInCategory.OST_CableTray,
            BuiltInCategory.OST_CableTrayFitting,
            BuiltInCategory.OST_Conduit,
            BuiltInCategory.OST_ConduitFitting,
            BuiltInCategory.OST_DataDevices,
            BuiltInCategory.OST_FireAlarmDevices,
            BuiltInCategory.OST_ElectricalEquipment,
            BuiltInCategory.OST_ElectricalFixtures,
            BuiltInCategory.OST_LightingFixtures,
            BuiltInCategory.OST_LightingDevices,
            BuiltInCategory.OST_CommunicationDevices,
            BuiltInCategory.OST_SecurityDevices
        }.Select(category => new ElementId(category).Value));

    private static readonly HashSet<long> CenterLineCategoryIds = new(
        Enum.GetValues(typeof(BuiltInCategory)).Cast<BuiltInCategory>()
            .Where(category => category.ToString().EndsWith("CenterLine", StringComparison.Ordinal))
            .Select(category => new ElementId(category).Value));

    internal string Execute(Document document, string workspaceRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSupportedModel(document);
        string reportDirectory = Path.Combine(ResolveRoot(workspaceRoot), "logs", "reports");
        Directory.CreateDirectory(reportDirectory);

        int k5bCount = 0;
        int excludedWorkset = 0, excludedIfc = 0, excludedFamily = 0, excludedFittings = 0, excludedGas = 0, excludedExtinguish = 0, excludedBox = 0;
        var groups = new Dictionary<(string, string, string, string, string), (int Count, SortedSet<string> Posts)>();
        var ifcGroups = new Dictionary<(string, string, string, string, string), (int Count, SortedSet<string> Posts)>();
        foreach (Element element in new FilteredElementCollector(document).WhereElementIsNotElementType())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsRule3Candidate(element) || !IsK5B(element)) continue;
            if (IsTemporaryDelivery(element)) { excludedWorkset++; continue; }
            string familyName = GetFamilyName(element);
            if (familyName.StartsWith(ExcludedFamilyPrefix, StringComparison.OrdinalIgnoreCase)) { excludedFamily++; continue; }
            if (familyName.Contains(ExcludedFamilyText, StringComparison.OrdinalIgnoreCase)) { excludedGas++; continue; }
            if (ExcludedBoxTexts.Any(text => familyName.Contains(text, StringComparison.OrdinalIgnoreCase))) { excludedBox++; continue; }
            if (familyName.StartsWith(ExcludedFamilyPrefix2, StringComparison.OrdinalIgnoreCase)) { excludedExtinguish++; continue; }
            if (ExcludedCategoryIds.Contains(element.Category.Id.Value)) { excludedFittings++; continue; }
            bool ifcExcluded = IsExcludedFromIfc(element);
            if (ifcExcluded) excludedIfc++; else k5bCount++;
            var key = (familyName,
                GetTypeName(element),
                GetSpecialDescription(element),
                GetInstanceParameterText(element, "FOB_ENTstatus"),
                GetInstanceParameterText(element, "FOB_Leverandorprosjektering"));
            var target = ifcExcluded ? ifcGroups : groups;
            if (!target.TryGetValue(key, out var group)) group = (0, new SortedSet<string>(StringComparer.OrdinalIgnoreCase));
            group.Posts.Add(GetInstanceParameterText(element, "FOB_Mengdelistepost"));
            target[key] = (group.Count + 1, group.Posts);
        }

        // Radene bygges fra familie og spesialbeskrivelse, med ENTstatus og leverandørprosjektering; mengdelisteposter slås sammen per rad.
        static List<string[]> BuildRows(Dictionary<(string, string, string, string, string), (int Count, SortedSet<string> Posts)> source) => source
            .OrderBy(pair => pair.Key.Item1, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Key.Item2, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Key.Item3, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Key.Item4, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Key.Item5, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new[]
            {
                pair.Key.Item1, pair.Key.Item2, pair.Key.Item3, pair.Key.Item4, pair.Key.Item5,
                string.Join(" | ", pair.Value.Posts),
                pair.Value.Count.ToString(CultureInfo.InvariantCulture)
            })
            .ToList();
        List<string[]> rows = BuildRows(groups);
        List<string[]> ifcRows = BuildRows(ifcGroups);

        cancellationToken.ThrowIfCancellationRequested();
        string reportPath = Path.Combine(reportDirectory, ReportFileName);
        {
            var exceptionRows = new List<string[]>
            {
                Exception("Workset RIE Temp Varelevering", "Som i Regel 3 (kun BAS)", excludedWorkset),
                Exception(ExcludedFamilyPrefix, "Familienavn begynner med", excludedFamily),
                Exception("Cable Tray Fittings og Conduit Fittings", "Kategori", excludedFittings),
                Exception(ExcludedFamilyText, "Familienavn inneholder", excludedGas),
                Exception(ExcludedFamilyPrefix2, "Familienavn begynner med", excludedExtinguish),
                Exception(string.Join(" / ", ExcludedBoxTexts), "Familienavn inneholder", excludedBox),
                new[] { "Senterlinjer og kategorier utenfor Regel 3", "Kategori (utelates alltid)", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty }
            };
            // IFC-ekskluderte K5B-elementer vises her, én rad per kombinasjon, og ikke i hovedfanen.
            exceptionRows.AddRange(ifcRows.Select(row => new[]
            {
                "MC Exclude From IFC View aktiv", "Én rad per kombinasjon", row[6],
                row[0], row[1], row[2], row[3], row[4], row[5]
            }));
            var exceptionHeaders = new[]
            {
                "Unntak", "Type", "Antall utelatt", "Familienavn", "Familietype", "PGF_Spesialbeskrivelse",
                "FOB_ENTstatus", "FOB_Leverandorprosjektering", "FOB_Mengdelistepost"
            };
            var exceptionWidths = new Dictionary<string, double>(ColumnWidths, StringComparer.Ordinal)
            {
                ["Unntak"] = 48, ["Type"] = 32, ["Antall utelatt"] = 16
            };
            ExcelListReportWriter.Write(reportPath, new[]
            {
                new ExcelListReportWriter.WorksheetData("K5B familier", Headers, rows, null, ColumnWidths),
                new ExcelListReportWriter.WorksheetData("Unntaksliste", exceptionHeaders, exceptionRows, null, exceptionWidths)
            }, overwriteExisting: true);
        }

        return string.Format(CultureInfo.InvariantCulture,
            "Regel 15 v{0}: K5B-elementer {1}; unike rader {2}; utelatt som i Regel 3: workset RIE Temp Varelevering {3}; IFC-ekskluderte vist i Unntaksliste-fanen {4}; utelatt: familier som begynner med 3D Detaljpil RIE {5}, cable tray fittings og conduit fittings {6}, familier som inneholder gass {7}, familier som begynner med Slokkeanlegg {8}, familier som inneholder veggboks/takboks {9}; rapport: {10}",
                                    Version, k5bCount, rows.Count, excludedWorkset, excludedIfc, excludedFamily, excludedFittings, excludedGas, excludedExtinguish, excludedBox, reportPath);
    }

    private static string[] Exception(string name, string type, int count) => new[]
    {
        name, type, count.ToString(CultureInfo.InvariantCulture), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty
    };

    private static bool IsRule3Candidate(Element element)
    {
        long categoryId = element.Category?.Id.Value ?? long.MinValue;
        return ElectricalCategoryIds.Contains(categoryId);
    }

    private static bool IsTemporaryDelivery(Element element) =>
        string.Equals(element.Document.Title, BasModelTitle, StringComparison.OrdinalIgnoreCase)
        && string.Equals(element.Document.GetWorksetTable().GetWorkset(element.WorksetId)?.Name,
            TemporaryDeliveryWorkset, StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedFromIfc(Element element)
    {
        IList<Parameter> parameters = element.GetParameters(IfcExcludeParameterName);
        return parameters.Count == 1
            && parameters[0].StorageType == StorageType.Integer
            && parameters[0].HasValue
            && parameters[0].AsInteger() != 0;
    }


    private static bool IsK5B(Element element)
    {
        long categoryId = element.Category?.Id.Value ?? long.MinValue;
        if (categoryId == long.MinValue || CenterLineCategoryIds.Contains(categoryId)) return false;
        IList<Parameter> parameters = element.GetParameters("FOB_Entreprise");
        return parameters.Count == 1
            && parameters[0].StorageType == StorageType.String
            && string.Equals(parameters[0].AsString(), "K5B", StringComparison.Ordinal);
    }

    private static string GetFamilyName(Element element) => element is FamilyInstance instance
        ? instance.Symbol.Family?.Name ?? string.Empty
        : (element.Document.GetElement(element.GetTypeId()) as ElementType)?.FamilyName ?? string.Empty;

    private static string GetTypeName(Element element) =>
        (element.Document.GetElement(element.GetTypeId()) as ElementType)?.Name ?? string.Empty;

    // Spesialbeskrivelse som er identisk med merkestrengen samles til én rad per familie.
    private static string GetSpecialDescription(Element element)
    {
        string description = GetInstanceParameterText(element, "PGF_Spesialbeskrivelse");
        string markString = GetInstanceParameterText(element, "FOB_Merkestreng");
        bool isMarkString = string.Equals(description.Trim(), markString.Trim(), StringComparison.OrdinalIgnoreCase)
            || MarkStringPattern.IsMatch(description.Trim());
        return description.Length > 0 && description != "--" && isMarkString
            ? UsedMarkStringText
            : description;
    }

    private static string GetInstanceParameterText(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return string.Join(" | ", parameters.Select(GetParameterText));
    }

    // Ja/Nei-parametere uten verdi (HasValue=false) er inaktive, altså Nei.
    private static string GetParameterText(Parameter parameter)
    {
        if (parameter.StorageType == StorageType.Integer
            && parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo)
            return parameter.AsInteger() != 0 ? "Ja" : "Nei";
        return (parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString()) ?? string.Empty;
    }

    private static void EnsureSupportedModel(Document document)
    {
        bool isSta = string.Equals(document.Title, StaModelTitle, StringComparison.Ordinal)
            && string.Equals(document.PathName, StaModelPath, StringComparison.Ordinal);
        if (!isSta)
            throw new InvalidOperationException("Regel 15 støtter bare den verifiserte BAS FBU-modellen.");
    }

    private static string ResolveRoot(string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(workspaceRoot);
        if (workspaceRoot.Length > 1024) throw new ArgumentException("Arbeidsområderoten er for lang.");
        string root;
        if (workspaceRoot.Length == 0)
            root = Path.GetDirectoryName(typeof(Rule15K5BFamilyReport).Assembly.Location)
                ?? throw new InvalidOperationException("Runnerens plassering er ukjent; oppgi arbeidsområderot.");
        else
        {
            if (!Path.IsPathFullyQualified(workspaceRoot))
                throw new ArgumentException("Arbeidsområderoten må være en absolutt katalogbane.");
            root = Path.GetFullPath(workspaceRoot);
        }
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Fant ikke arbeidsområderoten: " + root);
        return root;
    }
}
