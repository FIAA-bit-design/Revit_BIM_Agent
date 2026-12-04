#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace CW.Assistant.Generated;

public sealed class Rule17ResetUnlistedConduitOccurrenceIds
{
    private const string ModelTitle = "U_F_BAS_FBU_RIE_XXX";
    private const string ModelPath = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";
    private const string Enterprise = "K5B";
    private const string MarkParameter = "FOB_Merkestreng";
    private const string OccurrenceParameter = "drofus_occurrence_id";
    private const string WorkbookName = "BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx";
    private const string MarkHeader = "FOB_Merkestreng (Forekomst)";
    private const string OccurrenceHeader = "ID";
    private const string StatusHeader = "dRofus <-> Omega: Kode";
    private const string ExcludedStatusCode = "F6";
    private const string ModelHeaderFragment = "Modelnavn";
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly BuiltInCategory[] CenterLineCategories = Enum.GetNames(typeof(BuiltInCategory))
        .Where(name => name.EndsWith("CenterLine", StringComparison.Ordinal))
        .Select(name => (BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), name))
        .ToArray();
    private static readonly HashSet<long> CenterLineCategoryIds = CenterLineCategories
        .Select(category => Convert.ToInt64(category, CultureInfo.InvariantCulture))
        .ToHashSet();

    private sealed record ConfirmedOccurrences(Dictionary<int, string> Values, int Rows, int DuplicateRows);

    private sealed record Plan(
        Element Target,
        string Mark,
        bool MarkReadable,
        bool PairConfirmed,
        int? BeforeOccurrenceId,
        int? AfterOccurrenceId,
        string Status,
        string Reason);

    private static readonly string[] Headers =
    {
        "Status", "ElementId", "UniqueId", "FOB_Merkestreng",
        "drofus_occurrence_id", "Fasit-merkestreng for ID", "drofus_occurrence_id før",
        "drofus_occurrence_id etter", "Årsak"
    };

    private static readonly string[] SummaryHeaders = { "Kontroll", "Verdi" };

    public static Dictionary<int, string> ReadConfirmedOccurrencePairs(string path, string modelTitle) =>
        new(LoadConfirmedOccurrences(path, modelTitle).Values);

    public string Run(UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || !string.Equals(ui.ActiveUIDocument?.Document.PathName, ModelPath, StringComparison.Ordinal)
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Forekomst-ID-reset støtter bare den bekreftede BAS FBU-modellen.");
        }

        token.ThrowIfCancellationRequested();
        View activeView = ui.ActiveUIDocument?.ActiveView
            ?? throw new InvalidOperationException("Forekomst-ID-reset krever et aktivt Revit-view.");
        if (!string.Equals(activeView.Name, "KS Trekkerør alle K5B", StringComparison.Ordinal)
            || activeView.IsTemplate || activeView.IsTemporaryHideIsolateActive())
        {
            throw new InvalidOperationException(
                "Forekomst-ID-reset støtter bare det aktive, ikke-temporære viewet KS Trekkerør alle K5B.");
        }

        string root = ResolveWorkspaceRoot(workspaceRoot);
        string workbookPath = Path.Combine(root, "config", WorkbookName);
        ConfirmedOccurrences confirmedOccurrences = LoadConfirmedOccurrences(workbookPath, ModelTitle);
        string reportDirectory = Path.Combine(root, "logs", "reports");
        string historyPath = Path.Combine(root, "logs", "history", "Rule17_DrofusOccurrenceIdReset.log");
        Directory.CreateDirectory(reportDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);

        var plans = new List<Plan>();
        int otherEnterpriseCount = 0;
        int unresolvedEnterpriseCount = 0;
        Element[] conduits = new FilteredElementCollector(document, activeView.Id)
            .OfCategory(BuiltInCategory.OST_Conduit)
            .WhereElementIsNotElementType()
            .OrderBy(element => element.Id.Value)
            .ToArray();

        foreach (Element conduit in conduits)
        {
            token.ThrowIfCancellationRequested();
            EnterpriseScope scope = GetEnterpriseScope(conduit);
            if (scope.IsK5B)
            {
                plans.Add(CreatePlan(document, conduit, confirmedOccurrences.Values));
            }
            else if (scope.Unresolved)
            {
                unresolvedEnterpriseCount++;
                plans.Add(new Plan(conduit, string.Empty, false, false, null, null, "BLOCKED_ENTERPRISE", scope.Reason));
            }
            else
            {
                otherEnterpriseCount++;
            }
        }

        Plan[] initialPlans = plans.ToArray();
        Plan[] writes = initialPlans.Where(plan => plan.Status == "RESET_ELIGIBLE").ToArray();
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string reportPath = Path.Combine(reportDirectory, "Regel 17 aktivt view forekomst-ID " + timestamp + ".xlsx");
        string planPath = Path.Combine(reportDirectory, "Regel 17 aktivt view forekomst-ID skriveplan " + timestamp + ".tsv");
        if (File.Exists(reportPath) || File.Exists(planPath))
            throw new IOException("Regel 17-rapporten finnes allerede for tidsstempelet " + timestamp + ".");

        File.WriteAllLines(planPath, new[] { string.Join("\t", Headers) }
            .Concat(initialPlans.Select(plan => ToRow(plan, confirmedOccurrences.Values))
                .Select(row => string.Join("\t", row.Select(Clean)))),
            new UTF8Encoding(false));
        WriteReport(reportPath, initialPlans, confirmedOccurrences, workbookPath, activeView.Name, activeView.Id.Value,
            conduits.Length, otherEnterpriseCount, unresolvedEnterpriseCount, apply, preview: true);

        var log = new List<string>
        {
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            "Modell=" + ModelPath,
            "Omfang=OST_Conduit synlig i aktivt view '" + activeView.Name + "' og FOB_Entreprise eksakt K5B; andre entrepriser ignoreres.",
            "Fasit=" + workbookPath + "; ark=Ark; ID-kolonne=" + OccurrenceHeader + "; merkestrengkolonne=" + MarkHeader
                + "; Modelnavn filtreres eksakt til " + ModelTitle + ".",
            "Sammenligning=eksakt ID + StringComparer.Ordinal merkestreng; ingen trimming eller case-normalisering."
                + " Bare fasitens ID/merkestreng-par bevares; alle andre ikke-null-ID-er settes til 0.",
            "Fasitpar=" + confirmedOccurrences.Values.Count.ToString(CultureInfo.InvariantCulture)
                + "; datarader=" + confirmedOccurrences.Rows.ToString(CultureInfo.InvariantCulture),
            "Trekkerør synlig i aktivt view=" + conduits.Length.ToString(CultureInfo.InvariantCulture)
                + "; K5B-mål=" + initialPlans.Count(plan => plan.Status != "BLOCKED_ENTERPRISE").ToString(CultureInfo.InvariantCulture)
                + "; andre entrepriser ignorert=" + otherEnterpriseCount.ToString(CultureInfo.InvariantCulture)
                + "; uavklart entreprise=" + unresolvedEnterpriseCount.ToString(CultureInfo.InvariantCulture),
            "Resetkandidater=" + writes.Length.ToString(CultureInfo.InvariantCulture)
                + "; modus=" + (apply ? "utføring" : "forhåndsvisning"),
            "Skriveplan=" + planPath,
            "Rapport=" + reportPath
        };
        AppendHistory(historyPath, log);

        Plan[] finalPlans = initialPlans;
        bool modelChangesCommitted = false;
        if (apply && writes.Length > 0)
        {
            try
            {
                ExecuteWrites(ui, document, token, initialPlans, writes, confirmedOccurrences.Values, activeView, log);
                modelChangesCommitted = true;
                var writtenIds = writes.Select(plan => plan.Target.Id.Value).ToHashSet();
                finalPlans = initialPlans.Select(plan => writtenIds.Contains(plan.Target.Id.Value)
                    ? plan with
                    {
                        Status = "RESET_VERIFIED",
                        AfterOccurrenceId = 0,
                        Reason = "ID/merkestreng-paret finnes ikke i fasit; drofus_occurrence_id ble satt til 0 og etterkontrollert."
                    }
                    : plan).ToArray();
            }
            catch (Exception exception)
            {
                log.Add("FEIL: " + exception);
                AppendHistory(historyPath, log.Concat(new[] { "KJØRING FEILET", exception.ToString() }));
                throw new InvalidOperationException(
                    "Forekomst-ID-reset feilet; skriveplanen er bevart på " + planPath + ".", exception);
            }
        }

        try
        {
            WriteReport(reportPath, finalPlans, confirmedOccurrences, workbookPath, activeView.Name, activeView.Id.Value,
                conduits.Length, otherEnterpriseCount, unresolvedEnterpriseCount, apply, preview: false);
            log.Add("Resultat=" + string.Join("; ", finalPlans
                .GroupBy(plan => plan.Status, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key + ":" + group.Count().ToString(CultureInfo.InvariantCulture))));
            log.Add("Rapport=" + reportPath);
            log.Add("Skriveplan=" + planPath);
            AppendHistory(historyPath, log);
        }
        catch (Exception exception)
        {
            string modelState = modelChangesCommitted
                ? "Modellendringen er commit og etterkontrollert"
                : "Ingen modellendring er bekreftet";
            try
            {
                AppendHistory(historyPath, new[]
                {
                    "SLUTTRAPPORTERING FEILET",
                    modelState + "; " + exception,
                    "Skriveplan=" + planPath
                });
            }
            catch (Exception logException)
            {
                throw new AggregateException(modelState + ", men rapportering og historikklogg feilet.",
                    exception, logException);
            }
            throw new InvalidOperationException(modelState + ", men rapporteringen feilet; skriveplanen er bevart på "
                + planPath + ".", exception);
        }

        int resetCount = finalPlans.Count(plan => plan.Status == "RESET_VERIFIED");
        int eligibleCount = finalPlans.Count(plan => plan.Status == "RESET_ELIGIBLE");
        int blockedCount = finalPlans.Count(plan => plan.Status.StartsWith("BLOCKED_", StringComparison.Ordinal)
            && plan.Status != "BLOCKED_ENTERPRISE");
        return "Regel 17 forekomst-ID " + (apply ? "utført" : "forhåndsvist")
            + ": " + resetCount.ToString(CultureInfo.InvariantCulture) + " satt til 0 og etterkontrollert"
            + (apply ? "" : "; " + eligibleCount.ToString(CultureInfo.InvariantCulture) + " reset-kandidater")
            + ", " + finalPlans.Count(plan => plan.Status == "PAIR_PRESERVED").ToString(CultureInfo.InvariantCulture)
            + " ID/merkestreng-par bevart, "
            + finalPlans.Count(plan => plan.Status == "ALREADY_ZERO").ToString(CultureInfo.InvariantCulture)
            + " allerede 0, " + blockedCount.ToString(CultureInfo.InvariantCulture)
            + " blokkerte; " + unresolvedEnterpriseCount.ToString(CultureInfo.InvariantCulture)
            + " uavklarte entrepriseverdier. Rapport: " + reportPath + "; skriveplan: " + planPath
            + "; historikk: " + historyPath + ".";
    }

    private static Plan CreatePlan(Document document, Element target, IReadOnlyDictionary<int, string> confirmedOccurrences)
    {
        IList<Parameter> markParameters = target.GetParameters(MarkParameter);
        bool markReadable = markParameters.Count == 1 && markParameters[0].StorageType == StorageType.String;
        string mark = markReadable ? markParameters[0].AsString() ?? string.Empty : string.Empty;
        IList<Parameter> occurrenceParameters = target.GetParameters(OccurrenceParameter);
        Parameter? occurrence = occurrenceParameters.Count == 1
            && occurrenceParameters[0].StorageType == StorageType.Integer
                ? occurrenceParameters[0] : null;
        int? currentId = occurrence?.AsInteger();
        string occurrenceIssue = occurrenceParameters.Count == 0
            ? "drofus_occurrence_id mangler."
            : occurrenceParameters.Count > 1
                ? "drofus_occurrence_id har duplikate parametere."
                : occurrence is null
                    ? "drofus_occurrence_id er ikke en Integer-instansparameter."
                    : string.Empty;

        if (occurrence is null)
            return new Plan(target, mark, markReadable, false, currentId, currentId,
                "BLOCKED_OCCURRENCE", occurrenceIssue);
        if (currentId == 0)
        {
            string reason = markReadable
                ? "Forekomst-ID er allerede 0; ingen skriving er nødvendig."
                : "Forekomst-ID er allerede 0; merkestrengen er uleselig, men ingen verdi må fjernes.";
            return new Plan(target, mark, markReadable, false, currentId, currentId, "ALREADY_ZERO", reason);
        }

        bool pairConfirmed = !Rule17OccurrenceResetPolicy.ShouldResetToZero(
            currentId, mark, markReadable, confirmedOccurrences);
        if (pairConfirmed)
            return new Plan(target, mark, true, true, currentId, currentId, "PAIR_PRESERVED",
                "ID og merkestreng samsvarer med samme fasitrad; eksisterende forekomst-ID bevares.");

        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, target.Id) == CheckoutStatus.OwnedByOtherUser)
        {
            return new Plan(target, mark, markReadable, false, currentId, currentId, "BLOCKED_OWNERSHIP",
                "Elementet eies av en annen bruker.");
        }
        if (occurrence.IsReadOnly)
            return new Plan(target, mark, markReadable, false, currentId, currentId, "BLOCKED_READ_ONLY",
                "drofus_occurrence_id er skrivebeskyttet.");

        string mismatchReason = markReadable
            ? "Forekomst-ID og merkestreng samsvarer ikke med et godkjent par; ID settes til 0."
            : "Merkestreng mangler, er duplisert eller er feiltypet; ID kan ikke bekreftes og settes til 0.";
        return new Plan(target, mark, markReadable, false, currentId, 0, "RESET_ELIGIBLE", mismatchReason);
    }

    private static void ExecuteWrites(
        UIApplication ui,
        Document document,
        CancellationToken token,
        IReadOnlyList<Plan> plans,
        IReadOnlyList<Plan> writes,
        IReadOnlyDictionary<int, string> confirmedOccurrences,
        View activeView,
        List<string> log)
    {
        var allowedParameters = writes.ToDictionary(plan => plan.Target.Id.Value,
            _ => new HashSet<string>(new[] { OccurrenceParameter }, StringComparer.Ordinal));
        Element[] observed = plans.Select(plan => plan.Target)
            .DistinctBy(element => element.Id.Value)
            .ToArray();
        var fingerprints = observed.ToDictionary(element => element.Id.Value,
            element => Rule17FillConduitFittingRoomInformation.Fingerprint(
                element, allowedParameters.GetValueOrDefault(element.Id.Value)));
        HashSet<long> centerLineIds = GetCenterLineIds(document);
        var secondaryFingerprints = new FilteredElementCollector(document)
            .WhereElementIsNotElementType()
            .Where(element => !IsCenterLineCategory(element.Category?.Id.Value))
            .Where(element => element is View || element.Category is null)
            .ToDictionary(element => element.Id.Value, FingerprintSecondaryElement);
        HashSet<long> elementIds = new FilteredElementCollector(document)
            .WhereElementIsNotElementType()
            .ToElementIds()
            .Select(id => id.Value)
            .ToHashSet();
        var unexpectedChanges = new HashSet<long>();
        var secondaryChanges = new HashSet<long>();
        int centerLineChangeCount = 0;

        void Changed(object? sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args)
        {
            if (!args.GetDocument().Equals(document)) return;
            foreach (ElementId id in args.GetModifiedElementIds())
                TrackChanged(id, deleted: false);
            foreach (ElementId id in args.GetAddedElementIds())
                TrackChanged(id, deleted: false);
            foreach (ElementId id in args.GetDeletedElementIds())
                TrackChanged(id, deleted: true);
        }

        void TrackChanged(ElementId id, bool deleted)
        {
            long value = id.Value;
            if (deleted)
            {
                if (centerLineIds.Contains(value))
                {
                    centerLineChangeCount++;
                    return;
                }
                if (secondaryFingerprints.ContainsKey(value))
                {
                    secondaryChanges.Add(value);
                    return;
                }
                unexpectedChanges.Add(value);
                return;
            }

            if (fingerprints.ContainsKey(value)) return;
            Element? element = document.GetElement(id);
            if (IsCenterLineCategory(element?.Category?.Id.Value))
            {
                centerLineChangeCount++;
                return;
            }
            if (secondaryFingerprints.ContainsKey(value))
            {
                secondaryChanges.Add(value);
                return;
            }
            unexpectedChanges.Add(value);
        }

        void Dialog(object? sender, DialogBoxShowingEventArgs args)
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string message = task.Message ?? string.Empty;
            string normalized = new string(message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (normalized.Contains("tryingtocheckoutalargenumberofelements", StringComparison.Ordinal))
            {
                bool accepted = args.OverrideResult((int)TaskDialogResult.CommandLink1);
                log.Add("WORKSHARING: " + Clean(message[..Math.Min(message.Length, 500)]
                    + "; CommandLink1-accepted=" + accepted.ToString(CultureInfo.InvariantCulture)));
            }
            else if (normalized.Contains("checkout", StringComparison.Ordinal)
                && normalized.Contains("workset", StringComparison.Ordinal))
            {
                log.Add("Uavklart checkout-dialog, ikke overstyrt: "
                    + Clean(message[..Math.Min(message.Length, 500)]));
            }
        }

        using var group = new TransactionGroup(document, "Nullstill ulistede forekomst-ID-er uten fasitpar i aktivt view");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen kunne ikke startes.");
        ui.DialogBoxShowing += Dialog;
        ui.Application.DocumentChanged += Changed;
        try
        {
            foreach (Plan[] batch in writes.Chunk(100))
            {
                token.ThrowIfCancellationRequested();
                using var transaction = new Transaction(document, "Nullstill forekomst-ID-er uten fasitpar");
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Transaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetForcedModalHandling(true)
                    .SetClearAfterRollback(true)
                    .SetFailuresPreprocessor(new RejectFailures(log)));

                foreach (Plan plan in batch)
                {
                    token.ThrowIfCancellationRequested();
                    if (plan.Target.Category?.Id.Value != (long)BuiltInCategory.OST_Conduit
                        || !GetEnterpriseScope(plan.Target).IsK5B)
                    {
                        throw new InvalidOperationException("Elementet er ikke lenger et K5B-trekkerør: "
                            + plan.Target.Id.Value + ".");
                    }
                    if (ui.ActiveUIDocument?.ActiveView.Id.Value != activeView.Id.Value
                        || activeView.IsTemporaryHideIsolateActive()
                        || plan.Target.Category?.Id.Value != (long)BuiltInCategory.OST_Conduit
                        || !GetEnterpriseScope(plan.Target).IsK5B
                        || !new FilteredElementCollector(document, activeView.Id)
                            .OfCategory(BuiltInCategory.OST_Conduit)
                            .WhereElementIsNotElementType()
                            .Any(element => element.Id.Value == plan.Target.Id.Value))
                    {
                        throw new InvalidOperationException("Aktivt view eller trekkerørsomfang endret seg for ElementId "
                            + plan.Target.Id.Value + ".");
                    }
                    Plan fresh = CreatePlan(document, plan.Target, confirmedOccurrences);
                    if (fresh.Status != "RESET_ELIGIBLE"
                        || !StringComparer.Ordinal.Equals(fresh.Mark, plan.Mark)
                        || fresh.MarkReadable != plan.MarkReadable
                        || fresh.BeforeOccurrenceId != plan.BeforeOccurrenceId)
                    {
                        throw new InvalidOperationException(
                            "Skrivegrunnlaget endret siden planlegging for ElementId " + plan.Target.Id.Value + ".");
                    }

                    Parameter occurrence = GetSingleIntegerParameter(plan.Target, OccurrenceParameter)
                        ?? throw new InvalidOperationException(
                            "drofus_occurrence_id endret seg siden planlegging for ElementId " + plan.Target.Id.Value + ".");
                    if (occurrence.IsReadOnly || !occurrence.Set(0))
                        throw new InvalidOperationException(
                            "drofus_occurrence_id kunne ikke nullstilles på ElementId " + plan.Target.Id.Value + ".");
                }

                TransactionStatus status = transaction.Commit();
                log.Add("Batch=" + batch.Length.ToString(CultureInfo.InvariantCulture) + "; status=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Batch-commit ikke bekreftet: " + status + ".");
            }

            token.ThrowIfCancellationRequested();
            var writeIds = writes.Select(plan => plan.Target.Id.Value).ToHashSet();
            foreach (Plan plan in plans)
            {
                Element currentElement = document.GetElement(plan.Target.Id)
                    ?? throw new InvalidOperationException("Elementet mangler etter skriving: " + plan.Target.Id.Value + ".");
                if (plan.Status != "BLOCKED_ENTERPRISE"
                    && (currentElement.Category?.Id.Value != (long)BuiltInCategory.OST_Conduit
                        || !GetEnterpriseScope(currentElement).IsK5B))
                {
                    throw new InvalidOperationException("K5B-trekkerørsomfanget endret seg for ElementId "
                        + plan.Target.Id.Value + ".");
                }
                IList<Parameter> markParameters = currentElement.GetParameters(MarkParameter);
                bool currentMarkReadable = markParameters.Count == 1
                    && markParameters[0].StorageType == StorageType.String;
                string currentMark = currentMarkReadable ? markParameters[0].AsString() ?? string.Empty : string.Empty;
                if (plan.Status != "BLOCKED_ENTERPRISE"
                    && (currentMarkReadable != plan.MarkReadable
                        || (plan.MarkReadable && !StringComparer.Ordinal.Equals(currentMark, plan.Mark))))
                {
                    throw new InvalidOperationException("Etterkontroll av FOB_Merkestreng-tilstanden feilet på ElementId "
                        + plan.Target.Id.Value + ".");
                }

                IList<Parameter> occurrenceParameters = currentElement.GetParameters(OccurrenceParameter);
                if (writeIds.Contains(plan.Target.Id.Value))
                {
                    if (occurrenceParameters.Count != 1
                        || occurrenceParameters[0].StorageType != StorageType.Integer
                        || occurrenceParameters[0].AsInteger() != 0)
                    {
                        throw new InvalidOperationException("Etterkontroll av drofus_occurrence_id feilet på ElementId "
                            + plan.Target.Id.Value + ".");
                    }
                }
                else if (plan.BeforeOccurrenceId.HasValue
                    && (occurrenceParameters.Count != 1
                        || occurrenceParameters[0].StorageType != StorageType.Integer
                        || occurrenceParameters[0].AsInteger() != plan.BeforeOccurrenceId.Value))
                {
                    throw new InvalidOperationException("Eksisterende forekomst-ID ble endret på ElementId "
                        + plan.Target.Id.Value + ".");
                }
            }

            foreach (Element element in observed)
                if (fingerprints[element.Id.Value] != Rule17FillConduitFittingRoomInformation.Fingerprint(
                    element, allowedParameters.GetValueOrDefault(element.Id.Value)))
                {
                    throw new InvalidOperationException("Utilsiktet parameter-, geometri- eller connectorendring på ElementId "
                        + element.Id.Value + ".");
                }

            foreach (long id in secondaryChanges)
            {
                Element? element = document.GetElement(new ElementId(id));
                if (element is null
                    || !secondaryFingerprints.TryGetValue(id, out string? before)
                    || before != FingerprintSecondaryElement(element))
                    unexpectedChanges.Add(id);
            }
            log.Add("CenterLine-hendelser filtrert på kategori-ID=" + centerLineChangeCount.ToString(CultureInfo.InvariantCulture));

            HashSet<long> afterIds = new FilteredElementCollector(document)
                .WhereElementIsNotElementType()
                .ToElementIds()
                .Select(id => id.Value)
                .ToHashSet();
            if (!elementIds.SetEquals(afterIds))
                throw new InvalidOperationException("Elementutvalget ble endret under forekomst-ID-reset.");
            if (unexpectedChanges.Count > 0)
                throw new InvalidOperationException("Utilsiktede følgeendringer utenfor målutvalget: "
                    + string.Join(",", unexpectedChanges.OrderBy(id => id)));

            TransactionStatus groupStatus = group.Assimilate();
            log.Add("Transaksjonsgruppe=" + groupStatus);
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Transaksjonsgruppecommit ikke bekreftet: " + groupStatus + ".");
        }
        catch (Exception exception)
        {
            log.Add("FEIL: " + exception.Message);
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Rollback av transaksjonsgruppen ble ikke bekreftet.", exception);
            }
            throw;
        }
        finally
        {
            ui.DialogBoxShowing -= Dialog;
            ui.Application.DocumentChanged -= Changed;
        }
    }

    private static EnterpriseScope GetEnterpriseScope(Element element)
    {
        IList<Parameter> parameters = element.GetParameters("FOB_Entreprise");
        if (parameters.Count != 1)
            return new EnterpriseScope(false, true, parameters.Count == 0
                ? "FOB_Entreprise mangler; entreprise kan ikke fastslås."
                : "FOB_Entreprise har duplikate parametere; entreprise kan ikke fastslås.");
        if (parameters[0].StorageType != StorageType.String)
            return new EnterpriseScope(false, true, "FOB_Entreprise er ikke en String-instansparameter.");
        string value = parameters[0].AsString() ?? string.Empty;
        if (value == Enterprise) return new EnterpriseScope(true, false, string.Empty);
        return string.IsNullOrWhiteSpace(value)
            ? new EnterpriseScope(false, true, "FOB_Entreprise er blank; entreprise kan ikke fastslås.")
            : new EnterpriseScope(false, false, string.Empty);
    }

    private sealed record EnterpriseScope(bool IsK5B, bool Unresolved, string Reason);

    private static Parameter? GetSingleIntegerParameter(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.Integer
            ? parameters[0] : null;
    }

    private static HashSet<long> GetCenterLineIds(Document document)
    {
        var result = new HashSet<long>();
        foreach (BuiltInCategory category in CenterLineCategories)
        {
            foreach (ElementId id in new FilteredElementCollector(document)
                .OfCategory(category)
                .WhereElementIsNotElementType()
                .ToElementIds())
            {
                result.Add(id.Value);
            }
        }
        return result;
    }

    private static bool IsCenterLineCategory(long? categoryId) =>
        categoryId.HasValue && CenterLineCategoryIds.Contains(categoryId.Value);

    private static string FingerprintSecondaryElement(Element element)
    {
        var values = new List<string>
        {
            Rule17FillConduitFittingRoomInformation.Fingerprint(element, null),
            element.Name,
            element.WorksetId.IntegerValue.ToString(CultureInfo.InvariantCulture)
        };
        if (element is View view)
        {
            values.Add(view.ViewType.ToString());
            values.Add(view.IsTemplate.ToString(CultureInfo.InvariantCulture));
            values.Add(view.Scale.ToString(CultureInfo.InvariantCulture));
            values.Add(view.ViewTemplateId.Value.ToString(CultureInfo.InvariantCulture));
        }
        return string.Join("\n", values.Select(value =>
            value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value));
    }

    private static ConfirmedOccurrences LoadConfirmedOccurrences(string path, string modelTitle)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Fant ikke dRofus-fasitlisten.", path);
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read);
        XDocument workbook = LoadXml(archive, "xl/workbook.xml");
        XElement[] sheets = workbook.Root?.Element(Spreadsheet + "sheets")?
            .Elements(Spreadsheet + "sheet").Where(sheet => (string?)sheet.Attribute("name") == "Ark").ToArray()
            ?? Array.Empty<XElement>();
        if (sheets.Length != 1)
            throw new InvalidDataException("Fasitlisten må ha nøyaktig ett regneark med navnet Ark.");

        string relationshipId = (string?)sheets[0].Attribute(OfficeRelationships + "id")
            ?? throw new InvalidDataException("Fasitarket mangler regnearkreferanse.");
        XDocument relationships = LoadXml(archive, "xl/_rels/workbook.xml.rels");
        string target = (string?)relationships.Root?.Elements(PackageRelationships + "Relationship")
            .SingleOrDefault(relation => (string?)relation.Attribute("Id") == relationshipId)?
            .Attribute("Target")
            ?? throw new InvalidDataException("Fant ikke regnearket i fasitlisten.");
        XDocument worksheet = LoadXml(archive, ResolveWorkbookTarget(target));
        string[] sharedStrings = archive.GetEntry("xl/sharedStrings.xml") is { } sharedEntry
            ? ReadSharedStrings(sharedEntry) : Array.Empty<string>();
        XElement[] rows = worksheet.Root?.Element(Spreadsheet + "sheetData")?
            .Elements(Spreadsheet + "row").ToArray()
            ?? throw new InvalidDataException("Fasitarket mangler rader.");
        if (rows.Length == 0) throw new InvalidDataException("Fasitarket mangler overskriftsrad.");

        var modelColumns = new List<int>();
        var idColumns = new List<int>();
        var markColumns = new List<int>();
        var statusColumns = new List<int>();
        foreach (XElement cell in rows[0].Elements(Spreadsheet + "c"))
        {
            string reference = (string?)cell.Attribute("r") ?? string.Empty;
            string header = ReadCellString(cell, sharedStrings);
            int column = ColumnIndex(reference);
            if (header.EndsWith(ModelHeaderFragment, StringComparison.Ordinal)) modelColumns.Add(column);
            if (header == OccurrenceHeader) idColumns.Add(column);
            if (header == MarkHeader) markColumns.Add(column);
            if (header == StatusHeader) statusColumns.Add(column);
        }
        if (modelColumns.Count != 1 || modelColumns[0] < 1
            || idColumns.Count != 1 || idColumns[0] < 1
            || markColumns.Count != 1 || markColumns[0] < 1
            || statusColumns.Count != 1 || statusColumns[0] < 1)
            throw new InvalidDataException("Fasitarket må ha nøyaktig én kolonne for Modelnavn, ID, "
                + MarkHeader + " og " + StatusHeader + ".");

        var values = new Dictionary<int, string>();
        int dataRows = 0;
        int duplicates = 0;
        foreach (XElement row in rows.Skip(1))
        {
            XElement? modelCell = FindCell(row, modelColumns[0]);
            if (modelCell is null || ReadCellString(modelCell, sharedStrings) != modelTitle) continue;
            XElement? statusCell = FindCell(row, statusColumns[0]);
            if (statusCell is not null
                && ReadCellString(statusCell, sharedStrings).Trim() == ExcludedStatusCode) continue;
            XElement? idCell = FindCell(row, idColumns[0]);
            XElement? markCell = FindCell(row, markColumns[0]);
            if (idCell is null || markCell is null)
                throw new InvalidDataException("En fasitrad for " + modelTitle + " mangler ID eller merkestreng.");
            int id = ReadOccurrenceId(idCell, sharedStrings);
            string mark = ReadCellString(markCell, sharedStrings);
            if (id <= 0 || mark.Length == 0)
                throw new InvalidDataException("En fasitrad for " + modelTitle
                    + " har ugyldig forekomst-ID eller blank merkestreng.");
            dataRows++;
            if (values.TryGetValue(id, out string? existing))
            {
                if (!StringComparer.Ordinal.Equals(existing, mark))
                    throw new InvalidDataException("Fasitlisten har motstridende merkestrenger for ID " + id + ".");
                duplicates++;
                continue;
            }
            values.Add(id, mark);
        }
        if (values.Count == 0)
            throw new InvalidDataException("Fasitlisten inneholder ingen ID/merkestreng-par for " + modelTitle + ".");
        return new ConfirmedOccurrences(values, dataRows, duplicates);
    }

    private static XElement? FindCell(XElement row, int column) =>
        row.Elements(Spreadsheet + "c").FirstOrDefault(candidate =>
            ColumnIndex((string?)candidate.Attribute("r") ?? string.Empty) == column);

    private static int ReadOccurrenceId(XElement cell, string[] sharedStrings)
    {
        string type = (string?)cell.Attribute("t") ?? string.Empty;
        string raw = type switch
        {
            "" => cell.Element(Spreadsheet + "v")?.Value ?? string.Empty,
            "s" => ReadCellString(cell, sharedStrings),
            "str" => cell.Element(Spreadsheet + "v")?.Value ?? string.Empty,
            "inlineStr" => string.Concat(cell.Descendants(Spreadsheet + "t").Select(text => text.Value)),
            _ => throw new InvalidDataException("Fasitens ID-kolonne inneholder en verdi som ikke er heltall.")
        };
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
            throw new InvalidDataException("Fasitens ID-kolonne inneholder en ugyldig heltallsverdi.");
        return id;
    }

    private static string ReadCellString(XElement cell, string[] sharedStrings)
    {
        string type = (string?)cell.Attribute("t") ?? string.Empty;
        if (type == "inlineStr")
            return string.Concat(cell.Descendants(Spreadsheet + "t").Select(text => text.Value));
        if (type == "s")
        {
            string rawIndex = cell.Element(Spreadsheet + "v")?.Value ?? string.Empty;
            if (!int.TryParse(rawIndex, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index < 0 || index >= sharedStrings.Length)
                throw new InvalidDataException("Fasitlisten inneholder en ugyldig delt tekstverdi.");
            return sharedStrings[index];
        }
        if (type == "str")
            return cell.Element(Spreadsheet + "v")?.Value ?? string.Empty;
        if (type.Length == 0 && cell.Element(Spreadsheet + "v") is null)
            return string.Empty;
        throw new InvalidDataException("Merkestrengkolonnen inneholder en verdi som ikke er tekst.");
    }

    private static string[] ReadSharedStrings(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        XDocument document = XDocument.Load(stream);
        return document.Root?.Elements(Spreadsheet + "si")
            .Select(item => string.Concat(item.Descendants(Spreadsheet + "t").Select(text => text.Value)))
            .ToArray() ?? Array.Empty<string>();
    }

    private static XDocument LoadXml(ZipArchive archive, string entryName)
    {
        ZipArchiveEntry entry = archive.GetEntry(entryName)
            ?? throw new InvalidDataException("Fasitlisten mangler " + entryName + ".");
        using Stream stream = entry.Open();
        return XDocument.Load(stream);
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

    private static void WriteReport(
        string path,
        IReadOnlyList<Plan> plans,
        ConfirmedOccurrences confirmedOccurrences,
        string workbookPath,
        string activeViewName,
        long activeViewId,
        int conduitCount,
        int otherEnterpriseCount,
        int unresolvedEnterpriseCount,
        bool apply,
        bool preview)
    {
        var rows = plans.Select(plan => ToRow(plan, confirmedOccurrences.Values)).ToList();
        var summary = new List<string[]>
        {
            new[] { "Modus", apply && !preview ? "Utføring" : "Forhåndsvisning" },
            new[] { "Aktivt view", activeViewName },
            new[] { "Aktivt view ElementId", activeViewId.ToString(CultureInfo.InvariantCulture) },
            new[] { "Fasitliste", workbookPath },
            new[] { "Fasitark", "Ark" },
            new[] { "Fasitrader filtrert på Modelnavn", ModelTitle },
            new[] { "Sammenligningsregel", "Eksakt forekomst-ID og eksakt ordinal merkestreng; uten trimming eller case-normalisering" },
            new[] { "Unike ID/merkestreng-par", confirmedOccurrences.Values.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Fasitdatarader for modellen", confirmedOccurrences.Rows.ToString(CultureInfo.InvariantCulture) },
            new[] { "Dupliserte identiske fasitrader", confirmedOccurrences.DuplicateRows.ToString(CultureInfo.InvariantCulture) },
            new[] { "OST_Conduit synlig i aktivt view", conduitCount.ToString(CultureInfo.InvariantCulture) },
            new[] { "K5B-mål", plans.Count(plan => plan.Status != "BLOCKED_ENTERPRISE").ToString(CultureInfo.InvariantCulture) },
            new[] { "Andre entrepriser ignorert", otherEnterpriseCount.ToString(CultureInfo.InvariantCulture) },
            new[] { "Uavklart FOB_Entreprise", unresolvedEnterpriseCount.ToString(CultureInfo.InvariantCulture) }
        };
        summary.AddRange(plans.GroupBy(plan => plan.Status, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new[] { group.Key, group.Count().ToString(CultureInfo.InvariantCulture) }));
        ExcelListReportWriter.Write(path, new[]
        {
            new ExcelListReportWriter.WorksheetData("K5B trekkerør", Headers, rows),
            new ExcelListReportWriter.WorksheetData("Sammendrag", SummaryHeaders, summary)
        }, overwriteExisting: File.Exists(path));
    }

    private static string[] ToRow(Plan plan, IReadOnlyDictionary<int, string> confirmedOccurrences) => new[]
    {
        plan.Status,
        plan.Target.Id.Value.ToString(CultureInfo.InvariantCulture),
        plan.Target.UniqueId,
        plan.Mark,
        plan.PairConfirmed ? "Ja" : "Nei",
        plan.BeforeOccurrenceId.HasValue && confirmedOccurrences.TryGetValue(plan.BeforeOccurrenceId.Value, out string? expectedMark)
            ? expectedMark : string.Empty,
        plan.BeforeOccurrenceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        plan.AfterOccurrenceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        plan.Reason
    };

    private static string ResolveWorkspaceRoot(string workspaceRoot)
    {
        if (workspaceRoot is null) throw new ArgumentNullException(nameof(workspaceRoot));
        if (workspaceRoot.Length > 1024) throw new ArgumentException("Arbeidsområderoten er for lang.");
        string root;
        if (workspaceRoot.Length == 0)
        {
            root = Path.GetDirectoryName(typeof(Rule17ResetUnlistedConduitOccurrenceIds).Assembly.Location)
                ?? throw new InvalidOperationException("Runnerens plassering er ukjent; oppgi arbeidsområderot.");
        }
        else
        {
            if (!Path.IsPathFullyQualified(workspaceRoot))
                throw new ArgumentException("Arbeidsområderoten må være en absolutt katalogbane.");
            root = Path.GetFullPath(workspaceRoot);
        }
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Fant ikke arbeidsområderoten: " + root);
        return root;
    }

    private static void AppendHistory(string path, IEnumerable<string> lines) =>
        File.AppendAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));

    private static string Clean(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private sealed class RejectFailures(List<string> log) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            IList<FailureMessageAccessor> failures = accessor.GetFailureMessages();
            foreach (FailureMessageAccessor failure in failures)
                log.Add("REVIT: " + failure.GetSeverity() + ": " + failure.GetDescriptionText());
            return failures.Count == 0
                ? FailureProcessingResult.Continue
                : FailureProcessingResult.ProceedWithRollBack;
        }
    }
}
