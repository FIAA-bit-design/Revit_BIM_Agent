#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CW.Assistant.Generated;

public sealed class DrofusQueuedMember
{
    public long ElementId { get; set; }
    public string UniqueId { get; set; } = "";
    public int OccurrenceId { get; set; }
    public string TypeName { get; set; } = "";
    public string FamilyName { get; set; } = "";
    public string DeliveryPackage { get; set; } = "";
    public bool IsC4 { get; set; }
    public bool IsFitting { get; set; }
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public double LengthFeet { get; set; }
    public string Mark { get; set; } = "";
    public string Sequence { get; set; } = "";
    public int RoomId { get; set; }
    public string RoomNumber { get; set; } = "";
    public string RoomName { get; set; } = "";
    public string State { get; set; } = "";
}

public sealed class DrofusQueuedRoute
{
    public string Route { get; set; } = "";
    public string RepresentativeUniqueId { get; set; } = "";
    public string SelectionReason { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string Detail { get; set; } = "";
    public DateTime RegisteredAt { get; set; }
    public DateTime? LastUpdatedAt { get; set; }
    public string? OccurrenceTransferSourceUniqueId { get; set; }
    public string? OccurrenceTransferTargetUniqueId { get; set; }
    public int? TransferredOccurrenceId { get; set; }
    public Dictionary<string, int> OccurrenceIdSnapshot { get; set; } = new(StringComparer.Ordinal);
    public List<string> SupersededRouteSnapshots { get; set; } = new();
    public List<DrofusQueuedRoute> SelectionOriginalRoutes { get; set; } = new();
    public List<DrofusQueuedRoute> SelectionRemainingRoutes { get; set; } = new();
    public Dictionary<string, string> SelectionMarkSnapshot { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SelectionSequenceSnapshot { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SelectionRoomNameSnapshot { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SelectionRoomFunctionNoSnapshot { get; set; } = new(StringComparer.Ordinal);
    public string SelectionColorViewUniqueId { get; set; } = "";
    public Dictionary<string, bool> TransferVisibilitySnapshot { get; set; } = new(StringComparer.Ordinal);
    public List<DrofusQueuedMember> Members { get; set; } = new();
}

public sealed class DrofusRouteQueue
{
    public int Schema { get; set; } = 1;
    public string ModelPath { get; set; } = DrofusRouteQueueStore.FbuModel;
    public string ViewUniqueId { get; set; } = DrofusRouteQueueStore.FbuViewUid;
    public List<DrofusQueuedRoute> Routes { get; set; } = new();
}

public sealed record DrofusRunLogConsolidationResult(
    int Migrated, int Deleted, IReadOnlyList<string> Retained);

public sealed record FasitOccurrenceResolution(
    int OccurrenceId, string Mark, bool UpdateOccurrenceId, bool UpdateMark, string? Issue);

public sealed record DrofusRoomFasitSource(
    long ElementId, string Mark, string DeliveryPackage, string RoomName, string RoomNumber);

public static class DrofusRouteQueueStore
{
    public const string RegisterAndColorAction = "RegisterAndColor";
    public const string RegisterSelectionReplacementReason = "RegisterSelection replaced prior selection membership.";
    public const string RegisterSelectionRemainingReason = "RegisterSelection retained unselected members; fresh registration required.";
    public const string RegisterSelectionMergeReason = "RegisterSelection merged fully selected Applied routes.";
    public const string RegisterSelectionBlockedReplacementReason =
        "RegisterSelection replaced a fully selected stale type/dimension Blocked route.";
    public const string RegisterSelectionFasitMarkReason =
        "RegisterSelection synchronized a fully selected route to its confirmed dRofus mark.";
    public const string ReapplyBlockedRouteReason =
        "ReapplyBlockedRoutes re-registered an explicitly named Blocked route after fresh uniform-mark verification.";
    public const string FbuModel = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";
    public const string FbuViewUid = "5e8f81e4-fcff-4378-8a08-70d893e9ab6c-0110f8e2";
    public const string FbuViewName = "KS Kablebro dRofus";
    public const string FbuSelectionViewUid = "5e8f81e4-fcff-4378-8a08-70d893e9ab6c-0110f8e2";
    public const string FbuSelectionViewName = "KS Kablebro dRofus";
    
    // Ekstra BAS-view som også støttes for RegisterSelection
    public const string BasAllViewUid = "479f7cc6-80a4-453a-8f79-02890b2c9118-0111cc4d";
    public const string BasAllViewName = "KS Kablebro alle K5B";
    
    // BAS-kompatibilitetstilgang (aliaser for STA-koden)
    public const string BasViewName = FbuViewName;
    public const string BasSelectionViewName = FbuSelectionViewName;

    public static bool IsRegisterSelectionSourceView(string viewUniqueId) =>
        StringComparer.Ordinal.Equals(viewUniqueId, FbuViewUid)
        || StringComparer.Ordinal.Equals(viewUniqueId, FbuSelectionViewUid)
        || StringComparer.Ordinal.Equals(viewUniqueId, BasAllViewUid);

    public static string NormalizeRegisterAction(string action) =>
        StringComparer.Ordinal.Equals(action, RegisterAndColorAction) ? "RegisterSelection" : action;
    public const string NoOccurrenceBlockedDetail =
        "Ingen medlem har positiv occurrence-ID; alle gruppemedlemmer skjules i aktivt view.";
    private static readonly Regex TimestampedRunLogName = new(
        @"^FBU STA strekk ko \d{8}_\d{6}_\d{7}\.txt$", RegexOptions.CultureInvariant);

    public static DrofusRouteQueue Load(string path) => Load(path, FbuModel, FbuViewUid);

    public static DrofusRunLogConsolidationResult UpdateSharedRunLog(string reportsDirectory,
        IReadOnlyList<string> currentRunLines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportsDirectory);
        ArgumentNullException.ThrowIfNull(currentRunLines);
        Directory.CreateDirectory(reportsDirectory);
        string sharedPath = Path.Combine(reportsDirectory, "FBU STA strekk ko.txt");
        string existingContent = File.Exists(sharedPath) ? File.ReadAllText(sharedPath, Encoding.UTF8) : "";
        string[] legacyLogs = Directory.EnumerateFiles(reportsDirectory, "FBU STA strekk ko *.txt")
            .Where(path => TimestampedRunLogName.IsMatch(Path.GetFileName(path)))
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();
        string[] logsToMigrate = legacyLogs.Where(path => !existingContent.Contains(
            "===== LEGACY RUN: " + Path.GetFileName(path) + " =====", StringComparison.Ordinal)).ToArray();
        string temporaryPath = sharedPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (File.Exists(sharedPath))
                {
                    using var existing = new FileStream(sharedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    existing.CopyTo(output);
                }
                using var writer = new StreamWriter(output, new UTF8Encoding(false), 1024, leaveOpen: true);
                foreach (string legacyLog in logsToMigrate)
                {
                    string content = File.ReadAllText(legacyLog, Encoding.UTF8);
                    writer.WriteLine();
                    writer.WriteLine("===== LEGACY RUN: " + Path.GetFileName(legacyLog) + " =====");
                    writer.Write(content);
                    if (!content.EndsWith("\n", StringComparison.Ordinal)) writer.WriteLine();
                }
                writer.WriteLine();
                writer.WriteLine("===== CURRENT RUN =====");
                foreach (string line in currentRunLines) writer.WriteLine(line);
                writer.Flush();
                output.Flush(true);
            }

            if (File.Exists(sharedPath)) File.Replace(temporaryPath, sharedPath, null);
            else File.Move(temporaryPath, sharedPath);

            int deleted = 0;
            var retained = new List<string>();
            foreach (string legacyLog in legacyLogs)
            {
                try
                {
                    File.Delete(legacyLog);
                    deleted++;
                }
                catch (IOException) { retained.Add(legacyLog); }
                catch (UnauthorizedAccessException) { retained.Add(legacyLog); }
            }
            return new DrofusRunLogConsolidationResult(logsToMigrate.Length, deleted, retained);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public static DrofusRouteQueue Load(string path, string modelPath, string viewUniqueId)
    {
        var queue = File.Exists(path)
            ? JsonSerializer.Deserialize<DrofusRouteQueue>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Tomt koregister.")
            : new DrofusRouteQueue { ModelPath = modelPath, ViewUniqueId = viewUniqueId };
        Validate(queue);
        if (queue.ModelPath != modelPath || queue.ViewUniqueId != viewUniqueId)
            throw new InvalidDataException("Koregisteret tilhorer en annen modell eller et annet view.");
        return queue;
    }

    public static Dictionary<int, string> LoadConfirmedMarks(string path, string modelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        // Delt lesing, slik at fasiten kan leses mens den er åpen i Excel.
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read);
        XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace officeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace packageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

        XDocument workbook = LoadXml(archive, "xl/workbook.xml");
        XElement sheet = workbook.Root?.Element(spreadsheet + "sheets")?.Elements(spreadsheet + "sheet").FirstOrDefault()
            ?? throw new InvalidDataException("Fasitlisten mangler et regneark.");
        string relationshipId = (string?)sheet.Attribute(officeRelationships + "id")
            ?? throw new InvalidDataException("Fasitlisten mangler regnearkreferanse.");
        XDocument relationships = LoadXml(archive, "xl/_rels/workbook.xml.rels");
        string target = (string?)relationships.Root?.Elements(packageRelationships + "Relationship")
            .SingleOrDefault(relation => (string?)relation.Attribute("Id") == relationshipId)?.Attribute("Target")
            ?? throw new InvalidDataException("Fant ikke regnearket i fasitlisten.");
        string sheetPath = ResolveWorkbookTarget(target);
        XDocument worksheet = LoadXml(archive, sheetPath);
        string[] sharedStrings = archive.GetEntry("xl/sharedStrings.xml") is { } sharedEntry
            ? ReadSharedStrings(sharedEntry, spreadsheet)
            : Array.Empty<string>();

        XElement[] rows = worksheet.Root?.Element(spreadsheet + "sheetData")?.Elements(spreadsheet + "row").ToArray()
            ?? throw new InvalidDataException("Fasitarket mangler rader.");
        if (rows.Length < 2) throw new InvalidDataException("Fasitarket mangler datarader.");
        Dictionary<int, string> header = ReadRow(rows[0], spreadsheet, sharedStrings);
        int modelColumn = header.SingleOrDefault(cell =>
            cell.Value.Contains("Modelnavn", StringComparison.OrdinalIgnoreCase)).Key;
        int occurrenceColumn = header.SingleOrDefault(cell => cell.Value == "ID").Key;
        int markColumn = header.SingleOrDefault(cell =>
            cell.Value == "FOB_Merkestreng (Forekomst)").Key;
        if (modelColumn < 1 || occurrenceColumn < 1 || markColumn < 1)
            throw new InvalidDataException("Fasitarket mangler Modelnavn-, ID- eller FOB_Merkestreng-kolonne.");

        var result = new Dictionary<int, string>();
        foreach (XElement row in rows.Skip(1))
        {
            Dictionary<int, string> cells = ReadRow(row, spreadsheet, sharedStrings);
            if (!cells.TryGetValue(modelColumn, out string? rowModel) || rowModel != modelName
                || !cells.TryGetValue(occurrenceColumn, out string? occurrenceText)
                || !int.TryParse(occurrenceText, NumberStyles.None, CultureInfo.InvariantCulture, out int occurrenceId)
                || occurrenceId <= 0
                || !cells.TryGetValue(markColumn, out string? mark)
                || string.IsNullOrWhiteSpace(mark))
                continue;
            if (result.TryGetValue(occurrenceId, out string? existingMark))
            {
                if (!StringComparer.Ordinal.Equals(existingMark, mark))
                    throw new InvalidDataException("Fasiten har flere merkestrenger for occurrence-ID " + occurrenceId + ".");
                throw new InvalidDataException("Fasiten har duplikat occurrence-ID " + occurrenceId + ".");
            }
            result[occurrenceId] = mark;
        }

        if (result.Count == 0) throw new InvalidDataException("Fasitarket har ingen gyldige rader for " + modelName + ".");
        return result;
    }

    public static bool CanMergeFasitMarkRoutes(IReadOnlyList<DrofusQueuedRoute> routes,
        IReadOnlySet<string> selectedUniqueIds, string sourceUniqueId, int sourceOccurrenceId)
    {
        if (routes.Count < 2 || sourceOccurrenceId <= 0
            || routes.SelectMany(route => route.Members).Select(member => member.UniqueId)
                .Distinct(StringComparer.Ordinal).Count() != selectedUniqueIds.Count
            || !routes.SelectMany(route => route.Members).All(member => selectedUniqueIds.Contains(member.UniqueId)))
            return false;

        DrofusQueuedRoute[] sourceRoutes = routes.Where(route => route.Members.Any(member =>
            member.UniqueId == sourceUniqueId && member.OccurrenceId == sourceOccurrenceId)).ToArray();
        if (sourceRoutes.Length != 1) return false;

        foreach (DrofusQueuedRoute route in routes)
        {
            if (route.Members.Count != 1 || route.RepresentativeUniqueId != route.Members[0].UniqueId
                || route.TransferredOccurrenceId.HasValue || route.OccurrenceTransferSourceUniqueId is not null
                || route.OccurrenceTransferTargetUniqueId is not null || route.OccurrenceIdSnapshot.Count != 0
                || route.SupersededRouteSnapshots.Count != 0 || route.TransferVisibilitySnapshot.Count != 0)
                return false;
            if (ReferenceEquals(route, sourceRoutes[0]))
            {
                if (route.Status != "Applied" || route.Members[0].UniqueId != sourceUniqueId)
                    return false;
            }
            else if (route.Status != "Blocked" || route.Members[0].OccurrenceId != 0
                || route.Detail != NoOccurrenceBlockedDetail)
                return false;
        }

        return true;
    }

    public static void Validate(DrofusRouteQueue queue)
    {
        if (queue.Schema != 1 || queue.ModelPath != FbuModel || queue.ViewUniqueId != FbuViewUid || queue.Routes is null)
            throw new InvalidDataException("Feil skjemaversjon/modell/view i koregister.");
        var uids = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<long>();
        var routes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in queue.Routes)
        {
            if (route is null || string.IsNullOrWhiteSpace(route.Route) || !routes.Add(route.Route)
                || route.Status is not ("Pending" or "Applied" or "Blocked")
                || route.Members is null || route.Members.Count < 1
                || route.Members.Count(m => m.UniqueId == route.RepresentativeUniqueId) != 1
                || route.Status != "Blocked"
                    && route.Members.Single(m => m.UniqueId == route.RepresentativeUniqueId).IsFitting
                || route.OccurrenceIdSnapshot is null
                || route.SupersededRouteSnapshots is null
                || route.SelectionOriginalRoutes is null || route.SelectionRemainingRoutes is null
                || route.SelectionMarkSnapshot is null || route.SelectionSequenceSnapshot is null
                || route.SelectionRoomNameSnapshot is null || route.SelectionRoomFunctionNoSnapshot is null
                || route.TransferVisibilitySnapshot is null
                || route.Status != "Blocked" && route.Members.Any(member => string.IsNullOrWhiteSpace(member.DeliveryPackage)))
                throw new InvalidDataException("Ugyldig gruppe/representant/status.");
            bool hasLegacyTransfer = route.OccurrenceTransferSourceUniqueId is not null || route.TransferredOccurrenceId is not null;
            bool hasOccurrenceMerge = route.OccurrenceIdSnapshot.Count > 0;
            bool hasTransfer = hasLegacyTransfer || hasOccurrenceMerge;
            string transferTargetUniqueId = route.OccurrenceTransferTargetUniqueId ?? route.RepresentativeUniqueId;
            if (route.OccurrenceTransferTargetUniqueId is not null
                && route.Members.Count(member => member.UniqueId == route.OccurrenceTransferTargetUniqueId) != 1)
                throw new InvalidDataException("Ugyldig transfer-mål i køgruppen.");
            if (hasLegacyTransfer && (string.IsNullOrWhiteSpace(route.OccurrenceTransferSourceUniqueId)
                || route.TransferredOccurrenceId is not > 0
                || route.OccurrenceTransferSourceUniqueId == transferTargetUniqueId
                || route.Members.Count(member => member.UniqueId == route.OccurrenceTransferSourceUniqueId) != 1
                || route.Members.Single(member => member.UniqueId == route.OccurrenceTransferSourceUniqueId).OccurrenceId != 0
                || route.Members.Count(member => member.OccurrenceId > 0) != 1
                || route.Members.Single(member => member.UniqueId == transferTargetUniqueId).OccurrenceId != route.TransferredOccurrenceId))
                throw new InvalidDataException("Ugyldig occurrence-overføring i køgruppen.");
            if (hasOccurrenceMerge && (hasLegacyTransfer
                || string.IsNullOrWhiteSpace(route.OccurrenceTransferTargetUniqueId)
                || route.OccurrenceIdSnapshot.Count != route.Members.Count
                || route.Members.Any(member => !route.OccurrenceIdSnapshot.ContainsKey(member.UniqueId)
                    || route.OccurrenceIdSnapshot[member.UniqueId] < 0)
                || route.OccurrenceIdSnapshot[route.OccurrenceTransferTargetUniqueId] <= 0
                || route.Members.Single(member => member.UniqueId == route.OccurrenceTransferTargetUniqueId).OccurrenceId
                    != route.OccurrenceIdSnapshot[route.OccurrenceTransferTargetUniqueId]
                || route.Members.Count(member => member.OccurrenceId > 0) != 1
                || route.OccurrenceIdSnapshot.Values.Count(value => value > 0) is < 1 or > 2
                || route.OccurrenceIdSnapshot.Values.Where(value => value > 0).Distinct().Count()
                    != route.OccurrenceIdSnapshot.Values.Count(value => value > 0)))
                throw new InvalidDataException("Ugyldig snapshot av occurrence-ID-er ved sammenslåing.");
            bool canRestoreRegisterVisibility =
                route.SelectionReason is RegisterSelectionBlockedReplacementReason or ReapplyBlockedRouteReason
                    or RegisterSelectionFasitMarkReason or RegisterSelectionReplacementReason;
            if (route.TransferVisibilitySnapshot.Count > 0 && (!hasTransfer && !canRestoreRegisterVisibility
                || route.TransferVisibilitySnapshot.Count != route.Members.Count
                || route.Members.Any(member => !route.TransferVisibilitySnapshot.ContainsKey(member.UniqueId))))
                throw new InvalidDataException("Ugyldig synlighetssnapshot for occurrence-overføring.");
            if (route.SupersededRouteSnapshots.Count > 0 && !hasTransfer
                && route.SelectionReason != RegisterSelectionMergeReason && !canRestoreRegisterVisibility)
                throw new InvalidDataException("Bare en occurrence-overføring kan inneholde erstattede køgrupper.");
            foreach (string snapshot in route.SupersededRouteSnapshots)
                ValidateSupersededRouteSnapshot(snapshot);
            if (route.SelectionMarkSnapshot.Count > 0
                && (route.SelectionReason != RegisterSelectionReplacementReason
                    || string.IsNullOrWhiteSpace(route.SelectionColorViewUniqueId)
                    || route.SelectionMarkSnapshot.Count != route.Members.Count
                    || route.Members.Any(member => !route.SelectionMarkSnapshot.ContainsKey(member.UniqueId))
                    || route.SelectionMarkSnapshot.Values.Any(value => value is null)))
                throw new InvalidDataException("Ugyldig merkestrengsnapshot for RegisterAndColor.");
            if (route.SelectionSequenceSnapshot.Count > 0
                && (route.SelectionMarkSnapshot.Count == 0
                    || route.SelectionSequenceSnapshot.Count != route.Members.Count
                    || route.Members.Any(member => !route.SelectionSequenceSnapshot.ContainsKey(member.UniqueId))
                    || route.SelectionSequenceSnapshot.Values.Any(value => value is null)))
                throw new InvalidDataException("Ugyldig sekvenssnapshot for RegisterAndColor.");
            bool hasRoomNameSnapshot = route.SelectionRoomNameSnapshot.Count > 0;
            bool hasRoomFunctionNoSnapshot = route.SelectionRoomFunctionNoSnapshot.Count > 0;
            if (hasRoomNameSnapshot != hasRoomFunctionNoSnapshot
                || hasRoomNameSnapshot && (route.SelectionMarkSnapshot.Count == 0
                    || route.SelectionRoomNameSnapshot.Count != route.Members.Count
                    || route.SelectionRoomFunctionNoSnapshot.Count != route.Members.Count
                    || route.Members.Any(member =>
                        !route.SelectionRoomNameSnapshot.ContainsKey(member.UniqueId)
                        || !route.SelectionRoomFunctionNoSnapshot.ContainsKey(member.UniqueId))
                    || route.SelectionRoomNameSnapshot.Values.Any(value => value is null)
                    || route.SelectionRoomFunctionNoSnapshot.Values.Any(value => value is null)))
                throw new InvalidDataException("Ugyldig rominformasjonssnapshot for RegisterAndColor.");
            if (route.SelectionOriginalRoutes.Count > 0 || route.SelectionRemainingRoutes.Count > 0)
            {
                if (route.SelectionReason != RegisterSelectionReplacementReason
                    || route.SelectionOriginalRoutes.Count == 0)
                    throw new InvalidDataException("Ugyldig historikk for ny markering.");
                var originals = route.SelectionOriginalRoutes.ToArray();
                var remaining = route.SelectionRemainingRoutes.ToArray();
                Validate(new DrofusRouteQueue { Routes = originals.ToList() });
                Validate(new DrofusRouteQueue { Routes = remaining.ToList() });
                var selectedIds = route.Members.Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
                var remainingIds = remaining.SelectMany(old => old.Members).Select(member => member.UniqueId)
                    .ToHashSet(StringComparer.Ordinal);
                var originalIds = originals.SelectMany(old => old.Members).Select(member => member.UniqueId)
                    .ToHashSet(StringComparer.Ordinal);
                if (remainingIds.Overlaps(selectedIds)
                    || !remainingIds.SetEquals(originalIds.Where(id => !selectedIds.Contains(id)))
                    || originals.Any(old => !old.Members.Any(member => selectedIds.Contains(member.UniqueId)))
                    || remaining.Any(rest => rest.Status != "Blocked"
                        || rest.SelectionReason != RegisterSelectionRemainingReason
                        || !originals.Any(old => old.Route == rest.Route)))
                    throw new InvalidDataException("Restgruppene samsvarer ikke med opprinnelig medlemskap.");
            }
            foreach (var member in route.Members)
                if (string.IsNullOrWhiteSpace(member.UniqueId) || !uids.Add(member.UniqueId)
                    || member.ElementId <= 0 || !ids.Add(member.ElementId) || member.OccurrenceId < 0
                    || string.IsNullOrEmpty(member.State) || !double.IsFinite(member.WidthMm) || member.WidthMm <= 0
                    || !double.IsFinite(member.HeightMm) || member.HeightMm <= 0
                    || !double.IsFinite(member.LengthFeet)
                    || (member.IsFitting ? member.LengthFeet != 0 : member.LengthFeet <= 0))
                    throw new InvalidDataException("Ugyldig eller overlappende segment.");
        }
    }

    public static DrofusQueuedRoute RestoreSelectionRoute(DrofusQueuedRoute snapshot)
    {
        var route = JsonSerializer.Deserialize<DrofusQueuedRoute>(JsonSerializer.Serialize(snapshot))
            ?? throw new InvalidDataException("Tomt snapshot av tidligere markering.");
        Validate(new DrofusRouteQueue { Routes = new() { route } });
        return route;
    }

    public static string GetRegisterAndColorMark(DrofusQueuedRoute selection, IReadOnlyDictionary<int, string> confirmedMarks)
    {
        var sources = selection.Members.Where(member => !member.IsFitting && member.OccurrenceId > 0).ToArray();
        if (sources.Length != 1 || sources[0].UniqueId != selection.RepresentativeUniqueId)
            throw new InvalidDataException("RegisterAndColor krever én entydig rett occurrence-representant i markeringen.");
        var source = sources[0];
        if (!confirmedMarks.TryGetValue(source.OccurrenceId, out string? mark) || !Valid(mark)
            || !StringComparer.Ordinal.Equals(source.Mark, mark))
            throw new InvalidDataException("Representantens merkestreng samsvarer ikke med dRofus-fasiten.");
        foreach (var member in selection.Members.Where(member => member.OccurrenceId > 0
                     && member.UniqueId != source.UniqueId))
            if (member.OccurrenceId == source.OccurrenceId
                || !confirmedMarks.TryGetValue(member.OccurrenceId, out string? memberMark)
                || !StringComparer.Ordinal.Equals(memberMark, mark))
                throw new InvalidDataException("Et valgt element har egen occurrence-ID med motstridende eller manglende fasit.");
        return mark;
    }

    public static bool TryGetAppliedRouteFasitMark(DrofusQueuedRoute route,
        IReadOnlyDictionary<int, string> confirmedMarks, out string mark, out string reason)
    {
        mark = "";
        if (route.Status != "Applied")
        {
            reason = "Gruppen er ikke Applied.";
            return false;
        }

        var sources = route.Members.Where(member => member.OccurrenceId > 0).ToArray();
        DrofusQueuedMember? representative = route.Members.SingleOrDefault(
            member => member.UniqueId == route.RepresentativeUniqueId);
        if (representative is null || representative.IsFitting || representative.OccurrenceId <= 0
            || sources.Count(source => source.UniqueId == representative.UniqueId) != 1
            || sources.Select(source => source.OccurrenceId).Distinct().Count() != sources.Length)
        {
            reason = "Krever en positiv occurrence-ID på den rette kørepresentanten og unike forekomst-ID-er.";
            return false;
        }

        if (!confirmedMarks.TryGetValue(representative.OccurrenceId, out string? confirmedMark)
            || !Valid(confirmedMark))
        {
            reason = "Representantens occurrence-ID mangler en gyldig fasitmerkestreng.";
            return false;
        }

        foreach (DrofusQueuedMember source in sources)
        {
            if (source.UniqueId == representative.UniqueId) continue;
            if (!confirmedMarks.TryGetValue(source.OccurrenceId, out string? memberMark)
                || !StringComparer.Ordinal.Equals(memberMark, confirmedMark))
            {
                reason = "En annen forekomst i gruppen mangler fasit eller har en motstridende fasitmerkestreng.";
                return false;
            }
        }

        mark = confirmedMark;
        reason = "";
        return true;
    }

    public static Dictionary<string, int[]> IndexConfirmedOccurrencesByMark(
        IReadOnlyDictionary<int, string> confirmedMarks) =>
        confirmedMarks.Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
            .GroupBy(entry => entry.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Key)
                .OrderBy(id => id).ToArray(), StringComparer.Ordinal);

    public static FasitOccurrenceResolution PlanFasitOccurrenceSync(int currentOccurrenceId, string currentMark,
        IReadOnlyDictionary<int, string> confirmedByOccurrence, IReadOnlyDictionary<string, int[]> confirmedByMark,
        IReadOnlyDictionary<int, int> modelOccurrenceCounts, IReadOnlyDictionary<string, int> modelMarkCounts)
    {
        if (currentOccurrenceId > 0 && confirmedByOccurrence.TryGetValue(currentOccurrenceId, out string? expectedMark))
        {
            int matches = modelOccurrenceCounts.TryGetValue(currentOccurrenceId, out int count) ? count : 0;
            if (matches != 1)
                return new FasitOccurrenceResolution(currentOccurrenceId, expectedMark, false, false,
                    "Fasit-occurrence-ID " + currentOccurrenceId + " forekommer " + matches
                    + " ganger i K5B-modellen; entydig treff kreves.");
            return new FasitOccurrenceResolution(currentOccurrenceId, expectedMark, false,
                !StringComparer.Ordinal.Equals(currentMark, expectedMark), null);
        }

        if (!confirmedByMark.TryGetValue(currentMark, out int[]? candidateIds) || candidateIds.Length == 0)
            return new FasitOccurrenceResolution(0, "", false, false,
                "Modellens occurrence-ID mangler i fasiten, og gjeldende merkestreng har ingen eksakt fasitrad.");
        if (candidateIds.Length != 1)
            return new FasitOccurrenceResolution(0, "", false, false,
                "Gjeldende merkestreng peker på flere occurrence-ID-er i fasiten.");
        int markMatches = modelMarkCounts.TryGetValue(currentMark, out int markCount) ? markCount : 0;
        if (markMatches != 1)
            return new FasitOccurrenceResolution(0, "", false, false,
                "Gjeldende merkestreng finnes på " + markMatches + " K5B-elementer; entydig modelltreff kreves.");

        int candidateId = candidateIds[0];
        int idMatches = modelOccurrenceCounts.TryGetValue(candidateId, out int candidateCount) ? candidateCount : 0;
        if (idMatches != 0)
            return new FasitOccurrenceResolution(0, "", false, false,
                "Fasitens occurrence-ID " + candidateId + " er allerede brukt på "
                + idMatches + " K5B-elementer.");

        return new FasitOccurrenceResolution(candidateId, confirmedByOccurrence[candidateId],
            currentOccurrenceId != candidateId,
            !StringComparer.Ordinal.Equals(currentMark, confirmedByOccurrence[candidateId]), null);
    }

    public static string GetRegisterAndColorSequence(string mark)
    {
        int separator = mark.LastIndexOf('-');
        if (!Valid(mark) || separator <= 0 || separator == mark.Length - 1)
            throw new InvalidDataException("Merkestrengen mangler en entydig numerisk siste del.");
        string suffix = mark[(separator + 1)..];
        if (!suffix.All(value => value is >= '0' and <= '9'))
            throw new InvalidDataException("Merkestrengens siste del må være numerisk for FOB_Sekvensnummer.");
        string sequence = suffix.TrimStart('0');
        return sequence.Length == 0 ? "0" : sequence;
    }

    public static bool StateMatchesExceptParameter(string before, string after, long elementId, long parameterId)
        => StateMatchesExceptParameters(before, after, elementId, parameterId);

    public static bool StateMatchesExceptParameters(string before, string after, long elementId, params long[] parameterIds)
    {
        string[] prefixes = parameterIds.Select(parameterId => elementId.ToString(CultureInfo.InvariantCulture) + "|"
            + parameterId.ToString(CultureInfo.InvariantCulture) + "=").ToArray();
        string[] beforeValues = Encoding.UTF8.GetString(Convert.FromBase64String(before)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        string[] afterValues = Encoding.UTF8.GetString(Convert.FromBase64String(after)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        return beforeValues.SequenceEqual(afterValues, StringComparer.Ordinal);
    }

    public static bool ValidRoomText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() != "--";

    public static IReadOnlyList<DrofusRoomFasitSource> FindRoomFasitSourcesByMark(
        string mark, string deliveryPackage, long targetElementId, IReadOnlySet<string> confirmedMarks,
        IReadOnlyList<DrofusRoomFasitSource> candidates)
    {
        if (!IsFasitConfirmedMark(mark, confirmedMarks))
            throw new InvalidDataException("Live merkestreng er ikke bekreftet i STA FBU-fasiten: " + mark);
        if (!Valid(deliveryPackage))
            throw new InvalidDataException("Leveransepakken er manglende eller ugyldig for fasitoppslaget.");

        DrofusRoomFasitSource[] sources = candidates.Where(source =>
            source.ElementId != targetElementId
            && StringComparer.Ordinal.Equals(source.Mark, mark)
            && StringComparer.Ordinal.Equals(source.DeliveryPackage, deliveryPackage)
            && ValidRoomText(source.RoomName)
            && ValidRoomText(source.RoomNumber)).ToArray();
        if (sources.Length == 0)
            throw new InvalidDataException("Ingen annen K5B-instans i samme leveransepakke har gyldig rompar "
                + "for det fasitbekreftede merket " + mark + ".");

        var roomPairs = sources.Select(source => (source.RoomName, source.RoomNumber)).Distinct().ToArray();
        if (roomPairs.Length != 1)
            throw new InvalidDataException("Fasitmerket " + mark + " har motstridende rompar i samme pakke: "
                + string.Join(", ", sources.Select(source => source.ElementId + "="
                    + source.RoomName + "/" + source.RoomNumber)) + ".");
        return sources;
    }

    public static bool CanUseRoomInformationRepresentative(DrofusQueuedRoute route)
    {
        if (route.Status == "Applied") return true;
        const string prefix = "Merkestrengavstemming blokkert: ";
        const string suffix = ": mangler gyldig FOB_Merkestreng.";
        if (route.Status != "Blocked" || !route.Detail.StartsWith(prefix, StringComparison.Ordinal)
            || !route.Detail.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        string elementId = route.Detail[prefix.Length..^suffix.Length];
        return long.TryParse(elementId, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            && route.Members.Any(member => member.ElementId == id);
    }

    public static (string RoomName, string RoomNumber) PlanRoomTextFill(
        string roomName, string roomNumber, IReadOnlyList<(string RoomName, string RoomNumber)> sources)
    {
        bool validName = ValidRoomText(roomName), validNumber = ValidRoomText(roomNumber);
        if (validName && validNumber) return (roomName, roomNumber);
        if (sources.Count == 0)
            throw new InvalidDataException("Ingen dokumentert romkilde.");
        if (sources.Any(source => !ValidRoomText(source.RoomName) || !ValidRoomText(source.RoomNumber)))
            throw new InvalidDataException("En tilkoblet/registrert romkilde mangler gyldig romtekst.");
        var distinct = sources.Distinct().ToArray();
        if (distinct.Length != 1)
            throw new InvalidDataException("Romkildene har motstridende romnavn eller romnummer.");
        var source = distinct[0];
        if (validName && roomName != source.RoomName || validNumber && roomNumber != source.RoomNumber)
            throw new InvalidDataException("Eksisterende gyldig romverdi er ulik kilden; ufullstendig rompar bevares.");
        return (validName ? roomName : source.RoomName, validNumber ? roomNumber : source.RoomNumber);
    }

    public static (string RoomName, string RoomNumber) PlanRegisterAndColorRoomText(
        string roomName, string roomNumber, (string RoomName, string RoomNumber) occurrenceSource,
        bool targetHasPositiveOccurrenceId)
    {
        if (!ValidRoomText(occurrenceSource.RoomName) || !ValidRoomText(occurrenceSource.RoomNumber))
            throw new InvalidDataException("Occurrence-representanten mangler gyldig romnavn eller romnummer.");
        if (!targetHasPositiveOccurrenceId)
            return occurrenceSource;
        if (ValidRoomText(roomName) && !StringComparer.Ordinal.Equals(roomName, occurrenceSource.RoomName)
            || ValidRoomText(roomNumber) && !StringComparer.Ordinal.Equals(roomNumber, occurrenceSource.RoomNumber))
            throw new InvalidDataException("Eksisterende romtekst er i konflikt med occurrence-representanten.");
        return PlanRoomTextFill(roomName, roomNumber, new[] { occurrenceSource });
    }

    public static void ReplaceSelectionMembership(DrofusRouteQueue queue, DrofusQueuedRoute selection)
    {
        Validate(queue);
        var selectedIds = selection.Members.Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        var originals = queue.Routes.Where(route => route.Members.Any(member => selectedIds.Contains(member.UniqueId)))
            .ToArray();
        var remaining = new List<DrofusQueuedRoute>();
        foreach (var original in originals)
        {
            var members = original.Members.Where(member => !selectedIds.Contains(member.UniqueId)).ToList();
            if (members.Count == 0) continue;
            var representative = members.FirstOrDefault(member => member.UniqueId == original.RepresentativeUniqueId)
                ?? members.OrderBy(member => member.IsFitting).ThenByDescending(member => member.LengthFeet)
                    .ThenBy(member => member.ElementId).First();
            remaining.Add(new DrofusQueuedRoute {
                Route = original.Route, Members = members, RepresentativeUniqueId = representative.UniqueId,
                RegisteredAt = original.RegisteredAt, LastUpdatedAt = selection.RegisteredAt,
                Status = "Blocked", SelectionReason = RegisterSelectionRemainingReason,
                Detail = "Restgruppe etter ny markering; tidligere synlighet er bevart. Registrer restgruppen på nytt før skjuling."
            });
        }
        selection.SelectionReason = RegisterSelectionReplacementReason;
        selection.SelectionOriginalRoutes = originals.Select(RestoreSelectionRoute).ToList();
        selection.SelectionRemainingRoutes = remaining.Select(RestoreSelectionRoute).ToList();
        var replacement = queue.Routes.Except(originals).Concat(remaining).ToList();
        string baseId = selection.Route;
        int suffix = 1;
        while (replacement.Any(route => route.Route == selection.Route))
            selection.Route = baseId + "-selection-" + suffix++;
        replacement.Add(selection);
        Validate(new DrofusRouteQueue { Routes = replacement });
        queue.Routes = replacement;
    }

    public static IReadOnlyList<DrofusQueuedRoute> CheckSelectionUndo(DrofusRouteQueue queue,
        IReadOnlyList<DrofusQueuedRoute> selections)
    {
        var selectionIds = selections.Select(route => route.Route).ToHashSet(StringComparer.Ordinal);
        var originals = selections.SelectMany(route => route.SelectionOriginalRoutes)
            .Select(RestoreSelectionRoute).ToArray();
        foreach (var snapshot in selections.SelectMany(route => route.SelectionRemainingRoutes))
        {
            var expected = RestoreSelectionRoute(snapshot);
            var current = queue.Routes.SingleOrDefault(route => route.Route == expected.Route);
            if (current is null || JsonSerializer.Serialize(current) != JsonSerializer.Serialize(snapshot)
                || selectionIds.Contains(expected.Route))
                throw new InvalidDataException("Restgruppen er endret siden registrering; angre nyere markeringer først.");
        }
        var removeIds = selections.SelectMany(route => route.SelectionRemainingRoutes)
            .Select(RestoreSelectionRoute).Select(route => route.Route).Concat(selectionIds).ToHashSet(StringComparer.Ordinal);
        Validate(new DrofusRouteQueue {
            Routes = queue.Routes.Where(route => !removeIds.Contains(route.Route)).Concat(originals).ToList()
        });
        return originals;
    }

    public static bool CanSupersedeBlockedRoute(DrofusQueuedRoute route, IReadOnlySet<string> selectedUniqueIds)
    {
        bool obsoleteCrossPackageBlock = route.Detail.StartsWith(
                "Merkestrengen finnes i flere leveransepakker", StringComparison.Ordinal)
            || route.Detail.StartsWith("Merkestrengen finnes i flere tidligere køgrupper", StringComparison.Ordinal);
        return route.Status == "Blocked" && !route.TransferredOccurrenceId.HasValue
            && route.OccurrenceTransferSourceUniqueId is null && route.SupersededRouteSnapshots.Count == 0
            && obsoleteCrossPackageBlock && route.Members.Count > 0
            && route.Members.All(member => selectedUniqueIds.Contains(member.UniqueId));
    }

    public static DrofusQueuedRoute? FindRegisterBlockedReplacementTarget(
        DrofusRouteQueue queue, IReadOnlySet<string> selectedUniqueIds)
    {
        DrofusQueuedRoute[] matches = queue.Routes
            .Where(route => route.Members.Any(member => selectedUniqueIds.Contains(member.UniqueId))
                && CanReregisterStaleDimensionsBlockedRoute(route, selectedUniqueIds))
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static bool CanReregisterStaleDimensionsBlockedRoute(
        DrofusQueuedRoute route, IReadOnlySet<string> selectedUniqueIds)
    {
        if (route.Status != "Blocked" || route.TransferredOccurrenceId.HasValue
            || route.OccurrenceTransferSourceUniqueId is not null
            || route.OccurrenceTransferTargetUniqueId is not null
            || route.OccurrenceIdSnapshot.Count != 0
            || route.SupersededRouteSnapshots.Count != 0
            || route.TransferVisibilitySnapshot.Count != 0
            || string.IsNullOrEmpty(route.Detail)
            || route.Members.Count < 2
            || !route.Members.Select(member => member.UniqueId)
                .ToHashSet(StringComparer.Ordinal).SetEquals(selectedUniqueIds))
            return false;

        const string prefix = "Merkestrengavstemming blokkert: ";
        const string staleDimensionsIssue = "type eller dimensjoner er endret siden køregistreringen.";
        if (!route.Detail.StartsWith(prefix, StringComparison.Ordinal)) return false;

        string[] issues = route.Detail[prefix.Length..].Split("; ", StringSplitOptions.RemoveEmptyEntries);
        if (issues.Length == 0) return false;
        var changedElementIds = new HashSet<long>();
        foreach (string issue in issues)
        {
            int separator = issue.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0
                || !long.TryParse(issue.AsSpan(0, separator), NumberStyles.None,
                    CultureInfo.InvariantCulture, out long elementId)
                || issue[(separator + 2)..] != staleDimensionsIssue
                || !route.Members.Any(member => member.ElementId == elementId)
                || !changedElementIds.Add(elementId))
                return false;
        }

        return true;
    }

    public static bool CanReapplyBlockedRoute(DrofusQueuedRoute route) =>
        route.Status == "Blocked" && !route.TransferredOccurrenceId.HasValue
        && route.OccurrenceTransferSourceUniqueId is null && route.OccurrenceTransferTargetUniqueId is null
        && route.OccurrenceIdSnapshot.Count == 0 && route.SupersededRouteSnapshots.Count == 0
        && route.TransferVisibilitySnapshot.Count == 0 && route.Members.Count >= 2;

    // Returnerer null når ferske medlemsverdier tillater at en navngitt Blocked-gruppe registreres på nytt.
    public static string? ReapplyBlockedRouteIssue(IReadOnlyList<DrofusQueuedMember> members)
    {
        if (members.Count < 2) return "Gruppen har færre enn to segmenter.";
        DrofusQueuedMember? missingPackage = members.FirstOrDefault(member => string.IsNullOrWhiteSpace(member.DeliveryPackage));
        if (missingPackage is not null) return missingPackage.ElementId + ": mangler FOB_Leveransepakke.";
        if (!Valid(members[0].Mark) || members.Any(member => member.Mark != members[0].Mark))
            return "Alle segmenter må ha samme gyldige FOB_Merkestreng.";
        if (members.Count(member => member.OccurrenceId > 0) != 1)
            return "Gruppen må ha nøyaktig ett segment med positiv occurrence-ID.";
        if (!CanRegisterAsOneRoute(members)) return "Gruppen har inkompatibel familie eller dimensjoner.";
        return null;
    }

    public static bool CanUseBlockedNoOccurrenceRouteAsTransferTarget(DrofusQueuedRoute route,
        IReadOnlySet<string> selectedUniqueIds)
    {
        return route.Status == "Blocked"
            && route.Detail == "Ingen medlem har positiv occurrence-ID; alle gruppemedlemmer skjules i aktivt view."
            && !route.TransferredOccurrenceId.HasValue
            && route.OccurrenceTransferSourceUniqueId is null
            && route.OccurrenceTransferTargetUniqueId is null
            && route.OccurrenceIdSnapshot.Count == 0
            && route.SupersededRouteSnapshots.Count == 0
            && route.TransferVisibilitySnapshot.Count == 0
            && route.Members.Count > 0
            && route.Members.All(member => member.OccurrenceId == 0
                && selectedUniqueIds.Contains(member.UniqueId));
    }

    public static bool CanTransferFromBlockedMarkRoute(DrofusQueuedRoute route,
        IReadOnlySet<string> selectedUniqueIds)
    {
        if (route.Status != "Blocked" || route.TransferredOccurrenceId.HasValue
            || route.OccurrenceTransferSourceUniqueId is not null || route.SupersededRouteSnapshots.Count != 0
            || !selectedUniqueIds.Contains(route.RepresentativeUniqueId))
            return false;
        DrofusQueuedMember source = route.Members.Single(member => member.UniqueId == route.RepresentativeUniqueId);
        string expectedDetail = "Merkestrengavstemming blokkert: " + source.ElementId
            + ": mangler gyldig FOB_Merkestreng.";
        return route.Detail == expectedDetail && route.Members.Count(member => member.OccurrenceId > 0) <= 1
            && route.Members.Where(member => member.UniqueId != source.UniqueId)
                .All(member => member.OccurrenceId == 0);
    }

    public static bool CanUseAppliedRouteAsTransferTarget(DrofusQueuedRoute route,
        IReadOnlySet<string> selectedUniqueIds)
    {
        DrofusQueuedMember[] selectedMembers = route.Members.Where(member =>
            selectedUniqueIds.Contains(member.UniqueId)).ToArray();
        return route.Status == "Applied" && !route.TransferredOccurrenceId.HasValue
            && route.OccurrenceTransferSourceUniqueId is null && route.SupersededRouteSnapshots.Count == 0
            && selectedMembers.Length == 1 && selectedMembers[0].UniqueId == route.RepresentativeUniqueId
            && route.Members.All(member => member.OccurrenceId == 0);
    }

    public static bool CanMergeAppliedSingletonRoutes(IReadOnlyList<DrofusQueuedRoute> routes,
        IReadOnlySet<string> selectedUniqueIds)
    {
        if (routes.Count < 2) return false;
        DrofusQueuedMember[] members = routes.SelectMany(route => route.Members).ToArray();
        return routes.All(route => route.Status == "Applied" && route.Members.Count == 1
                && route.Members[0].UniqueId == route.RepresentativeUniqueId
                && !route.TransferredOccurrenceId.HasValue && route.OccurrenceTransferSourceUniqueId is null
                && route.OccurrenceTransferTargetUniqueId is null && route.OccurrenceIdSnapshot.Count == 0
                && route.SupersededRouteSnapshots.Count == 0 && route.TransferVisibilitySnapshot.Count == 0
                && selectedUniqueIds.Contains(route.RepresentativeUniqueId))
            && members.Count(member => member.OccurrenceId > 0) == 1;
    }

    public static (DrofusQueuedMember Target, DrofusQueuedMember ExtraSource) SelectOccurrenceMergeMembers(
        IReadOnlyList<DrofusQueuedMember> members)
    {
        DrofusQueuedMember[] completeTargets = members.Where(HasCompleteOccurrenceData).ToArray();
        if (completeTargets.Length != 1)
            throw new InvalidDataException("Sammenslåing krever nøyaktig ett valgt medlem med komplett merke-, rom- og occurrence-data.");
        DrofusQueuedMember target = completeTargets[0];
        DrofusQueuedMember[] extraSources = members.Where(member =>
            member.OccurrenceId > 0 && member.UniqueId != target.UniqueId).ToArray();
        if (extraSources.Length != 1)
            throw new InvalidDataException("Sammenslåing krever nøyaktig én ekstra positiv occurrence-ID utenfor den komplette mottakeren.");
        return (target, extraSources[0]);
    }

    public static string SnapshotSupersededRoute(DrofusQueuedRoute route)
    {
        ValidateSupersededRoute(route);
        return JsonSerializer.Serialize(route);
    }

    public static DrofusQueuedRoute RestoreSupersededRoute(string snapshot)
    {
        DrofusQueuedRoute route = JsonSerializer.Deserialize<DrofusQueuedRoute>(snapshot)
            ?? throw new InvalidDataException("Tomme erstattede kødata i occurrence-ruten.");
        ValidateSupersededRoute(route);
        return route;
    }

    private static void ValidateSupersededRouteSnapshot(string snapshot)
    {
        _ = RestoreSupersededRoute(snapshot);
    }

    private static void ValidateSupersededRoute(DrofusQueuedRoute route)
    {
        if (route.Status is not ("Blocked" or "Applied") || route.TransferredOccurrenceId.HasValue
            || route.OccurrenceTransferSourceUniqueId is not null || route.OccurrenceTransferTargetUniqueId is not null
            || route.OccurrenceIdSnapshot is null || route.OccurrenceIdSnapshot.Count != 0
            || route.SupersededRouteSnapshots is null || route.SupersededRouteSnapshots.Count != 0
            || route.TransferVisibilitySnapshot is null || route.TransferVisibilitySnapshot.Count != 0
            || string.IsNullOrWhiteSpace(route.Route) || route.Members is null || route.Members.Count == 0
            || route.Members.Count(member => member.UniqueId == route.RepresentativeUniqueId) != 1
            || route.Members.Select(member => member.UniqueId).Distinct(StringComparer.Ordinal).Count() != route.Members.Count)
            throw new InvalidDataException("Ugyldig snapshot av erstattet Blocked-køgruppe.");
    }

    public static bool CanRegisterAsOneRoute(IReadOnlyList<DrofusQueuedMember> members)
    {
        if (members.Count < 2) return false;
        DrofusQueuedMember? first = members.FirstOrDefault(member => !member.IsFitting);
        if (first is null) return false;
        return members.All(member => (member.IsFitting || member.FamilyName == first.FamilyName)
            && (Math.Abs(member.HeightMm - first.HeightMm) <= 0.01
                || IsWallDuct(member) && IsWallDuct(first)
                    && Math.Abs(member.HeightMm - first.WidthMm) <= 0.01
                    && Math.Abs(member.WidthMm - first.HeightMm) <= 0.01));
    }

    private static bool IsWallDuct(DrofusQueuedMember member) =>
        member.TypeName.Contains("Veggkanal", StringComparison.OrdinalIgnoreCase);

    public static bool CanAppendToRoute(DrofusQueuedRoute route, IReadOnlyList<DrofusQueuedMember> additions)
    {
        if (route.Status != "Applied" || additions.Count == 0) return false;
        var all = route.Members.Concat(additions).ToArray();
        return all.Select(member => member.UniqueId).Distinct(StringComparer.Ordinal).Count() == all.Length
            && all.All(member => !string.IsNullOrWhiteSpace(member.DeliveryPackage))
            && all.Select(member => member.Mark).Distinct(StringComparer.Ordinal).Count() == 1
            && Valid(all[0].Mark)
            && CanRegisterAsOneRoute(all);
    }

    public static bool CanTransferOccurrenceToRoute(DrofusQueuedRoute route,
        IReadOnlyList<DrofusQueuedMember> additions)
    {
        if (route.Status != "Applied" || additions.Count == 0) return false;
        var all = route.Members.Concat(additions).ToArray();
        return all.Select(member => member.UniqueId).Distinct(StringComparer.Ordinal).Count() == all.Length
            && all.All(member => !string.IsNullOrWhiteSpace(member.DeliveryPackage))
            && CanRegisterAsOneRoute(all);
    }

    public static DrofusQueuedRoute? FindRegisterAppendTarget(DrofusRouteQueue queue, IEnumerable<string> selectedUniqueIds)
    {
        var selected = selectedUniqueIds.ToHashSet(StringComparer.Ordinal);
        var matches = queue.Routes.SelectMany(route => route.Members.Select(member => (Route: route, Member: member)))
            .Where(item => selected.Contains(item.Member.UniqueId)).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || matches[0].Member.UniqueId != matches[0].Route.RepresentativeUniqueId)
            throw new InvalidDataException("RegisterSelection overlapper eksisterende medlemskap; ta med kun én eksisterende representant som append-anker.");
        if (matches[0].Route.Status != "Applied")
            throw new InvalidDataException("RegisterSelection kan bare append-e til en ferdig Applied-gruppe.");
        return matches[0].Route;
    }

    public static IReadOnlyList<DrofusQueuedRoute> FindRegisterMergeTargets(
        DrofusRouteQueue queue, IEnumerable<string> selectedUniqueIds)
    {
        var selected = selectedUniqueIds.ToHashSet(StringComparer.Ordinal);
        var matches = queue.Routes.Where(route => route.Members.Any(member => selected.Contains(member.UniqueId))).ToArray();
        if (matches.Length < 2) return Array.Empty<DrofusQueuedRoute>();
        if (matches.Any(route => route.Status != "Applied" || route.TransferredOccurrenceId.HasValue
                || route.OccurrenceTransferSourceUniqueId is not null || route.SupersededRouteSnapshots.Count != 0
                || route.Members.Count != 1 || route.Members.Any(member => !selected.Contains(member.UniqueId))))
            throw new InvalidDataException("RegisterSelection kan bare slå sammen hele, Applied-køgrupper med ett medlem hver og uten tidligere transfer.");
        if (matches.SelectMany(route => route.Members).Count(member => member.OccurrenceId > 0) > 1)
            throw new InvalidDataException("RegisterSelection kan ikke slå sammen flere positive occurrence-ID-er.");
        return matches;
    }

    public static IReadOnlyList<DrofusQueuedRoute> SelectAppliedRoutes(
        DrofusRouteQueue queue, IReadOnlyCollection<string> routeIds)
    {
        Validate(queue);
        if (routeIds is null || routeIds.Count == 0) throw new InvalidDataException("Angi minst én RouteId.");
        var requested = routeIds.ToHashSet(StringComparer.Ordinal);
        if (requested.Count != routeIds.Count || requested.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("RouteId-listen er tom eller inneholder duplikater.");

        var selected = queue.Routes.Where(route => requested.Contains(route.Route)).ToArray();
        if (selected.Length != requested.Count)
            throw new InvalidDataException("UndoRoutes fant ikke alle de eksplisitt angitte aktive gruppene.");
        if (selected.Any(route => route.Status != "Applied"
            && route.SelectionReason != RegisterSelectionReplacementReason))
            throw new InvalidDataException("UndoRoutes kan bare angre Applied-grupper eller nye markeringsregistreringer.");
        return selected;
    }

    public static IReadOnlyList<long> AppendCandidateElementIds(IEnumerable<long> selectedElementIds, long representativeElementId) =>
        selectedElementIds.Where(elementId => elementId != representativeElementId).Distinct().ToArray();

    public static IReadOnlyList<(string Package, IReadOnlyList<DrofusQueuedMember> Members)> GroupByDeliveryPackage(
        IReadOnlyList<DrofusQueuedMember> members)
    {
        var missingPackage = members.FirstOrDefault(member => string.IsNullOrWhiteSpace(member.DeliveryPackage));
        if (missingPackage is not null)
            throw new InvalidDataException(missingPackage.ElementId + ": mangler FOB_Leveransepakke.");
        var groups = members.GroupBy(member => member.DeliveryPackage, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key, (IReadOnlyList<DrofusQueuedMember>)group.ToArray()))
            .ToArray();
        foreach (var (package, packageMembers) in groups)
        {
            if (packageMembers.Count > 1 && !CanRegisterAsOneRoute(packageMembers))
                throw new InvalidDataException("Leveransepakke " + package + " har ulik familie eller høyde.");
        }
        return groups;
    }

    public static IReadOnlyList<(string Mark, IReadOnlyList<DrofusQueuedMember> Members)> GroupByMark(
        IReadOnlyList<DrofusQueuedMember> members)
    {
        foreach (DrofusQueuedMember member in members)
        {
            if (string.IsNullOrWhiteSpace(member.DeliveryPackage))
                throw new InvalidDataException(member.ElementId + ": mangler FOB_Leveransepakke.");
            if (!Valid(member.Mark))
                throw new InvalidDataException(member.ElementId + ": mangler gyldig FOB_Merkestreng.");
        }

        var groups = members.GroupBy(member => member.Mark, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key,
                (IReadOnlyList<DrofusQueuedMember>)group.ToArray()))
            .ToArray();
        foreach (var group in groups)
            if (group.Item2.Count > 1 && !CanRegisterAsOneRoute(group.Item2))
                throw new InvalidDataException("Merkestreng " + group.Key
                    + " har ulik familie eller høyde.");
        return groups;
    }

    public static IReadOnlyList<DrofusQueuedRoute> SplitAppliedRouteByMark(DrofusQueuedRoute route,
        IReadOnlyList<DrofusQueuedMember> currentMembers, DateTime updatedAt)
    {
        if (route.Status != "Applied" || route.TransferredOccurrenceId.HasValue
            || currentMembers.Count != route.Members.Count
            || !currentMembers.Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal)
                .SetEquals(route.Members.Select(member => member.UniqueId)))
            throw new InvalidDataException("Bare en uendret Applied-gruppe uten occurrence-overføring kan splittes per merkestreng.");

        return GroupByMark(currentMembers).Select(group =>
        {
            bool hasOccurrence = group.Members.Any(member => member.OccurrenceId > 0);
            DrofusQueuedMember representative = hasOccurrence
                ? ChooseVisibleRepresentative(group.Members).Member
                : ChooseLongest(group.Members).Member;
            return new DrofusQueuedRoute {
                Route = "FBU-" + representative.ElementId,
                RepresentativeUniqueId = representative.UniqueId,
                SelectionReason = hasOccurrence
                    ? ChooseVisibleRepresentative(group.Members).Reason
                    : "Ingen positiv occurrence-ID; gruppen kan ikke ha synlig representant.",
                Status = "Applied",
                RegisteredAt = route.RegisteredAt,
                LastUpdatedAt = updatedAt,
                Members = group.Members.ToList(),
                Detail = "Applied-gruppe avstemt per merkestreng."
            };
        }).ToArray();
    }

    public static (DrofusQueuedMember Member, string Reason) Choose(IReadOnlyList<DrofusQueuedMember> members)
    {
        DrofusQueuedMember? completeDataMember = ChooseCompleteDataMember(members);
        if (completeDataMember is not null)
            return (completeDataMember, "Komplett merkestreng, rominfo og occurrence-ID; lengste kandidat");
        if (members.Count < 2) throw new InvalidDataException("Marker minst to kabelbrosegmenter.");
        DrofusQueuedMember[] occurrenceMembers = members.Where(member => !member.IsFitting && member.OccurrenceId > 0).ToArray();
        if (occurrenceMembers.Length == 0)
            throw new InvalidDataException("Ingen valgte kabelbrosegmenter har positiv occurrence-ID.");
        return occurrenceMembers.Length == 1
            ? (occurrenceMembers[0], "Entydig representant med positiv occurrence-ID")
            : (ChooseLongest(occurrenceMembers).Member, "Lengste segment med positiv occurrence-ID; laveste ElementId ved lik lengde");
    }

    public static (DrofusQueuedMember Member, string Reason) ChooseVisibleRepresentative(
        IReadOnlyList<DrofusQueuedMember> members)
    {
        if (members.Count == 0) throw new InvalidDataException("Utvalget mangler kabelbrosegmenter.");
        DrofusQueuedMember? completeDataMember = ChooseCompleteDataMember(members);
        if (completeDataMember is not null)
            return (completeDataMember, "Komplett merkestreng, rominfo og occurrence-ID; lengste kandidat");
        return ChooseOccurrenceRepresentative(members);
    }

    private static DrofusQueuedMember? ChooseCompleteDataMember(IReadOnlyList<DrofusQueuedMember> members) =>
        members.Where(member => !member.IsFitting && HasCompleteOccurrenceData(member))
            .OrderByDescending(member => member.LengthFeet)
            .ThenBy(member => member.ElementId)
            .FirstOrDefault();

    private static (DrofusQueuedMember Member, string Reason) ChooseOccurrenceRepresentative(
        IReadOnlyList<DrofusQueuedMember> members)
    {
        DrofusQueuedMember[] occurrenceMembers = members.Where(member => !member.IsFitting && member.OccurrenceId > 0).ToArray();
        if (occurrenceMembers.Length == 0)
            throw new InvalidDataException("Ingen kabelbrosegmenter har positiv occurrence-ID.");
        return occurrenceMembers.Length == 1
            ? (occurrenceMembers[0], "Entydig representant med positiv occurrence-ID")
            : (ChooseLongest(occurrenceMembers).Member,
                "Lengste segment med positiv occurrence-ID; laveste ElementId ved lik lengde");
    }

    public static bool HasCompleteOccurrenceData(DrofusQueuedMember member) =>
        member.OccurrenceId > 0 && Valid(member.Mark) && member.RoomId > 0
        && Valid(member.RoomNumber) && Valid(member.RoomName);

    public static bool HasCompleteMarkAndRoomData(DrofusQueuedMember member) =>
        Valid(member.Mark) && member.RoomId > 0 && Valid(member.RoomNumber) && Valid(member.RoomName);

    public static (DrofusQueuedMember Member, string Reason) ChooseLongest(IReadOnlyList<DrofusQueuedMember> members)
    {
        var segments = members.Where(member => !member.IsFitting).ToArray();
        if (segments.Length == 0) throw new InvalidDataException("Utvalget mangler rette kabelbrosegmenter.");
        return (segments.OrderByDescending(member => member.LengthFeet).ThenBy(member => member.ElementId).First(),
            "Lengste segment; laveste ElementId ved lik lengde");
    }

    public static (DrofusQueuedMember Member, string Reason) ChooseRegisterRepresentative(
        IReadOnlyList<DrofusQueuedMember> members, bool preserveUniqueOccurrence)
    {
        DrofusQueuedMember? completeDataMember = ChooseCompleteDataMember(members);
        if (completeDataMember is not null)
            return (completeDataMember, "Komplett merkestreng, rominfo og occurrence-ID; lengste kandidat");
        DrofusQueuedMember[] occurrenceMembers = members.Where(member => !member.IsFitting && member.OccurrenceId > 0).ToArray();
        if (occurrenceMembers.Length == 0)
            throw new InvalidDataException("Ingen valgte kabelbrosegmenter har positiv occurrence-ID.");
        return preserveUniqueOccurrence && occurrenceMembers.Length == 1
            ? (occurrenceMembers[0], "Eksisterende entydig occurrence-representant beholdt")
            : ChooseLongest(occurrenceMembers);
    }

    public static DrofusQueuedMember SelectOccurrenceTransferSource(IReadOnlyList<DrofusQueuedMember> selectedMembers)
    {
        if (selectedMembers.Count < 2)
            throw new InvalidDataException("Marker kort kildeelement og minst ett nytt segment.");
        DrofusQueuedMember[] sources = selectedMembers.Where(member => member.OccurrenceId > 0).ToArray();
        if (sources.Length != 1 || selectedMembers.Any(member => member.UniqueId != sources[0].UniqueId
            && member.OccurrenceId != 0))
            throw new InvalidDataException("Direkte overføring krever nøyaktig én positiv occurrence-ID; øvrige valgte segmenter må ha ID 0.");
        return sources[0];
    }

    public static DrofusQueuedMember SelectOccurrenceTransferTarget(DrofusQueuedMember source,
        IReadOnlyList<DrofusQueuedMember> selectedTargets)
    {
        if (source.OccurrenceId <= 0)
            throw new InvalidDataException("Kildeelementet må ha positiv occurrence-ID.");
        if (selectedTargets.Count == 0 || selectedTargets.Any(target => target.OccurrenceId != 0))
            throw new InvalidDataException("Velg minst ett nytt målsegment uten eksisterende occurrence-ID.");

        DrofusQueuedMember[] completeTargets = selectedTargets.Where(HasCompleteMarkAndRoomData).ToArray();
        DrofusQueuedMember[] candidates = completeTargets.Length > 0 ? completeTargets : selectedTargets.ToArray();
        DrofusQueuedMember target = candidates.OrderByDescending(member => member.LengthFeet)
            .ThenBy(member => member.ElementId).First();
        return target;
    }

    public static DrofusQueuedMember ChooseOccurrenceTransferRepresentative(
        IReadOnlyList<DrofusQueuedMember> members, string sourceUniqueId, string targetUniqueId)
    {
        DrofusQueuedMember? completeTarget = members.Where(member =>
                HasCompleteMarkAndRoomData(member)
                && (member.UniqueId == sourceUniqueId
                    || member.UniqueId == targetUniqueId
                    || member.UniqueId != sourceUniqueId && member.OccurrenceId > 0))
            .OrderByDescending(member => member.LengthFeet)
            .ThenBy(member => member.ElementId)
            .FirstOrDefault();
        return completeTarget ?? ChooseLongest(members).Member;
    }

    public static void Save(string path, DrofusRouteQueue queue, string reportDirectory)
    {
        Validate(queue);
        SaveText(path, JsonSerializer.Serialize(queue, new JsonSerializerOptions { WriteIndented = true }), reportDirectory);
    }

    public static void SaveText(string path, string content, string reportDirectory)
    {
        Directory.CreateDirectory(reportDirectory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                string backup = Path.Combine(reportDirectory, Path.GetFileNameWithoutExtension(path)
                    + " before " + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + Path.GetExtension(path));
                File.Replace(temporary, path, backup);
            }
            else File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static XDocument LoadXml(ZipArchive archive, string entryName)
    {
        ZipArchiveEntry entry = archive.GetEntry(entryName)
            ?? throw new InvalidDataException("Fasitlisten mangler " + entryName + ".");
        using Stream stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static string[] ReadSharedStrings(ZipArchiveEntry entry, XNamespace spreadsheet)
    {
        using Stream stream = entry.Open();
        XDocument document = XDocument.Load(stream);
        return document.Root?.Elements(spreadsheet + "si")
            .Select(item => string.Concat(item.Descendants(spreadsheet + "t").Select(text => text.Value)))
            .ToArray() ?? Array.Empty<string>();
    }

    private static Dictionary<int, string> ReadRow(XElement row, XNamespace spreadsheet, string[] sharedStrings)
    {
        var result = new Dictionary<int, string>();
        foreach (XElement cell in row.Elements(spreadsheet + "c"))
        {
            string? reference = (string?)cell.Attribute("r");
            if (reference is null) continue;
            int column = ColumnIndex(reference);
            if (column < 1) continue;

            string type = (string?)cell.Attribute("t") ?? "";
            string value;
            if (type == "inlineStr")
                value = string.Concat(cell.Descendants(spreadsheet + "t").Select(text => text.Value));
            else
            {
                string raw = cell.Element(spreadsheet + "v")?.Value ?? "";
                if (type == "s")
                {
                    if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int sharedIndex)
                        || sharedIndex < 0 || sharedIndex >= sharedStrings.Length)
                        throw new InvalidDataException("Ugyldig delt tekst i fasitlisten.");
                    value = sharedStrings[sharedIndex];
                }
                else value = raw;
            }
            result[column] = value;
        }
        return result;
    }

    private static int ColumnIndex(string cellReference)
    {
        int column = 0;
        foreach (char character in cellReference)
        {
            if (!char.IsAsciiLetter(character)) break;
            column = checked(column * 26 + char.ToUpperInvariant(character) - 'A' + 1);
        }
        return column;
    }

    private static string ResolveWorkbookTarget(string target)
    {
        string normalized = target.Replace('\\', '/');
        var parts = normalized.StartsWith("/", StringComparison.Ordinal)
            ? new List<string>()
            : normalized.StartsWith("xl/", StringComparison.Ordinal)
                ? new List<string>()
                : new List<string> { "xl" };
        foreach (string part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw new InvalidDataException("Ugyldig regnearkbane i fasitlisten.");
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return string.Join("/", parts);
    }

    public static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value != "--"
        && !value.StartsWith("Error:", StringComparison.OrdinalIgnoreCase);

    public static bool IsFasitConfirmedMark(string mark, IReadOnlySet<string> confirmedMarks) =>
        Valid(mark) && confirmedMarks.Contains(mark);

    public static int ParsePositiveRoomId(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roomId) && roomId > 0
            ? roomId : 0;
}

