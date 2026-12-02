#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using Autodesk.Revit.DB;
using System.Xml.Linq;

namespace CW.Assistant.Generated;

internal sealed class Rule14MissingRoomInformationReport
{
    internal const string Version = "0.0.12";
    internal const string StaModelTitle = "U_F_BAS_FBU_RIE_XXX";
    internal const string StaModelPath = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";

    internal static readonly string[] RoomParameterNames = { "Romnavn", "dRofus_RoomfunctionNo" };
    internal static readonly string[] Headers =
    {
        "Avvik", "ElementId", "Revit-kategori", "FOB_Leveransepakke", "FOB_Entreprise",
        "FOB_Merkestreng", "PGF_RIE_Kommentar", "Familienavn", "Type", "Romnavn", "dRofus_RoomfunctionNo"
    };
    internal static readonly string[] ExceptionHeaders = Headers.Append("Unntaksregel").ToArray();

    private static readonly IReadOnlyDictionary<string, double> ReportColumnWidths =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Avvik"] = 48,
            ["ElementId"] = 14,
            ["Revit-kategori"] = 24,
            ["FOB_Leveransepakke"] = 22,
            ["FOB_Entreprise"] = 16,
            ["FOB_Merkestreng"] = 34,
            ["PGF_RIE_Kommentar"] = 48,
            ["Familienavn"] = 30,
            ["Type"] = 30,
            ["Romnavn"] = 24,
            ["dRofus_RoomfunctionNo"] = 24,
            ["Unntaksregel"] = 48
        };

    private const string MissingMarker = "--";
    private const string IfcExcludeParameterName = "MC Exclude From IFC View";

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
        string root = ResolveRoot(workspaceRoot);
        string reportDirectory = Path.Combine(root, "logs", "reports");
        Directory.CreateDirectory(reportDirectory);
        List<Rule14ExceptionRule> exceptionRules = Rule14ExceptionRules.ReadWorkbookExceptions(
            Rule14ExceptionRules.GetWorkbookPath(root));

        int scopedCount = 0;
        var rows = new List<string[]>();
        var exceptionRows = new List<string[]>();
        List<Element> elements = new FilteredElementCollector(document)
            .WhereElementIsNotElementType()
            .ToElements()
            .OrderBy(element => element.Id.Value)
            .ToList();

        foreach (Element element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsTarget(element)) continue;
            scopedCount++;

            var issues = new List<string>();
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            bool requiresPlaceholder = RequiresRoomPlaceholder(element);
            foreach (string parameterName in RoomParameterNames)
            {
                IList<Parameter> parameters = element.GetParameters(parameterName);
                string value = string.Join(" | ", parameters.Select(GetParameterText));
                values[parameterName] = value;

                string? issue = Rule14RoomValueValidator.FindParameterIssue(
                    parameters.Select(parameter => (parameter.StorageType.ToString(),
                        parameter.StorageType == StorageType.String ? parameter.AsString() : null)).ToArray(),
                    requiresPlaceholder);
                if (issue is not null) issues.Add(parameterName + ": " + issue);
            }

            if (issues.Count == 0) continue;
            string familyName = GetFamilyName(element);
            string[] row = new[]
            {
                string.Join("; ", issues),
                element.Id.Value.ToString(CultureInfo.InvariantCulture),
                element.Category?.Name ?? string.Empty,
                GetInstanceParameterText(element, "FOB_Leveransepakke"),
                GetInstanceParameterText(element, "FOB_Entreprise"),
                GetInstanceParameterText(element, "FOB_Merkestreng"),
                GetInstanceParameterText(element, "PGF_RIE_Kommentar"),
                familyName,
                GetTypeName(element),
                values["Romnavn"],
                values["dRofus_RoomfunctionNo"]
            };
            bool isConduit = IsCategory(element, BuiltInCategory.OST_Conduit);
            bool isConduitFitting = IsCategory(element, BuiltInCategory.OST_ConduitFitting);
            string? sizeValue = GetSingleStringInstanceParameter(element, "Size");
            Rule14ExceptionRule? exceptionRule = exceptionRules.FirstOrDefault(rule =>
                rule.MatchesElement(familyName, isConduit, isConduitFitting, GetTypeName(element), sizeValue));
            if (exceptionRule is null)
                rows.Add(row);
            else
                exceptionRows.Add(row.Append(exceptionRule.Description).ToArray());
        }

        cancellationToken.ThrowIfCancellationRequested();
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string reportPath = Path.Combine(reportDirectory, "Mangler_rominformasjon " + timestamp + ".xlsx");
        Rule14ReportFileManager.DeleteMostRecentReport(reportDirectory);
        int writeAttempts = Rule14ReportFileManager.WriteReportWithRetry(reportPath, temporaryPath =>
            ExcelListReportWriter.Write(temporaryPath, new[]
        {
            new ExcelListReportWriter.WorksheetData("Mangler rominfo", Headers, rows, columnWidths: ReportColumnWidths),
            new ExcelListReportWriter.WorksheetData("Unntak", ExceptionHeaders, exceptionRows, columnWidths: ReportColumnWidths)
        }), cancellationToken);

        string result = string.Format(CultureInfo.InvariantCulture,
            "Regel 14 v{0}: elementer i utvalget {1}; mangler eller ugyldig rominformasjon {2}; unntatt etter arbeidsboken {3}; rapport: {4}",
            Version, scopedCount, rows.Count, exceptionRows.Count, reportPath);
        return writeAttempts == 1
            ? result
            : result + "; rapporten ble skrevet etter " + writeAttempts.ToString(CultureInfo.InvariantCulture) + " forsøk.";
    }

    private static bool IsTarget(Element element)
    {
        long categoryId = element.Category?.Id.Value ?? long.MinValue;
        if (!ElectricalCategoryIds.Contains(categoryId) || CenterLineCategoryIds.Contains(categoryId)) return false;
        if (element.Document.GetElement(element.CreatedPhaseId) is Phase phase
            && string.Equals(phase.Name, "PERMANENT", StringComparison.Ordinal)) return false;
        if ((IsCategory(element, BuiltInCategory.OST_Conduit)
                || IsCategory(element, BuiltInCategory.OST_ConduitFitting))
            && Rule14RoomValueValidator.HasSizeBelow50Mm(GetSingleStringInstanceParameter(element, "Size")))
            return false;
        if (IsExcludedFromIfc(element)) return false;

        IList<Parameter> parameters = element.GetParameters("FOB_Entreprise");
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.String) return false;
        string enterprise = parameters[0].AsString() ?? string.Empty;
        return string.Equals(enterprise, "K5B", StringComparison.Ordinal)
            || (string.IsNullOrWhiteSpace(enterprise) && !parameters[0].IsReadOnly);
    }

    private static bool RequiresRoomPlaceholder(Element element)
    {
        if ((IsCategory(element, BuiltInCategory.OST_Conduit)
                || IsCategory(element, BuiltInCategory.OST_ConduitFitting))
            && !Rule14RoomValueValidator.RequiresConduitPlaceholder(
                GetInstanceParameterText(element, "FOB_Entreprise"),
                GetSingleStringInstanceParameter(element, "Size"))) return false;
        if (IsCategory(element, BuiltInCategory.OST_Conduit)
            || IsCategory(element, BuiltInCategory.OST_ConduitFitting)) return true;

        IList<Parameter> parameters = element.GetParameters("FOB_Eksistensstatus");
        return parameters.Count == 1
            && parameters[0].StorageType == StorageType.String
            && string.Equals(parameters[0].AsString(), "Infoelement", StringComparison.Ordinal);
    }

    private static bool IsExcludedFromIfc(Element element)
    {
        IList<Parameter> parameters = element.GetParameters(IfcExcludeParameterName);
        return parameters.Count == 1
            && parameters[0].StorageType == StorageType.Integer
            && parameters[0].HasValue
            && parameters[0].AsInteger() != 0;
    }

    private static bool IsCategory(Element element, BuiltInCategory category) =>
        element.Category is not null && element.Category.Id.Value == (long)category;

    private static ElementType? GetTypeElement(Element element) =>
        element.Document.GetElement(element.GetTypeId()) as ElementType;

    private static string GetFamilyName(Element element) => element is FamilyInstance instance
        ? instance.Symbol.Family?.Name ?? string.Empty
        : GetTypeElement(element)?.FamilyName ?? string.Empty;

    private static string GetTypeName(Element element) => GetTypeElement(element)?.Name ?? string.Empty;

    private static string GetInstanceParameterText(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 ? GetParameterText(parameters[0]) : string.Empty;
    }

    private static string? GetSingleStringInstanceParameter(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
            ? parameters[0].AsString()
            : null;
    }

    private static string GetParameterText(Parameter parameter)
    {
        string? value = parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString();
        return value ?? string.Empty;
    }

    private static void EnsureSupportedModel(Document document)
    {
        bool isSta = string.Equals(document.Title, StaModelTitle, StringComparison.Ordinal)
            && string.Equals(document.PathName, StaModelPath, StringComparison.Ordinal);
        if (!isSta)
            throw new InvalidOperationException("Regel 14 støtter bare den verifiserte BAS FBU-modellen.");
    }

    private static string ResolveRoot(string workspaceRoot)
    {
        if (workspaceRoot is null) throw new ArgumentNullException(nameof(workspaceRoot));
        if (workspaceRoot.Length > 1024) throw new ArgumentException("Arbeidsområderoten er for lang.");
        string root;
        if (workspaceRoot.Length == 0)
            root = Path.GetDirectoryName(typeof(Rule14MissingRoomInformationReport).Assembly.Location)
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

public static class Rule14PythonActionBridge
{
    public static string Execute(Document document, string workspaceRoot) =>
        new Rule14MissingRoomInformationReport().Execute(document, workspaceRoot, CancellationToken.None);
}