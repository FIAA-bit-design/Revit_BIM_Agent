#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace CW.Assistant.Generated;

public sealed class Rule17ConduitRouteRegistry
{
    public int Schema { get; set; } = 1;
    public string ModelPath { get; set; } = "";
    public string ViewUniqueId { get; set; } = "";
    public List<Rule17ConduitRoute> Routes { get; set; } = new();
    public List<Rule17ColorOverride> ColorOverrides { get; set; } = new();
}

public sealed class Rule17ColorOverride
{
    public string UniqueId { get; set; } = "";
    public bool ProjectionLineColorValid { get; set; }
    public int ProjectionLineRed { get; set; }
    public int ProjectionLineGreen { get; set; }
    public int ProjectionLineBlue { get; set; }
    public bool SurfaceColorValid { get; set; }
    public int SurfaceRed { get; set; }
    public int SurfaceGreen { get; set; }
    public int SurfaceBlue { get; set; }
    public long SurfacePatternId { get; set; } = -1;
}

public sealed class Rule17ConduitRoute
{
    public string RouteId { get; set; } = "";
    public string RepresentativeUniqueId { get; set; } = "";
    public string Mark { get; set; } = "";
    public DateTimeOffset RegisteredAt { get; set; }
    public DateTimeOffset? LastUpdatedAt { get; set; }
    public List<Rule17ConduitRouteMember> Members { get; set; } = new();
}

public sealed class Rule17ConduitRouteMember
{
    public long ElementId { get; set; }
    public string UniqueId { get; set; } = "";
    public int OccurrenceId { get; set; }
    public string Mark { get; set; } = "";
    public string RoomName { get; set; } = "";
    public string RoomNumber { get; set; } = "";
    public int? ActiveViewOccurrenceId { get; set; }
    public string? ActiveViewMark { get; set; }
    public string? ActiveViewRoomName { get; set; }
    public string? ActiveViewRoomNumber { get; set; }
    public string? ActiveViewColor { get; set; }
    public string? ActiveViewStatus { get; set; }
    public DateTimeOffset? ActiveViewCheckedAt { get; set; }
}

public sealed class Rule17RegisterConduitRun
{
    private const string ModelTitle = "U_F_BAS_FBU_RIE_XXX";
    private const string ModelPath = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";
    private const string ViewName = "KS Trekkerør alle K5B";
    private const string Enterprise = "K5B";
    private const string MarkParameter = "FOB_Merkestreng";
    private const string PhysicalMarkParameter = "FOB_FysiskMerke";
    private const string OccurrenceParameter = "drofus_occurrence_id";
    private const string RoomNameParameter = "Romnavn";
    private const string RoomNumberParameter = "dRofus_RoomfunctionNo";
    private const string RoomLockParameter = "drofus_lock_room_relationship";
    private const string WorkbookName = "BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx";
    private const string HistoryName = "Rule17_ConduitRunRegistration.log";
    private const long ConduitCategoryId = (long)BuiltInCategory.OST_Conduit;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record MemberPlan(
        Element Element,
        int OccurrenceId,
        bool IsRepresentative,
        Parameter MarkParameter,
        Parameter RoomNameParameter,
        Parameter RoomNumberParameter,
        Parameter? PhysicalParameter,
        string BeforeMark,
        string BeforeRoomName,
        string BeforeRoomNumber,
        string BeforePhysical,
        Rule17ConduitRunMemberPlan Values,
        HashSet<string> ChangedParameters);

    private sealed record RegisteredRouteSyncPlan(
        string RouteId,
        MemberPlan Member,
        string ConnectorSummary,
        string OccurrenceWarning);

    private sealed record ColorPlan(Element Element, bool HasIssue, string Issue, bool NeedsChange,
        Rule17ColorOverride? Ownership, bool WantsGrey);
    private sealed record RegistryReconciliation(int ApprovedRoutes, int RoutesNeedingReview, int RefreshedMembers);
    private static readonly Color AlertRed = new(255, 0, 0);
    private static readonly Color OkGray = new(128, 128, 128);

    private sealed record RegistryBackup(string? Path, bool RegistryExisted);

    private static readonly string[] MemberHeaders =
    {
        "Status", "RouteId", "ElementId", "UniqueId", "Representant", "drofus_occurrence_id",
        "FOB_Merkestreng før", "FOB_Merkestreng etter", "Romnavn før", "Romnavn etter",
        "dRofus_RoomfunctionNo før", "dRofus_RoomfunctionNo etter", "Planlagte endringer", "Årsak"
    };

    private static readonly string[] ColorHeaders =
    {
        "Status", "ElementId", "UniqueId", "drofus_occurrence_id", "FOB_Merkestreng",
        "Romnavn", "dRofus_RoomfunctionNo", "Avviksårsak"
    };

    private static readonly string[] SummaryHeaders = { "Kontroll", "Verdi" };

    public string Run(UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || ui.ActiveUIDocument?.Document.PathName != ModelPath
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Strekkregistrering støtter bare den bekreftede BAS FBU-modellen.");

        View view = ui.ActiveUIDocument?.ActiveView
            ?? throw new InvalidOperationException("Strekkregistrering krever et aktivt Revit-view.");
        if (!string.Equals(view.Name, ViewName, StringComparison.Ordinal) || view.IsTemplate
            || view.IsTemporaryHideIsolateActive())
            throw new InvalidOperationException(
                "Strekkregistrering krever det aktive, ikke-temporære viewet " + ViewName + ".");

        string root = ResolveWorkspaceRoot(workspaceRoot);
        string workbookPath = Path.Combine(root, "config", WorkbookName);
        IReadOnlyDictionary<int, string> fasit =
            Rule17ResetUnlistedConduitOccurrenceIds.ReadConfirmedOccurrencePairs(workbookPath, ModelTitle);
        string registryPath = Path.Combine(root, "config", "Rule17ConduitRoutes.json");
        string currentListPath = Path.Combine(root, "config", "Rule17ConduitRoutes.xlsx");
        string lockPath = registryPath + ".lock";
        string reportDirectory = Path.Combine(root, "logs", "reports");
        string historyPath = Path.Combine(root, "logs", "history", HistoryName);
        Directory.CreateDirectory(Path.GetDirectoryName(registryPath)!);
        Directory.CreateDirectory(reportDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);

        using var registryLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Rule17ConduitRouteRegistry registry = LoadRegistry(registryPath, document.PathName, view.UniqueId);
        HashSet<long> beforeIds = GetElementIds(document);
        Element[] visibleConduits = new FilteredElementCollector(document, view.Id)
            .OfCategory(BuiltInCategory.OST_Conduit)
            .WhereElementIsNotElementType()
            .Where(element => !element.IsHidden(view))
            .OrderBy(element => element.Id.Value)
            .ToArray();
        Element[] colorCandidates = visibleConduits.Concat(new FilteredElementCollector(document, view.Id)
            .OfCategory(BuiltInCategory.OST_ConduitFitting)
            .WhereElementIsNotElementType()
            .Where(element => !element.IsHidden(view))
            .OrderBy(element => element.Id.Value))
            .ToArray();
        var visibleByUniqueId = colorCandidates.ToDictionary(element => element.UniqueId, StringComparer.Ordinal);
        ElementId[] selectionIds = ui.ActiveUIDocument.Selection.GetElementIds().OrderBy(id => id.Value).ToArray();
        if (selectionIds.Length == 0)
            throw new InvalidOperationException("Marker én K5B-trekkerørsgruppe i aktivt view; markeringen er tom.");

        Element[] selected = selectionIds.Select(id => document.GetElement(id)
                ?? throw new InvalidOperationException("Markert element finnes ikke lenger: " + id.Value + "."))
            .ToArray();
        if (selected.Any(element => !IsConduitOrFitting(element)
            || !visibleByUniqueId.ContainsKey(element.UniqueId)))
            throw new InvalidOperationException("Markeringen må bare inneholde synlige trekkerør og trekkerørfittings i aktivt view.");

        SelectedConduit[] members = selected.Select(element => ReadSelectedConduit(element)).ToArray();
        foreach (SelectedConduit member in members)
        {
            if (!StringComparer.Ordinal.Equals(member.Enterprise, Enterprise))
                throw new InvalidOperationException("ElementId " + member.Element.Id.Value
                    + " har ikke nøyaktig FOB_Entreprise=K5B.");
            if (!Rule14RoomValueValidator.HasSizeAtLeast50Mm(member.Size))
                throw new InvalidOperationException("ElementId " + member.Element.Id.Value
                    + " har ikke en gyldig Size på minst 50 mm.");
            if (member.Element.Category?.Id.Value == ConduitCategoryId
                && (member.Element.Location is not LocationCurve location || location.Curve is not Line))
                throw new InvalidOperationException("ElementId " + member.Element.Id.Value
                    + " er ikke et rett trekkerør med linjeplassering.");
        }

        var selectedUniqueIds = members.Select(member => member.Element.UniqueId).ToHashSet(StringComparer.Ordinal);
        Rule17ConduitRoute? existingRoute = FindOverlappingRoute(registry, selectedUniqueIds);
        if (existingRoute is not null)
        {
            ValidateExistingRoute(document, existingRoute);
            if (!selectedUniqueIds.Contains(existingRoute.RepresentativeUniqueId))
                throw new InvalidOperationException(
                    "En eksisterende rute kan bare utvides når dens representant er med som markeringens anker.");
        }

        SelectedConduit[] positiveOccurrenceMembers = members.Where(member => member.OccurrenceId > 0).ToArray();
        if (positiveOccurrenceMembers.Select(member => member.OccurrenceId).Distinct().Count()
            != positiveOccurrenceMembers.Length)
            throw new InvalidOperationException("Markeringen inneholder dupliserte positive occurrence-ID-er.");

        SelectedConduit representative;
        if (existingRoute is not null)
        {
            representative = members.Single(member =>
                StringComparer.Ordinal.Equals(member.Element.UniqueId, existingRoute.RepresentativeUniqueId));
        }
        else
        {
            if (positiveOccurrenceMembers.Length != 1)
                throw new InvalidOperationException(
                    "En ny rute krever nøyaktig én valgt trekkerørsrepresentant med positiv occurrence-ID.");
            representative = positiveOccurrenceMembers[0];
        }

        if (representative.Element.Category?.Id.Value != ConduitCategoryId
            || representative.OccurrenceId <= 0
            || !Rule17ConduitRunPolicy.IsConfirmedOccurrencePair(
                representative.OccurrenceId, representative.Mark, fasit))
            throw new InvalidOperationException("Representantens occurrence-ID og FOB_Merkestreng samsvarer ikke "
                + "eksakt med samme fasitrad.");

        string mark = fasit[representative.OccurrenceId];
        foreach (SelectedConduit member in positiveOccurrenceMembers)
        {
            if (!Rule17ConduitRunPolicy.IsConfirmedOccurrencePair(member.OccurrenceId, member.Mark, fasit)
                || !StringComparer.Ordinal.Equals(fasit[member.OccurrenceId], mark))
                throw new InvalidOperationException("ElementId " + member.Element.Id.Value
                    + " har en occurrence-ID/merkestreng som ikke bekrefter samme fasitmerke som representanten.");
        }

        string sourceRoomName = representative.RoomName;
        string sourceRoomNumber = representative.RoomNumber;
        var memberPlans = members.Select(member =>
        {
            Rule17ConduitRunMemberPlan values = Rule17ConduitRunPolicy.PlanMember(
                member.Mark, member.RoomName, member.RoomNumber, mark, sourceRoomName, sourceRoomNumber);
            var changed = new HashSet<string>(StringComparer.Ordinal);
            if (values.WriteMark) changed.Add(MarkParameter);
            if (values.WriteRoomName) changed.Add(RoomNameParameter);
            if (values.WriteRoomNumber) changed.Add(RoomNumberParameter);
            if (!StringComparer.Ordinal.Equals(member.Physical, values.Mark)) changed.Add(PhysicalMarkParameter);
            return new MemberPlan(member.Element, member.OccurrenceId,
                member.Element.UniqueId == representative.Element.UniqueId,
                member.MarkParameter, member.RoomNameParameter, member.RoomNumberParameter, member.PhysicalParameter,
                member.Mark, member.RoomName, member.RoomNumber, member.Physical, values, changed);
        }).ToArray();

        foreach (MemberPlan plan in memberPlans)
        {
            if (plan.ChangedParameters.Count == 0) continue;
            if (document.IsWorkshared
                && WorksharingUtils.GetCheckoutStatus(document, plan.Element.Id) == CheckoutStatus.OwnedByOtherUser)
                throw new InvalidOperationException("ElementId " + plan.Element.Id.Value
                    + " eies av en annen bruker; ingen verdier ble skrevet.");
            if (plan.ChangedParameters.Contains(RoomNameParameter)
                    && plan.RoomNameParameter.IsReadOnly
                || plan.ChangedParameters.Contains(RoomNumberParameter)
                    && plan.RoomNumberParameter.IsReadOnly
                || plan.ChangedParameters.Contains(MarkParameter)
                    && plan.MarkParameter.IsReadOnly
                || plan.ChangedParameters.Contains(PhysicalMarkParameter)
                    && (plan.PhysicalParameter is null || plan.PhysicalParameter.IsReadOnly))
                throw new InvalidOperationException("Et målparameter er skrivebeskyttet på ElementId "
                    + plan.Element.Id.Value + ".");
            bool changesRoom = plan.ChangedParameters.Contains(RoomNameParameter)
                || plan.ChangedParameters.Contains(RoomNumberParameter);
            if (changesRoom && plan.OccurrenceId > 0)
            {
                IList<Parameter> roomLocks = plan.Element.GetParameters(RoomLockParameter);
                if (roomLocks.Count != 1 || roomLocks[0].StorageType != StorageType.Integer
                    || roomLocks[0].Element.Id != plan.Element.Id || roomLocks[0].AsInteger() != 0)
                    throw new InvalidOperationException("Romrelasjonen er låst, mangler eller er ugyldig på ElementId "
                        + plan.Element.Id.Value + ".");
            }
        }

        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("Aktivt view eies av en annen bruker; røde avviksfarger ble ikke endret.");

        ColorPlan[] colorPlans = CreateColorPlans(
            document, view, colorCandidates, fasit, memberPlans, registry, token);
        int changedColorCount = colorPlans.Count(plan => plan.NeedsChange);
        var allowedParameters = memberPlans.ToDictionary(plan => plan.Element.Id.Value,
            plan => plan.ChangedParameters);
        var fingerprints = colorCandidates.ToDictionary(element => element.Id.Value,
            element => Rule17FillConduitFittingRoomInformation.Fingerprint(
                element, allowedParameters.GetValueOrDefault(element.Id.Value)));
        var beforeHidden = colorCandidates.ToDictionary(element => element.Id.Value,
            element => element.IsHidden(view));
        DateTimeOffset now = DateTimeOffset.Now;
        string routeId = existingRoute?.RouteId ?? Guid.NewGuid().ToString("N");
        Rule17ConduitRoute plannedRoute = CreateUpdatedRoute(existingRoute, routeId, representative,
            mark, memberPlans, now);
        Rule17ConduitRouteRegistry plannedRegistry = CloneRegistry(registry);
        UpsertRoute(plannedRegistry, plannedRoute);
        UpdateColorOverrideRegistry(plannedRegistry, colorPlans);
        RegistryReconciliation reconciliation = new(0, plannedRegistry.Routes.Count, 0);
        ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);

        string stamp = now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string reportPath = Path.Combine(reportDirectory, "Regel 17 trekkerørsstrekk " + stamp + ".xlsx");
        string planPath = Path.Combine(reportDirectory, "Regel 17 trekkerørsstrekk skriveplan " + stamp + ".tsv");
        if (File.Exists(reportPath) || File.Exists(planPath))
            throw new IOException("Regel 17-strekkrapport finnes allerede for tidsstempelet " + stamp + ".");

        var history = new List<string>
        {
            now.ToString("O", CultureInfo.InvariantCulture),
            "Modell=" + ModelPath,
            "View=" + view.Name + "; UniqueId=" + view.UniqueId,
            "Omfang=valgt strekk; bare OST_Conduit, FOB_Entreprise=K5B, Size >= 50 mm.",
            "Fasit=" + workbookPath + "; ID og FOB_Merkestreng leses fra samme modellfiltrerte rad.",
            "Rute=" + routeId + "; representant ElementId=" + representative.Element.Id.Value
                + "; UniqueId=" + representative.Element.UniqueId + "; merke=" + mark,
            "Medlemmer i markeringen=" + memberPlans.Length.ToString(CultureInfo.InvariantCulture)
                + "; manglende merke/romverdier fylles; eksisterende konflikter blokkerer.",
            "Rødt avviksvarsel i aktivt view=" + colorPlans.Count(plan => plan.HasIssue)
                + "; oppdaterte fargeoverstyringer=" + changedColorCount,
            "Modus=" + (apply ? "utføring" : "forhåndsvisning"),
            "Rapport=" + reportPath,
            "Skriveplan=" + planPath,
            "Register=" + registryPath
        };
        AppendHistory(historyPath, history);
        WritePlan(planPath, memberPlans, routeId);
        WriteReport(reportPath, memberPlans, colorPlans, plannedRoute, workbookPath, registryPath, currentListPath,
            view, apply ? "Forhåndsvisning før utføring" : "Forhåndsvisning");

        if (!apply)
            return "Regel 17 trekkerørsstrekk forhåndsvist: " + memberPlans.Length
                + " markerte medlemmer, " + changedColorCount + " fargeoverstyringer planlagt; rapport "
                + reportPath + "; skriveplan " + planPath + "; gjeldende liste oppdateres bare ved utføring: "
                + currentListPath + ".";

        var originalRegistry = File.Exists(registryPath) ? File.ReadAllText(registryPath, Encoding.UTF8) : null;
        bool registryPersisted = false;
        RegistryBackup? registryBackup = null;
        using var group = new TransactionGroup(document, "Registrer K5B-trekkerørsstrekk og oppdater avviksfarger");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen for trekkerørsstrekket kunne ikke startes.");
        var unexpectedChanges = new HashSet<long>();
        bool modelCommittedAndVerified = false;
        HashSet<long> observedIds = fingerprints.Keys.Append(view.Id.Value).ToHashSet();
        void Changed(object? sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args)
        {
            if (!args.GetDocument().Equals(document)) return;
            foreach (ElementId id in args.GetModifiedElementIds())
                if (!observedIds.Contains(id.Value)) unexpectedChanges.Add(id.Value);
            foreach (ElementId id in args.GetAddedElementIds()) unexpectedChanges.Add(id.Value);
            foreach (ElementId id in args.GetDeletedElementIds()) unexpectedChanges.Add(id.Value);
        }

        void Dialog(object? sender, DialogBoxShowingEventArgs args)
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normalized = new(task.Message.Where(char.IsLetterOrDigit).ToArray());
            normalized = normalized.ToLowerInvariant();
            if (normalized.Contains("tryingtocheckoutalargenumberofelements", StringComparison.Ordinal))
            {
                bool accepted = args.OverrideResult((int)TaskDialogResult.CommandLink1);
                history.Add("WORKSHARING: " + Clean(task.Message[..Math.Min(task.Message.Length, 500)]
                    + "; CommandLink1-accepted=" + accepted.ToString(CultureInfo.InvariantCulture)));
            }
            else if (normalized.Contains("checkout", StringComparison.Ordinal)
                && normalized.Contains("workset", StringComparison.Ordinal))
            {
                history.Add("Uavklart checkout-dialog, ikke overstyrt: "
                    + Clean(task.Message[..Math.Min(task.Message.Length, 500)]));
            }
        }

        ui.DialogBoxShowing += Dialog;
        ui.Application.DocumentChanged += Changed;
        try
        {
            using (var transaction = new Transaction(document, "Sett fasitmerke og manglende romtekst på trekkerørsstrekket"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Strekktransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new RejectFailures(history)));
                foreach (MemberPlan plan in memberPlans)
                {
                    token.ThrowIfCancellationRequested();
                    VerifyStillSelectedRun(ui, document, view, plan, fasit);
                    if (plan.ChangedParameters.Contains(MarkParameter)
                        && !plan.MarkParameter.Set(plan.Values.Mark))
                        throw new InvalidOperationException("FOB_Merkestreng ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                    if (plan.ChangedParameters.Contains(PhysicalMarkParameter)
                        && (plan.PhysicalParameter is null || !plan.PhysicalParameter.Set(plan.Values.Mark)))
                        throw new InvalidOperationException("FOB_FysiskMerke ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                    if (plan.ChangedParameters.Contains(RoomNameParameter)
                        && !plan.RoomNameParameter.Set(plan.Values.RoomName))
                        throw new InvalidOperationException("Romnavn ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                    if (plan.ChangedParameters.Contains(RoomNumberParameter)
                        && !plan.RoomNumberParameter.Set(plan.Values.RoomNumber))
                        throw new InvalidOperationException("dRofus_RoomfunctionNo ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                }

                colorPlans = CreateColorPlans(
                    document, view, colorCandidates, fasit, memberPlans, registry, token);
                UpdateColorOverrideRegistry(plannedRegistry, colorPlans);
                ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);
                changedColorCount = colorPlans.Count(plan => plan.NeedsChange);
                ElementId solidFillPatternId = FindSolidFillPatternId(document);
                foreach (ColorPlan plan in colorPlans.Where(plan => plan.NeedsChange))
                {
                    token.ThrowIfCancellationRequested();
                    ApplyColorPlan(view, plan, solidFillPatternId);
                }
                reconciliation = ReconcileRegisteredRouteSnapshots(document, view, plannedRegistry,
                    colorCandidates, colorPlans, fasit, now, token);
                ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);

                TransactionStatus transactionStatus = transaction.Commit();
                history.Add("Transaksjon=" + transactionStatus);
                if (transactionStatus != TransactionStatus.Committed)
                    throw new InvalidOperationException("Strekktransaksjonen ble ikke committed.");
            }

            VerifyMemberWrites(memberPlans);
            VerifyColorWrites(view, colorPlans);
            foreach (Element element in colorCandidates)
            {
                if (document.GetElement(element.Id) is not Element current
                    || !string.Equals(fingerprints[element.Id.Value],
                        Rule17FillConduitFittingRoomInformation.Fingerprint(
                            current, allowedParameters.GetValueOrDefault(element.Id.Value)),
                        StringComparison.Ordinal)
                    || current.IsHidden(view) != beforeHidden[element.Id.Value])
                    throw new InvalidOperationException("Utilsiktet element-, parameter-, geometri-, connector- eller synlighetsendring på ElementId "
                        + element.Id.Value + ".");
            }
            HashSet<long> afterIds = GetElementIds(document);
            if (!beforeIds.SetEquals(afterIds))
                throw new InvalidOperationException("Revit-elementutvalget ble endret under strekkregistreringen.");
            unexpectedChanges.RemoveWhere(id => IsBenignFollowOnChange(document, new ElementId(id)));
            if (unexpectedChanges.Count > 0)
                throw new InvalidOperationException("Utilsiktede følgeendringer utenfor aktivt trekkerørsview: "
                    + string.Join(",", unexpectedChanges.OrderBy(id => id)) + ".");

            registryBackup = SaveRegistryAtomic(registryPath, plannedRegistry, originalRegistry);
            registryPersisted = true;
            TransactionStatus groupStatus = group.Assimilate();
            history.Add("Transaksjonsgruppe=" + groupStatus);
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Transaksjonsgruppen ble ikke committed.");
            modelCommittedAndVerified = true;

            string[] verifiedRows = memberPlans.Select(plan => DescribeChanges(plan)).ToArray();
            WriteReport(reportPath, memberPlans, colorPlans, plannedRoute, workbookPath, registryPath, currentListPath,
                view, "Utført og etterkontrollert", verifiedRows);
            WriteCurrentRegistryWorkbook(currentListPath, plannedRegistry);
            history.Add("Resultat=registrert og etterkontrollert; nye/oppdaterte rutemedlemmer="
                + memberPlans.Length.ToString(CultureInfo.InvariantCulture));
            history.Add("Fargeoverstyringer endret=" + changedColorCount.ToString(CultureInfo.InvariantCulture));
            history.Add("Avstemming=" + reconciliation.ApprovedRoutes.ToString(CultureInfo.InvariantCulture)
                + " godkjente strekk; " + reconciliation.RoutesNeedingReview.ToString(CultureInfo.InvariantCulture)
                + " krever avklaring; " + reconciliation.RefreshedMembers.ToString(CultureInfo.InvariantCulture)
                + " medlemsstatus oppdatert.");
            history.Add("Gjeldende Excel-liste=" + currentListPath);
            AppendHistory(historyPath, history);
            return "Regel 17 trekkerørsstrekk utført og etterkontrollert: " + memberPlans.Length
                + " markerte medlemmer, " + colorPlans.Count(plan => plan.HasIssue) + " røde avviksvarsler; "
                + reconciliation.ApprovedRoutes.ToString(CultureInfo.InvariantCulture) + " godkjente strekk, "
                + reconciliation.RoutesNeedingReview.ToString(CultureInfo.InvariantCulture) + " krever avklaring; "
                + "rapport " + reportPath + "; register " + registryPath + "; Excel-liste " + currentListPath + ".";
        }
        catch (Exception exception)
        {
            history.Add("FEIL: " + exception);
            TransactionStatus groupState = group.GetStatus();
            if (modelCommittedAndVerified || groupState == TransactionStatus.Committed)
            {
                modelCommittedAndVerified = true;
                history.Add("ETTER COMMIT: Modell og register er committed og modellendringen er etterkontrollert; "
                    + "rapport, Excel-liste eller historikk kunne ikke fullføres.");
                try
                {
                    AppendHistory(historyPath, history);
                }
                catch (Exception logException)
                {
                    throw new AggregateException("Modell og register er committed og etterkontrollert, men "
                        + "rapportering og historikkfeil kunne ikke logges.", exception, logException);
                }
                throw new InvalidOperationException("Modell og register er committed og etterkontrollert, men "
                    + "rapportering feilet. Se tidsstemplet skriveplan " + planPath + ".", exception);
            }
            bool rollbackConfirmed = groupState == TransactionStatus.RolledBack;
            if (groupState == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                history.Add("Rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                {
                    history.Add("ROLLBACK UAVKLART: modelltilstanden ble ikke lest videre; "
                        + "registerbackup=" + (registryBackup?.Path ?? "ingen"));
                    try { AppendHistory(historyPath, history); }
                    catch (Exception logException)
                    {
                        throw new AggregateException("Rollbackstatus er uavklart, og hendelsen kunne ikke logges.",
                            exception, logException);
                    }
                    throw new InvalidOperationException("Rollbackstatus for transaksjonsgruppen er "
                        + rollback + "; modelltilstanden er ikke bekreftet. "
                        + "Registerbackup: " + (registryBackup?.Path ?? "ingen") + ".", exception);
                }
                rollbackConfirmed = true;
            }
            else if (groupState == TransactionStatus.Pending)
            {
                history.Add("TRANSAKSJONSGRUPPE PENDING: modelltilstanden er ikke bekreftet; "
                    + "registerbackup=" + (registryBackup?.Path ?? "ingen"));
                try { AppendHistory(historyPath, history); }
                catch (Exception logException)
                {
                    throw new AggregateException("Transaksjonsgruppen står Pending, og hendelsen kunne ikke logges.",
                        exception, logException);
                }
                throw new InvalidOperationException("Transaksjonsgruppen står Pending; modelltilstanden er ikke bekreftet. "
                    + "Ikke kjør på nytt før Revit-tilstanden er kontrollert. Registerbackup: "
                    + (registryBackup?.Path ?? "ingen") + ".", exception);
            }
            if (!rollbackConfirmed)
                throw new InvalidOperationException("Modellutfallet er ikke bekreftet; registeret ble ikke gjenopprettet. "
                    + "Registerbackup: " + (registryBackup?.Path ?? "ingen") + ".", exception);
            if (registryPersisted)
            {
                try
                {
                    RestoreRegistry(registryPath, registryBackup!, originalRegistry);
                    history.Add("Registeret ble gjenopprettet etter rollback.");
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException("Modellen ble tilbakeført, men registeret kunne ikke gjenopprettes. "
                        + "Bevar registerbackupen " + registryBackup?.Path + ".", exception, restoreException);
                }
            }
            try
            {
                AppendHistory(historyPath, history);
            }
            catch (Exception logException)
            {
                throw new AggregateException("Strekkregistreringen feilet, og historikkloggen kunne heller ikke skrives.",
                    exception, logException);
            }
            throw new InvalidOperationException("Strekkregistreringen feilet; rollback ble bekreftet.", exception);
        }
        finally
        {
            ui.DialogBoxShowing -= Dialog;
            ui.Application.DocumentChanged -= Changed;
        }
    }

    // Legger bare på avviksfarger (rødt/grått) i aktivt view uten markering og uten å endre parameterverdier.
    public string ColorActiveView(UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || ui.ActiveUIDocument?.Document.PathName != ModelPath
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Fargelegging støtter bare den bekreftede BAS FBU-modellen.");
        View view = ui.ActiveUIDocument.ActiveView;
        if (!string.Equals(view.Name, ViewName, StringComparison.Ordinal) || view.IsTemplate
            || view.IsTemporaryHideIsolateActive())
            throw new InvalidOperationException(
                "Fargelegging krever det aktive, ikke-temporære viewet " + ViewName + ".");
        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("Aktivt view eies av en annen bruker; fargene ble ikke endret.");

        string root = ResolveWorkspaceRoot(workspaceRoot);
        IReadOnlyDictionary<int, string> fasit = Rule17ResetUnlistedConduitOccurrenceIds.ReadConfirmedOccurrencePairs(
            Path.Combine(root, "config", WorkbookName), ModelTitle);
        string registryPath = Path.Combine(root, "config", "Rule17ConduitRoutes.json");
        string historyPath = Path.Combine(root, "logs", "history", HistoryName);
        Directory.CreateDirectory(Path.GetDirectoryName(registryPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
        using var registryLock = new FileStream(registryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Rule17ConduitRouteRegistry registry = LoadRegistry(registryPath, document.PathName, view.UniqueId);
        Element[] candidates = new FilteredElementCollector(document, view.Id)
            .WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting }))
            .WhereElementIsNotElementType()
            .Where(element => !element.IsHidden(view))
            .OrderBy(element => element.Id.Value)
            .ToArray();
        ColorPlan[] plans = CreateColorPlans(document, view, candidates, fasit, Array.Empty<MemberPlan>(), registry, token);
        ColorPlan[] changes = plans.Where(plan => plan.NeedsChange).ToArray();
        string summary = "kandidater=" + plans.Length + "; røde=" + plans.Count(plan => plan.HasIssue)
            + "; endres=" + changes.Length + " (rør " + changes.Count(plan => plan.Element.Category?.Id.Value == ConduitCategoryId)
            + ", fittings " + changes.Count(plan => plan.Element.Category?.Id.Value != ConduitCategoryId) + ")";
        if (!apply) return "Regel 17 fargelegging forhåndsvist: " + summary + ".";

        string originalRegistry = File.Exists(registryPath) ? File.ReadAllText(registryPath, Encoding.UTF8) : string.Empty;
        Rule17ConduitRouteRegistry plannedRegistry = CloneRegistry(registry);
        UpdateColorOverrideRegistry(plannedRegistry, plans);
        ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);
        var fingerprints = candidates.ToDictionary(element => element.Id.Value,
            element => Rule17FillConduitFittingRoomInformation.Fingerprint(element, null));
        HashSet<long> beforeIds = GetElementIds(document);
        ElementId solidFillPatternId = FindSolidFillPatternId(document);
        var history = new List<string>
        {
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            "Fargelegging aktivt view=" + view.Name + "; " + summary
        };
        using var group = new TransactionGroup(document, "Regel 17 avviksfarger i aktivt view");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen kunne ikke startes.");
        try
        {
            using (var transaction = new Transaction(document, "Legg på avviksfarger"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Transaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new RejectFailures(history)));
                foreach (ColorPlan plan in changes)
                {
                    token.ThrowIfCancellationRequested();
                    ApplyColorPlan(view, plan, solidFillPatternId);
                }
                TransactionStatus status = transaction.Commit();
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Fargetransaksjonen ble ikke committed: " + status + ".");
            }
            VerifyColorWrites(view, plans);
            foreach (Element element in candidates)
                if (document.GetElement(element.Id) is not Element current
                    || fingerprints[element.Id.Value] != Rule17FillConduitFittingRoomInformation.Fingerprint(current, null))
                    throw new InvalidOperationException("Utilsiktet parameter-/geometriendring på ElementId " + element.Id.Value + ".");
            if (!beforeIds.SetEquals(GetElementIds(document)))
                throw new InvalidOperationException("Elementutvalget ble endret under fargeleggingen.");
            RegistryReconciliation reconciliation = ReconcileRegisteredRouteSnapshots(
                document, view, plannedRegistry, candidates, plans, fasit, DateTimeOffset.Now, token);
            ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);
            SaveRegistryAtomic(registryPath, plannedRegistry, originalRegistry);
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Transaksjonsgruppen ble ikke committed.");
            history.Add("Resultat=utført og etterkontrollert");
            string listStatus;
            try
            {
                WriteCurrentRegistryWorkbook(Path.Combine(root, "config", "Rule17ConduitRoutes.xlsx"), plannedRegistry);
                listStatus = "Excel-liste oppdatert: godkjente strekk="
                    + reconciliation.ApprovedRoutes.ToString(CultureInfo.InvariantCulture)
                    + ", avklaring kreves=" + reconciliation.RoutesNeedingReview.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                listStatus = "Excel-listen ble ikke oppdatert: " + exception.Message;
            }
            history.Add(listStatus);
            AppendHistory(historyPath, history);
            return "Regel 17 fargelegging utført og etterkontrollert: " + summary + "; " + listStatus + ".";
        }
        catch (Exception exception)
        {
            history.Add("FEIL: " + exception.Message);
            if (group.GetStatus() == TransactionStatus.Started) history.Add("Rollback=" + group.RollBack());
            try { AppendHistory(historyPath, history); } catch (IOException) { }
            throw;
        }
    }

    public string SyncRegisteredRoutes(
        UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || ui.ActiveUIDocument?.Document.PathName != ModelPath
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Registersynkronisering støtter bare den bekreftede BAS FBU-modellen.");

        View view = ui.ActiveUIDocument.ActiveView;
        if (!string.Equals(view.Name, ViewName, StringComparison.Ordinal) || view.IsTemplate
            || view.IsTemporaryHideIsolateActive())
            throw new InvalidOperationException(
                "Registersynkronisering krever det aktive, ikke-temporære viewet " + ViewName + ".");
        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("Aktivt view eies av en annen bruker; registersynkronisering ble ikke utført.");

        string root = ResolveWorkspaceRoot(workspaceRoot);
        string workbookPath = Path.Combine(root, "config", WorkbookName);
        IReadOnlyDictionary<int, string> fasit =
            Rule17ResetUnlistedConduitOccurrenceIds.ReadConfirmedOccurrencePairs(workbookPath, ModelTitle);
        IReadOnlySet<string> confirmedMarks = fasit.Values.ToHashSet(StringComparer.Ordinal);
        string registryPath = Path.Combine(root, "config", "Rule17ConduitRoutes.json");
        string currentListPath = Path.Combine(root, "config", "Rule17ConduitRoutes.xlsx");
        string reportDirectory = Path.Combine(root, "logs", "reports");
        string historyPath = Path.Combine(root, "logs", "history", HistoryName);
        Directory.CreateDirectory(Path.GetDirectoryName(registryPath)!);
        Directory.CreateDirectory(reportDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
        using var registryLock = new FileStream(
            registryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Rule17ConduitRouteRegistry registry = LoadRegistry(registryPath, document.PathName, view.UniqueId);
        string? originalRegistry = File.Exists(registryPath) ? File.ReadAllText(registryPath, Encoding.UTF8) : null;
        Element[] candidates = new FilteredElementCollector(document, view.Id)
            .WherePasses(new ElementMulticategoryFilter(
                new[] { BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting }))
            .WhereElementIsNotElementType()
            .Where(element => !element.IsHidden(view))
            .OrderBy(element => element.Id.Value)
            .ToArray();
        var visibleByUniqueId = candidates.ToDictionary(element => element.UniqueId, StringComparer.Ordinal);
        var routePlans = new List<RegisteredRouteSyncPlan>();
        var skipped = new List<string>();
        var beforeIds = GetElementIds(document);

        foreach (Rule17ConduitRoute route in registry.Routes)
        {
            token.ThrowIfCancellationRequested();
            var routeMemberIds = route.Members.Select(member => member.ElementId).ToHashSet();
            foreach (Rule17ConduitRouteMember member in route.Members)
            {
                token.ThrowIfCancellationRequested();
                if (!visibleByUniqueId.TryGetValue(member.UniqueId, out Element? element))
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId + ": ikke synlig i aktivt view");
                    continue;
                }
                if (element.Id.Value != member.ElementId || !IsConduitOrFitting(element)
                    || !TryReadSingleString(element, "FOB_Entreprise", out string enterprise)
                    || !StringComparer.Ordinal.Equals(enterprise, Enterprise)
                    || !TryReadSingleString(element, "Size", out string size)
                    || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId
                        + ": identitet eller K5B/Size-omfang avviker");
                    continue;
                }
                if (!Rule17ConduitRunPolicy.IsFasitConfirmedMark(route.Mark, confirmedMarks))
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId
                        + ": registermerket finnes ikke i gjeldende fasit: " + route.Mark);
                    continue;
                }

                Parameter markParameter;
                Parameter roomNameParameter;
                Parameter roomNumberParameter;
                int occurrenceId;
                try
                {
                    markParameter = GetStringInstanceParameter(element, MarkParameter);
                    roomNameParameter = GetStringInstanceParameter(element, RoomNameParameter);
                    roomNumberParameter = GetStringInstanceParameter(element, RoomNumberParameter);
                    occurrenceId = ReadOccurrenceId(element);
                }
                catch (InvalidOperationException exception)
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId + ": " + exception.Message);
                    continue;
                }

                string currentMark = markParameter.AsString() ?? string.Empty;
                string currentRoomName = roomNameParameter.AsString() ?? string.Empty;
                string currentRoomNumber = roomNumberParameter.AsString() ?? string.Empty;
                Parameter? physicalParameter = TryGetStringInstanceParameter(element, PhysicalMarkParameter);
                string currentPhysical = physicalParameter?.AsString() ?? string.Empty;
                Rule17ConduitRunMemberPlan values = Rule17ConduitRunPolicy.PlanMember(
                    currentMark, currentRoomName, currentRoomNumber,
                    route.Mark, member.RoomName, member.RoomNumber);
                if (HasRoomInformationIssue(element, values.RoomName, values.RoomNumber))
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId
                        + ": registerets romverdier er ugyldige for elementet");
                    continue;
                }

                var changedParameters = new HashSet<string>(StringComparer.Ordinal);
                if (values.WriteMark) changedParameters.Add(MarkParameter);
                if (values.WriteRoomName) changedParameters.Add(RoomNameParameter);
                if (values.WriteRoomNumber) changedParameters.Add(RoomNumberParameter);
                if (changedParameters.Contains(MarkParameter) && markParameter.IsReadOnly
                    || changedParameters.Contains(RoomNameParameter) && roomNameParameter.IsReadOnly
                    || changedParameters.Contains(RoomNumberParameter) && roomNumberParameter.IsReadOnly)
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId + ": et målparameter er skrivebeskyttet");
                    continue;
                }
                if ((values.WriteRoomName || values.WriteRoomNumber) && occurrenceId > 0)
                {
                    IList<Parameter> roomLocks = element.GetParameters(RoomLockParameter);
                    if (roomLocks.Count != 1 || roomLocks[0].StorageType != StorageType.Integer
                        || roomLocks[0].Element.Id != element.Id || roomLocks[0].AsInteger() != 0)
                    {
                        skipped.Add(route.RouteId + "/" + member.ElementId
                            + ": romrelasjonen er låst, mangler eller er ugyldig");
                        continue;
                    }
                }
                if (document.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(document, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    skipped.Add(route.RouteId + "/" + member.ElementId + ": elementet eies av en annen bruker");
                    continue;
                }

                string occurrenceWarning = string.Empty;
                if (occurrenceId > 0
                    && (!fasit.TryGetValue(occurrenceId, out string? occurrenceMark)
                        || !StringComparer.Ordinal.Equals(occurrenceMark, route.Mark)))
                {
                    occurrenceWarning = "Occurrence-ID " + occurrenceId.ToString(CultureInfo.InvariantCulture)
                        + " samsvarer ikke med registermerket; occurrence-ID beholdes uendret.";
                }
                MemberPlan plan = new(element, occurrenceId,
                    StringComparer.Ordinal.Equals(member.UniqueId, route.RepresentativeUniqueId),
                    markParameter, roomNameParameter, roomNumberParameter,
                    physicalParameter, currentMark, currentRoomName, currentRoomNumber,
                    currentPhysical, values, changedParameters);
                routePlans.Add(new RegisteredRouteSyncPlan(route.RouteId, plan,
                    DescribeRegisteredRouteConnections(element, routeMemberIds), occurrenceWarning));
            }
        }

        MemberPlan[] memberPlans = routePlans.Select(plan => plan.Member).ToArray();
        ColorPlan[] colorPlans = CreateColorPlans(
            document, view, candidates, fasit, memberPlans, registry, token);
        int parameterWriteCount = memberPlans.Sum(plan => plan.ChangedParameters.Count);
        int colorChangeCount = colorPlans.Count(plan => plan.NeedsChange);
        DateTimeOffset now = DateTimeOffset.Now;
        string stamp = now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string reportPath = Path.Combine(reportDirectory, "Regel 17 registersynk " + stamp + ".xlsx");
        if (File.Exists(reportPath))
            throw new IOException("Regel 17-registersynkrapport finnes allerede: " + reportPath);

        var history = new List<string>
        {
            now.ToString("O", CultureInfo.InvariantCulture),
            "Modell=" + ModelPath,
            "View=" + view.Name + "; UniqueId=" + view.UniqueId,
            "Handling=SyncRegisteredRoutes; modus=" + (apply ? "utføring" : "forhåndsvisning"),
            "Registrerte, synlige medlemmer=" + memberPlans.Length.ToString(CultureInfo.InvariantCulture)
                + "; parameterverdier som endres=" + parameterWriteCount.ToString(CultureInfo.InvariantCulture)
                + "; fargeoverstyringer som endres=" + colorChangeCount.ToString(CultureInfo.InvariantCulture)
                + "; hoppet over=" + skipped.Count.ToString(CultureInfo.InvariantCulture),
            "Occurrence-ID, FOB_FysiskMerke, connectorer og gruppemedlemskap endres ikke.",
            "Rapport=" + reportPath
        };
        WriteRegisteredRouteSyncReport(reportPath, routePlans, skipped, colorPlans, view, "Forhåndsvisning");
        if (!apply)
        {
            history.Add("Skriveplan opprettet; modellen og registeret er uendret.");
            AppendHistory(historyPath, history);
            return "Regel 17 registersynk forhåndsvist: " + memberPlans.Length + " synlige registrerte medlemmer; "
                + parameterWriteCount + " parameterverdier og " + colorChangeCount
                + " fargeoverstyringer planlagt; hoppet over " + skipped.Count + "; rapport " + reportPath + ".";
        }

        var plannedRegistry = CloneRegistry(registry);
        var allowedParameters = memberPlans.ToDictionary(
            plan => plan.Element.Id.Value, plan => plan.ChangedParameters);
        var fingerprints = candidates.ToDictionary(element => element.Id.Value,
            element => Rule17FillConduitFittingRoomInformation.Fingerprint(
                element, allowedParameters.GetValueOrDefault(element.Id.Value)));
        var beforeHidden = candidates.ToDictionary(element => element.Id.Value, element => element.IsHidden(view));
        ElementId solidFillPatternId = FindSolidFillPatternId(document);
        using var group = new TransactionGroup(document, "Avstem registrerte trekkerørsstrekk mot aktivt view");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen for registersynkronisering kunne ikke startes.");

        var unexpectedChanges = new HashSet<long>();
        HashSet<long> observedIds = fingerprints.Keys.Append(view.Id.Value).ToHashSet();
        void Changed(object? sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args)
        {
            if (!args.GetDocument().Equals(document)) return;
            foreach (ElementId id in args.GetModifiedElementIds())
                if (!observedIds.Contains(id.Value)) unexpectedChanges.Add(id.Value);
            foreach (ElementId id in args.GetAddedElementIds()) unexpectedChanges.Add(id.Value);
            foreach (ElementId id in args.GetDeletedElementIds()) unexpectedChanges.Add(id.Value);
        }
        void Dialog(object? sender, DialogBoxShowingEventArgs args)
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normalized = new(task.Message.Where(char.IsLetterOrDigit).ToArray());
            normalized = normalized.ToLowerInvariant();
            if (normalized.Contains("tryingtocheckoutalargenumberofelements", StringComparison.Ordinal))
            {
                bool accepted = args.OverrideResult((int)TaskDialogResult.CommandLink1);
                history.Add("WORKSHARING: " + Clean(task.Message[..Math.Min(task.Message.Length, 500)]
                    + "; CommandLink1-accepted=" + accepted.ToString(CultureInfo.InvariantCulture)));
            }
        }

        ui.DialogBoxShowing += Dialog;
        ui.Application.DocumentChanged += Changed;
        RegistryBackup? registryBackup = null;
        bool registryPersisted = false;
        bool modelCommittedAndVerified = false;
        try
        {
            using (var transaction = new Transaction(document, "Synkroniser registrerte verdier og farger"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Registersynkroniseringstransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new RejectFailures(history)));
                foreach (RegisteredRouteSyncPlan routePlan in routePlans)
                {
                    token.ThrowIfCancellationRequested();
                    VerifyRegisteredRouteMember(ui, document, view, routePlan.Member);
                    MemberPlan plan = routePlan.Member;
                    if (plan.ChangedParameters.Contains(MarkParameter) && !plan.MarkParameter.Set(plan.Values.Mark))
                        throw new InvalidOperationException("FOB_Merkestreng ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                    if (plan.ChangedParameters.Contains(RoomNameParameter)
                        && !plan.RoomNameParameter.Set(plan.Values.RoomName))
                        throw new InvalidOperationException("Romnavn ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                    if (plan.ChangedParameters.Contains(RoomNumberParameter)
                        && !plan.RoomNumberParameter.Set(plan.Values.RoomNumber))
                        throw new InvalidOperationException("dRofus_RoomfunctionNo ble ikke skrevet på ElementId "
                            + plan.Element.Id.Value + ".");
                }

                colorPlans = CreateColorPlans(document, view, candidates, fasit, memberPlans, registry, token);
                UpdateColorOverrideRegistry(plannedRegistry, colorPlans);
                ElementId currentSolidFillPatternId = FindSolidFillPatternId(document);
                foreach (ColorPlan plan in colorPlans.Where(plan => plan.NeedsChange))
                {
                    token.ThrowIfCancellationRequested();
                    ApplyColorPlan(view, plan, currentSolidFillPatternId);
                }
                ReconcileRegisteredRouteSnapshots(
                    document, view, plannedRegistry, candidates, colorPlans, fasit, now, token);
                ValidateRegistry(plannedRegistry, document.PathName, view.UniqueId);
                TransactionStatus transactionStatus = transaction.Commit();
                history.Add("Transaksjon=" + transactionStatus);
                if (transactionStatus != TransactionStatus.Committed)
                    throw new InvalidOperationException("Registersynkroniseringstransaksjonen ble ikke committed.");
                parameterWriteCount = memberPlans.Sum(plan => plan.ChangedParameters.Count);
                colorChangeCount = colorPlans.Count(plan => plan.NeedsChange);
            }

            VerifyRegisteredRouteMemberWrites(routePlans);
            VerifyColorWrites(view, colorPlans);
            foreach (Element element in candidates)
            {
                if (document.GetElement(element.Id) is not Element current
                    || !StringComparer.Ordinal.Equals(fingerprints[element.Id.Value],
                        Rule17FillConduitFittingRoomInformation.Fingerprint(
                            current, allowedParameters.GetValueOrDefault(element.Id.Value)))
                    || current.IsHidden(view) != beforeHidden[element.Id.Value])
                    throw new InvalidOperationException("Utilsiktet parameter-, geometri-, connector- eller synlighetsendring på ElementId "
                        + element.Id.Value + ".");
            }
            if (!beforeIds.SetEquals(GetElementIds(document)))
                throw new InvalidOperationException("Elementutvalget ble endret under registersynkroniseringen.");
            unexpectedChanges.RemoveWhere(id => IsBenignFollowOnChange(document, new ElementId(id)));
            if (unexpectedChanges.Count > 0)
                throw new InvalidOperationException("Utilsiktede følgeendringer utenfor registersynkroniseringen: "
                    + string.Join(",", unexpectedChanges.OrderBy(id => id)) + ".");

            registryBackup = SaveRegistryAtomic(registryPath, plannedRegistry, originalRegistry);
            registryPersisted = true;
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Transaksjonsgruppen for registersynkronisering ble ikke committed.");
            modelCommittedAndVerified = true;

            RegistryReconciliation completed = GetRegistryReconciliation(plannedRegistry);
            string listStatus;
            try
            {
                WriteCurrentRegistryWorkbook(currentListPath, plannedRegistry);
                listStatus = "Excel-liste oppdatert: " + currentListPath;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                listStatus = "Excel-listen ble ikke oppdatert: " + exception.Message;
            }
            WriteRegisteredRouteSyncReport(reportPath, routePlans, skipped, colorPlans, view,
                "Utført og etterkontrollert");
            history.Add("Resultat=utført og etterkontrollert; parameterverdier endret=" + parameterWriteCount
                + "; fargeoverstyringer endret=" + colorChangeCount
                + "; " + completed.ApprovedRoutes + " godkjente strekk; "
                + completed.RoutesNeedingReview + " krever avklaring.");
            history.Add(listStatus);
            foreach (RegisteredRouteSyncPlan routePlan in routePlans)
                history.Add("ElementId=" + routePlan.Member.Element.Id.Value + "; RouteId=" + routePlan.RouteId
                    + "; endret=" + string.Join(",", routePlan.Member.ChangedParameters.OrderBy(value => value, StringComparer.Ordinal))
                    + "; occurrence=" + routePlan.Member.OccurrenceId
                    + "; connectors=" + routePlan.ConnectorSummary
                    + (routePlan.OccurrenceWarning.Length == 0 ? "" : "; OBS: " + routePlan.OccurrenceWarning));
            foreach (string item in skipped) history.Add("HOPPET OVER: " + item);
            AppendHistory(historyPath, history);
            return "Regel 17 registersynk utført og etterkontrollert: " + memberPlans.Length
                + " synlige registrerte medlemmer; parameterverdier endret=" + parameterWriteCount
                + "; fargeoverstyringer endret=" + colorChangeCount
                + "; hoppet over=" + skipped.Count + "; " + completed.ApprovedRoutes
                + " godkjente strekk, " + completed.RoutesNeedingReview + " krever avklaring; "
                + listStatus + "; rapport " + reportPath + ".";
        }
        catch (Exception exception)
        {
            history.Add("FEIL: " + exception);
            TransactionStatus groupState = group.GetStatus();
            if (modelCommittedAndVerified || groupState == TransactionStatus.Committed)
            {
                history.Add("ETTER COMMIT: Modell og register er committed og etterkontrollert; rapportering feilet.");
                try { AppendHistory(historyPath, history); }
                catch (Exception logException)
                {
                    throw new AggregateException("Modell og register er committed, men rapportering og historikk feilet.",
                        exception, logException);
                }
                throw new InvalidOperationException(
                    "Modell og register er committed og etterkontrollert, men rapporteringen feilet.", exception);
            }
            if (groupState == TransactionStatus.Pending)
            {
                history.Add("TRANSAKSJONSGRUPPE PENDING: modelltilstanden er ikke bekreftet; registerbackup="
                    + (registryBackup?.Path ?? "ingen"));
                try { AppendHistory(historyPath, history); }
                catch (Exception logException)
                {
                    throw new AggregateException("Transaksjonsgruppen står Pending, og hendelsen kunne ikke logges.",
                        exception, logException);
                }
                throw new InvalidOperationException("Transaksjonsgruppen står Pending; modelltilstanden er ikke bekreftet. "
                    + "Ikke kjør på nytt før Revit-tilstanden er kontrollert.", exception);
            }
            bool rollbackConfirmed = groupState == TransactionStatus.RolledBack;
            if (groupState == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                history.Add("Rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Rollbackstatus er " + rollback
                        + "; modelltilstanden er ikke bekreftet.", exception);
                rollbackConfirmed = true;
            }
            if (!rollbackConfirmed)
                throw new InvalidOperationException("Modellutfallet er ikke bekreftet; registeret ble ikke gjenopprettet.",
                    exception);
            if (registryPersisted)
            {
                try
                {
                    RestoreRegistry(registryPath, registryBackup!, originalRegistry);
                    history.Add("Registeret ble gjenopprettet etter rollback.");
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException("Modellen ble tilbakeført, men registeret kunne ikke gjenopprettes. "
                        + "Bevar registerbackupen " + registryBackup?.Path + ".", exception, restoreException);
                }
            }
            try { AppendHistory(historyPath, history); }
            catch (Exception logException)
            {
                throw new AggregateException("Registersynkronisering feilet og historikken kunne ikke skrives.",
                    exception, logException);
            }
            throw new InvalidOperationException("Registersynkronisering feilet; rollback ble bekreftet.", exception);
        }
        finally
        {
            ui.DialogBoxShowing -= Dialog;
            ui.Application.DocumentChanged -= Changed;
        }
    }

    // Setter FOB_FysiskMerke lik FOB_Merkestreng for synlige K5B-rør og fittings i aktivt view når merkestrengen er et fasitmerke.
    public string SyncPhysicalMark(UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || ui.ActiveUIDocument?.Document.PathName != ModelPath
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Synkronisering av fysisk merke støtter bare den bekreftede BAS FBU-modellen.");
        View view = ui.ActiveUIDocument.ActiveView;
        if (!string.Equals(view.Name, ViewName, StringComparison.Ordinal) || view.IsTemplate
            || view.IsTemporaryHideIsolateActive())
            throw new InvalidOperationException("Handlingen krever det aktive, ikke-temporære viewet " + ViewName + ".");

        string root = ResolveWorkspaceRoot(workspaceRoot);
        IReadOnlyDictionary<int, string> fasit = Rule17ResetUnlistedConduitOccurrenceIds.ReadConfirmedOccurrencePairs(
            Path.Combine(root, "config", WorkbookName), ModelTitle);
        IReadOnlySet<string> confirmedMarks = fasit.Values.ToHashSet(StringComparer.Ordinal);
        string historyPath = Path.Combine(root, "logs", "history", HistoryName);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);

        var targets = new List<(Element Element, Parameter Parameter, string Before, string Mark)>();
        int alreadyEqual = 0;
        var skipped = new List<string>();
        foreach (Element element in new FilteredElementCollector(document, view.Id)
            .WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting }))
            .WhereElementIsNotElementType()
            .Where(element => !element.IsHidden(view))
            .OrderBy(element => element.Id.Value))
        {
            token.ThrowIfCancellationRequested();
            if (!TryReadSingleString(element, "FOB_Entreprise", out string enterprise)
                || !StringComparer.Ordinal.Equals(enterprise, Enterprise)
                || !TryReadSingleString(element, "Size", out string size)
                || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
                continue;
            if (!TryReadSingleString(element, MarkParameter, out string mark)
                || element.GetParameters(PhysicalMarkParameter) is not { Count: 1 } physical
                || physical[0].StorageType != StorageType.String || physical[0].Element.Id != element.Id)
            {
                skipped.Add(element.Id.Value + ": merkestreng eller FOB_FysiskMerke mangler/er ugyldig");
                continue;
            }
            string before = physical[0].AsString() ?? string.Empty;
            if (StringComparer.Ordinal.Equals(before, mark)) { alreadyEqual++; continue; }
            if (!confirmedMarks.Contains(mark))
            {
                skipped.Add(element.Id.Value + ": merkestrengen '" + mark + "' finnes ikke i fasiten");
                continue;
            }
            if (physical[0].IsReadOnly)
            {
                skipped.Add(element.Id.Value + ": FOB_FysiskMerke er skrivebeskyttet");
                continue;
            }
            targets.Add((element, physical[0], before, mark));
        }

        string summary = "kandidater=" + targets.Count + "; allerede lik=" + alreadyEqual + "; hoppet over=" + skipped.Count
            + (skipped.Count > 0 ? " [" + string.Join("; ", skipped.Take(20)) + "]" : "");
        if (!apply || targets.Count == 0) return "Regel 17 synk fysisk merke forhåndsvist: " + summary + ".";

        if (document.IsWorkshared)
            foreach (var target in targets)
                if (WorksharingUtils.GetCheckoutStatus(document, target.Element.Id) == CheckoutStatus.OwnedByOtherUser)
                    throw new InvalidOperationException("ElementId " + target.Element.Id.Value + " eies av en annen bruker; ingenting ble skrevet.");

        var allowed = new HashSet<string>(new[] { PhysicalMarkParameter }, StringComparer.Ordinal);
        var fingerprints = targets.ToDictionary(target => target.Element.Id.Value,
            target => Rule17FillConduitFittingRoomInformation.Fingerprint(target.Element, allowed));
        HashSet<long> beforeIds = GetElementIds(document);
        var history = new List<string>
        {
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            "Synk FOB_FysiskMerke=FOB_Merkestreng i " + view.Name + "; " + summary
        };
        using var group = new TransactionGroup(document, "Regel 17 synkroniser FOB_FysiskMerke");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen kunne ikke startes.");
        try
        {
            foreach (var batch in targets.Chunk(25))
            {
                token.ThrowIfCancellationRequested();
                using var transaction = new Transaction(document, "Sett FOB_FysiskMerke");
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Transaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new RejectFailures(history)));
                foreach (var target in batch)
                {
                    if (!StringComparer.Ordinal.Equals(target.Parameter.AsString() ?? string.Empty, target.Before)
                        || !target.Parameter.Set(target.Mark))
                        throw new InvalidOperationException("FOB_FysiskMerke ble ikke skrevet på ElementId " + target.Element.Id.Value + ".");
                }
                TransactionStatus status = transaction.Commit();
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Batch-commit ikke bekreftet: " + status + ".");
            }
            foreach (var target in targets)
            {
                Element current = document.GetElement(target.Element.Id)
                    ?? throw new InvalidOperationException("Elementet mangler etter skriving: " + target.Element.Id.Value + ".");
                if (!TryReadSingleString(current, PhysicalMarkParameter, out string after)
                    || !StringComparer.Ordinal.Equals(after, target.Mark)
                    || !TryReadSingleString(current, MarkParameter, out string markAfter)
                    || !StringComparer.Ordinal.Equals(markAfter, target.Mark)
                    || fingerprints[target.Element.Id.Value] != Rule17FillConduitFittingRoomInformation.Fingerprint(current, allowed))
                    throw new InvalidOperationException("Etterkontroll feilet på ElementId " + target.Element.Id.Value + ".");
            }
            if (!beforeIds.SetEquals(GetElementIds(document)))
                throw new InvalidOperationException("Elementutvalget ble endret under synkroniseringen.");
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Transaksjonsgruppen ble ikke committed.");
            history.Add("Resultat=utført og etterkontrollert; endret=" + targets.Count
                + "; ElementId=" + string.Join(",", targets.Select(target => target.Element.Id.Value)));
            AppendHistory(historyPath, history);
            return "Regel 17 synk fysisk merke utført og etterkontrollert: " + summary + "; endret " + targets.Count + ".";
        }
        catch (Exception exception)
        {
            history.Add("FEIL: " + exception.Message);
            if (group.GetStatus() == TransactionStatus.Started) history.Add("Rollback=" + group.RollBack());
            try { AppendHistory(historyPath, history); } catch (IOException) { }
            throw;
        }
    }

    private static bool IsBenignFollowOnChange(Document document, ElementId id)
    {
        Element? element = document.GetElement(id);
        if (element is null) return false;
        if (element is View view)
            return view.ViewType == ViewType.ProjectBrowser || view.ViewType == ViewType.SystemBrowser;
        long category = element.Category?.Id.Value ?? 0;
        if (category == (long)BuiltInCategory.OST_ConduitCenterLine
            || category == (long)BuiltInCategory.OST_ConduitFittingCenterLine)
            return true;
        // Revit-intern datalagring uten kategori på Project Info-worksettet endres ved ethvert muterende arbeid.
        return element.GetType() == typeof(Element) && element.Category is null
            && document.IsWorkshared
            && document.GetWorksetTable().GetWorkset(element.WorksetId).Name == "Project Info";
    }

    private static bool IsConduitOrFitting(Element element) =>
        element.Category?.Id.Value is long category
        && (category == ConduitCategoryId || category == (long)BuiltInCategory.OST_ConduitFitting);

    private sealed record SelectedConduit(
        Element Element,
        string Enterprise,
        string Size,
        int OccurrenceId,
        string Mark,
        string RoomName,
        string RoomNumber,
        string Physical,
        Parameter MarkParameter,
        Parameter RoomNameParameter,
        Parameter RoomNumberParameter,
        Parameter PhysicalParameter);

    private static SelectedConduit ReadSelectedConduit(Element element)
    {
        string enterprise = ReadStringParameter(element, "FOB_Entreprise", required: true);
        string size = ReadStringParameter(element, "Size", required: true);
        int occurrenceId = ReadOccurrenceId(element);
        Parameter markParameter = GetStringInstanceParameter(element, MarkParameter);
        Parameter roomNameParameter = GetStringInstanceParameter(element, RoomNameParameter);
        Parameter roomNumberParameter = GetStringInstanceParameter(element, RoomNumberParameter);
        Parameter physicalParameter = GetStringInstanceParameter(element, PhysicalMarkParameter);
        return new SelectedConduit(element, enterprise, size, occurrenceId,
            markParameter.AsString() ?? string.Empty,
            roomNameParameter.AsString() ?? string.Empty,
            roomNumberParameter.AsString() ?? string.Empty,
            physicalParameter.AsString() ?? string.Empty,
            markParameter, roomNameParameter, roomNumberParameter, physicalParameter);
    }

    private static Parameter GetStringInstanceParameter(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.String
            || parameters[0].Element.Id != element.Id)
            throw new InvalidOperationException(name + " mangler, er duplisert, feiltypet eller ikke en instansparameter på ElementId "
                + element.Id.Value + ".");
        return parameters[0];
    }

    private static Parameter? TryGetStringInstanceParameter(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
            && parameters[0].Element.Id == element.Id
            ? parameters[0] : null;
    }

    private static string ReadStringParameter(Element element, string name, bool required)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        if (parameters.Count == 0 && !required) return string.Empty;
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.String
            || parameters[0].Element.Id != element.Id)
            throw new InvalidOperationException(name + " mangler, er duplisert, feiltypet eller ikke en instansparameter på ElementId "
                + element.Id.Value + ".");
        return parameters[0].AsString() ?? string.Empty;
    }

    private static int ReadOccurrenceId(Element element)
    {
        IList<Parameter> parameters = element.GetParameters(OccurrenceParameter);
        if (parameters.Count == 0) return 0;
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.Integer
            || parameters[0].Element.Id != element.Id)
            throw new InvalidOperationException(OccurrenceParameter + " er duplisert, feiltypet eller ikke en instansparameter på ElementId "
                + element.Id.Value + ".");
        int id = parameters[0].AsInteger();
        if (id < 0)
            throw new InvalidOperationException(OccurrenceParameter + " er negativ på ElementId " + element.Id.Value + ".");
        return id;
    }

    private static Rule17ConduitRoute? FindOverlappingRoute(
        Rule17ConduitRouteRegistry registry, IReadOnlySet<string> selectedUniqueIds)
    {
        Rule17ConduitRoute[] matches = registry.Routes
            .Where(route => route.Members.Any(member => selectedUniqueIds.Contains(member.UniqueId)))
            .ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException("Markeringen overlapper flere registrerte trekkerørsstrekk.");
        return matches.SingleOrDefault();
    }

    private static void ValidateExistingRoute(Document document, Rule17ConduitRoute route)
    {
        foreach (Rule17ConduitRouteMember member in route.Members)
        {
            Element element = document.GetElement(member.UniqueId)
                ?? throw new InvalidOperationException("Et tidligere registrert strekkmedlem finnes ikke lenger: "
                    + member.ElementId + ".");
            if (element.Id.Value != member.ElementId || !IsConduitOrFitting(element)
                || ReadStringParameter(element, "FOB_Entreprise", required: true) != Enterprise
                || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(ReadStringParameter(element, "Size", required: true)))
                throw new InvalidOperationException("Et tidligere registrert strekkmedlem har endret identitet eller omfang: "
                    + member.ElementId + ".");
        }
    }

    private static Rule17ConduitRoute CreateUpdatedRoute(Rule17ConduitRoute? existing, string routeId,
        SelectedConduit representative, string mark, IReadOnlyList<MemberPlan> memberPlans, DateTimeOffset now)
    {
        Rule17ConduitRoute route = existing is null
            ? new Rule17ConduitRoute
            {
                RouteId = routeId,
                RepresentativeUniqueId = representative.Element.UniqueId,
                Mark = mark,
                RegisteredAt = now
            }
            : CloneRoute(existing);
        if (!StringComparer.Ordinal.Equals(route.RepresentativeUniqueId, representative.Element.UniqueId)
            || !StringComparer.Ordinal.Equals(route.Mark, mark))
            throw new InvalidOperationException("Markeringen samsvarer ikke med representanten for det eksisterende strekket.");

        foreach (MemberPlan plan in memberPlans)
        {
            if (route.Members.Any(member => StringComparer.Ordinal.Equals(member.UniqueId, plan.Element.UniqueId)))
                continue;
            route.Members.Add(new Rule17ConduitRouteMember
            {
                ElementId = plan.Element.Id.Value,
                UniqueId = plan.Element.UniqueId,
                OccurrenceId = plan.OccurrenceId,
                Mark = plan.Values.Mark,
                RoomName = plan.Values.RoomName,
                RoomNumber = plan.Values.RoomNumber
            });
        }
        route.LastUpdatedAt = now;
        return route;
    }

    private static void UpsertRoute(Rule17ConduitRouteRegistry registry, Rule17ConduitRoute route)
    {
        int index = registry.Routes.FindIndex(existing =>
            StringComparer.Ordinal.Equals(existing.RouteId, route.RouteId));
        if (index < 0) registry.Routes.Add(route);
        else registry.Routes[index] = route;
        ValidateRegistry(registry, registry.ModelPath, registry.ViewUniqueId);
    }

    private static void UpdateColorOverrideRegistry(
        Rule17ConduitRouteRegistry registry, IEnumerable<ColorPlan> plans)
    {
        ColorPlan[] affected = plans.ToArray();
        var affectedIds = affected.Select(plan => plan.Element.UniqueId).ToHashSet(StringComparer.Ordinal);
        var updated = registry.ColorOverrides
            .Where(item => !affectedIds.Contains(item.UniqueId))
            .ToList();
        updated.AddRange(affected.Where(plan => plan.Ownership is not null).Select(plan => plan.Ownership!));
        registry.ColorOverrides = updated;
    }

    private static RegistryReconciliation ReconcileRegisteredRouteSnapshots(
        Document document, View view, Rule17ConduitRouteRegistry registry,
        IEnumerable<Element> visibleElements, IReadOnlyList<ColorPlan> colorPlans,
        IReadOnlyDictionary<int, string> fasit, DateTimeOffset checkedAt, CancellationToken token)
    {
        var visibleByUniqueId = visibleElements.ToDictionary(element => element.UniqueId, StringComparer.Ordinal);
        var plansByUniqueId = colorPlans.ToDictionary(plan => plan.Element.UniqueId, StringComparer.Ordinal);
        IReadOnlySet<string> confirmedMarks = fasit.Values.ToHashSet(StringComparer.Ordinal);
        int refreshedMembers = 0;

        foreach (Rule17ConduitRoute route in registry.Routes)
        {
            token.ThrowIfCancellationRequested();
            var observed = new Dictionary<string, (Rule17ConduitRouteMember Member, Element Element, string Mark,
                string RoomName, string RoomNumber, int OccurrenceId, bool RoomIssue)>(StringComparer.Ordinal);
            bool routeChanged = false;

            foreach (Rule17ConduitRouteMember member in route.Members)
            {
                token.ThrowIfCancellationRequested();
                if (!visibleByUniqueId.TryGetValue(member.UniqueId, out Element? element))
                {
                    if (member.ActiveViewStatus != "Ikke kontrollert: ikke synlig i aktivt view"
                        || member.ActiveViewColor != "Ikke synlig")
                    {
                        member.ActiveViewStatus = "Ikke kontrollert: ikke synlig i aktivt view";
                        member.ActiveViewColor = "Ikke synlig";
                        routeChanged = true;
                        refreshedMembers++;
                    }
                    continue;
                }

                if (element.Id.Value != member.ElementId || !IsConduitOrFitting(element)
                    || !TryReadSingleString(element, "FOB_Entreprise", out string enterprise)
                    || !StringComparer.Ordinal.Equals(enterprise, Enterprise)
                    || !TryReadSingleString(element, "Size", out string size)
                    || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
                {
                    SetUnreconciledMember(member, "Uavklart: elementets identitet eller K5B/Size-omfang avviker.",
                        "Uavklart", checkedAt);
                    routeChanged = true;
                    refreshedMembers++;
                    continue;
                }

                IList<Parameter> occurrenceParameters = element.GetParameters(OccurrenceParameter);
                bool occurrenceReadable = occurrenceParameters.Count == 0
                    || occurrenceParameters.Count == 1
                    && occurrenceParameters[0].StorageType == StorageType.Integer
                    && occurrenceParameters[0].Element.Id == element.Id
                    && occurrenceParameters[0].AsInteger() >= 0;
                int occurrenceId = occurrenceParameters.Count == 0 ? 0
                    : occurrenceReadable ? occurrenceParameters[0].AsInteger() : 0;
                bool markReadable = TryReadSingleString(element, MarkParameter, out string mark);
                bool roomNameReadable = TryReadSingleString(element, RoomNameParameter, out string roomName);
                bool roomNumberReadable = TryReadSingleString(element, RoomNumberParameter, out string roomNumber);
                if (!occurrenceReadable || !markReadable || !roomNameReadable || !roomNumberReadable)
                {
                    SetUnreconciledMember(member,
                        "Uavklart: forekomst-ID, merkestreng eller romparameter mangler/er ugyldig.",
                        DescribeViewColor(view, element), checkedAt);
                    routeChanged = true;
                    refreshedMembers++;
                    continue;
                }

                string color = DescribeViewColor(view, element);
                bool roomIssue = HasRoomInformationIssue(element);
                observed[member.UniqueId] = (member, element, mark, roomName, roomNumber, occurrenceId, roomIssue);
                if (member.ActiveViewOccurrenceId != occurrenceId
                    || !StringComparer.Ordinal.Equals(member.ActiveViewMark, mark)
                    || !StringComparer.Ordinal.Equals(member.ActiveViewRoomName, roomName)
                    || !StringComparer.Ordinal.Equals(member.ActiveViewRoomNumber, roomNumber)
                    || !StringComparer.Ordinal.Equals(member.ActiveViewColor, color))
                    routeChanged = true;
                member.ActiveViewOccurrenceId = occurrenceId;
                member.ActiveViewMark = mark;
                member.ActiveViewRoomName = roomName;
                member.ActiveViewRoomNumber = roomNumber;
                member.ActiveViewColor = color;
                member.ActiveViewCheckedAt = checkedAt;
                refreshedMembers++;
            }

            foreach (var item in observed.Values)
            {
                item.Member.ActiveViewStatus = Rule17ConduitRunPolicy.GetActiveViewRouteStatus(
                    markMatchesRoute: StringComparer.Ordinal.Equals(item.Mark, route.Mark),
                    markConfirmed: Rule17ConduitRunPolicy.IsFasitConfirmedMark(item.Mark, confirmedMarks),
                    roomIssue: item.RoomIssue);
                item.Member.ActiveViewCheckedAt = checkedAt;
            }

            if (routeChanged) route.LastUpdatedAt = checkedAt;
        }

        int approvedRoutes = registry.Routes.Count(route =>
            route.Members.All(member => StringComparer.Ordinal.Equals(member.ActiveViewStatus, "Godkjent")));
        return new RegistryReconciliation(approvedRoutes, registry.Routes.Count - approvedRoutes, refreshedMembers);
    }

    private static void SetUnreconciledMember(
        Rule17ConduitRouteMember member, string status, string color, DateTimeOffset checkedAt)
    {
        member.ActiveViewStatus = status;
        member.ActiveViewColor = color;
        member.ActiveViewCheckedAt = checkedAt;
    }

    private static RegistryReconciliation GetRegistryReconciliation(Rule17ConduitRouteRegistry registry)
    {
        int approved = registry.Routes.Count(route =>
            route.Members.All(member => StringComparer.Ordinal.Equals(member.ActiveViewStatus, "Godkjent")));
        return new RegistryReconciliation(approved, registry.Routes.Count - approved,
            registry.Routes.Sum(route => route.Members.Count));
    }

    private static string DescribeRegisteredRouteConnections(Element element, IReadOnlySet<long> routeMemberIds)
    {
        ConnectorManager? manager = element is MEPCurve curve ? curve.ConnectorManager
            : element is FamilyInstance instance ? instance.MEPModel?.ConnectorManager : null;
        if (manager is null) return "ConnectorManager mangler";

        var routeConnections = new SortedSet<long>();
        var otherConnections = new SortedSet<long>();
        foreach (Connector connector in manager.Connectors)
        {
            if (connector.ConnectorType != ConnectorType.End) continue;
            foreach (Connector connected in connector.AllRefs)
            {
                if (connected.Owner.Id.Value == element.Id.Value
                    || connected.ConnectorType != ConnectorType.End
                    || !connector.IsConnectedTo(connected)
                    || !connected.IsConnectedTo(connector))
                    continue;
                long connectedId = connected.Owner.Id.Value;
                if (routeMemberIds.Contains(connectedId)) routeConnections.Add(connectedId);
                else otherConnections.Add(connectedId);
            }
        }

        return "gjensidig registrert=" + string.Join(",", routeConnections)
            + "; gjensidig annet=" + string.Join(",", otherConnections);
    }

    private static void WriteRegisteredRouteSyncReport(
        string path,
        IReadOnlyList<RegisteredRouteSyncPlan> routePlans,
        IReadOnlyList<string> skipped,
        IReadOnlyList<ColorPlan> colorPlans,
        View view,
        string mode)
    {
        string[] syncHeaders =
        {
            "Status", "RouteId", "ElementId", "UniqueId", "Occurrence-ID før/etter",
            "FOB_Merkestreng før", "FOB_Merkestreng etter", "Romnavn før", "Romnavn etter",
            "dRofus_RoomfunctionNo før", "dRofus_RoomfunctionNo etter", "Endringer",
            "Connectorforbindelser", "Occurrence-merknad"
        };
        List<string[]> memberRows = routePlans.Select(routePlan =>
        {
            MemberPlan plan = routePlan.Member;
            return new[]
            {
                mode == "Utført og etterkontrollert" ? "VERIFIED" : "PLANNED",
                routePlan.RouteId,
                plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture),
                plan.Element.UniqueId,
                plan.OccurrenceId.ToString(CultureInfo.InvariantCulture),
                plan.BeforeMark,
                plan.Values.Mark,
                plan.BeforeRoomName,
                plan.Values.RoomName,
                plan.BeforeRoomNumber,
                plan.Values.RoomNumber,
                string.Join(", ", plan.ChangedParameters.OrderBy(value => value, StringComparer.Ordinal)),
                routePlan.ConnectorSummary,
                routePlan.OccurrenceWarning
            };
        }).ToList();

        string[] skippedHeaders = { "Hoppet over" };
        List<string[]> skippedRows = skipped.Select(item => new[] { item }).ToList();
        Dictionary<long, MemberPlan> plannedMembers = routePlans.ToDictionary(
            routePlan => routePlan.Member.Element.Id.Value, routePlan => routePlan.Member);
        List<string[]> colorRows = colorPlans.Select(plan =>
        {
            plannedMembers.TryGetValue(plan.Element.Id.Value, out MemberPlan? memberPlan);
            string mark = memberPlan?.Values.Mark
                ?? (TryReadSingleString(plan.Element, MarkParameter, out string currentMark) ? currentMark : "");
            string roomName = memberPlan?.Values.RoomName ?? ReadValueForReport(plan.Element, RoomNameParameter);
            string roomNumber = memberPlan?.Values.RoomNumber ?? ReadValueForReport(plan.Element, RoomNumberParameter);
            return new[]
            {
                plan.HasIssue ? "RØD" : "OK",
                plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture),
                plan.Element.UniqueId,
                TryReadSingleInteger(plan.Element, OccurrenceParameter)?.ToString(CultureInfo.InvariantCulture) ?? "",
                mark,
                roomName,
                roomNumber,
                plan.Issue
            };
        }).ToList();
        var summary = new List<string[]>
        {
            new[] { "Modus", mode },
            new[] { "View", view.Name },
            new[] { "View UniqueId", view.UniqueId },
            new[] { "Registrerte medlemmer planlagt", routePlans.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Hoppet over", skipped.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Fargeplaner", colorPlans.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Elementer med fargeavvik", colorPlans.Count(plan => plan.HasIssue).ToString(CultureInfo.InvariantCulture) },
            new[] { "Fargeoverstyringer som endres", colorPlans.Count(plan => plan.NeedsChange).ToString(CultureInfo.InvariantCulture) },
            new[] { "Forekomst-ID", "Beholdes uendret; avvik vises i medlemsarket." },
            new[] { "Connectorer", "Bare fysisk tilkobling bekreftet gjensidig er rapportert; ingen forbindelser endres." }
        };
        ExcelListReportWriter.Write(path, new[]
        {
            new ExcelListReportWriter.WorksheetData("Medlemmer", syncHeaders, memberRows),
            new ExcelListReportWriter.WorksheetData("Hoppet over", skippedHeaders, skippedRows),
            new ExcelListReportWriter.WorksheetData("Fargeplan", ColorHeaders, colorRows),
            new ExcelListReportWriter.WorksheetData("Sammendrag", SummaryHeaders, summary)
        }, overwriteExisting: File.Exists(path));
    }

    private static string DescribeViewColor(View view, Element element)
    {
        using OverrideGraphicSettings overrides = view.GetElementOverrides(element.Id);
        Color line = overrides.ProjectionLineColor;
        Color fill = overrides.SurfaceForegroundPatternColor;
        if (IsSameColor(line, AlertRed) && IsSameColor(fill, AlertRed)) return "Rød";
        if (IsSameColor(line, OkGray) && IsSameColor(fill, OkGray)) return "Grå";
        if (!line.IsValid && !fill.IsValid) return "Ingen overstyring";
        return "Annen/ufullstendig overstyring";
    }

    private static ColorPlan[] CreateColorPlans(Document document, View view, IEnumerable<Element> visibleConduits,
        IReadOnlyDictionary<int, string> fasit, IReadOnlyList<MemberPlan> memberPlans,
        Rule17ConduitRouteRegistry registry, CancellationToken token)
    {
        var result = new List<ColorPlan>();
        ElementId solidFillPatternId = FindSolidFillPatternId(document);
        IReadOnlySet<string> confirmedMarks = fasit.Values.ToHashSet(StringComparer.Ordinal);
        Dictionary<string, Rule17ColorOverride> savedOverrides = registry.ColorOverrides
            .ToDictionary(item => item.UniqueId, StringComparer.Ordinal);
        var plannedById = memberPlans.ToDictionary(plan => plan.Element.Id.Value);
        foreach (Element element in visibleConduits)
        {
            token.ThrowIfCancellationRequested();
            if (!TryReadSingleString(element, "FOB_Entreprise", out string enterprise)
                || !StringComparer.Ordinal.Equals(enterprise, Enterprise)
                || !TryReadSingleString(element, "Size", out string size)
                || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
                continue;

            bool hasPlannedValues = plannedById.TryGetValue(element.Id.Value, out MemberPlan? selectedPlan);
            bool markReadable = hasPlannedValues || TryReadSingleString(element, MarkParameter, out _);
            string mark = hasPlannedValues ? selectedPlan!.Values.Mark
                : TryReadSingleString(element, MarkParameter, out string currentMark) ? currentMark : string.Empty;
            bool markConfirmed = markReadable && Rule17ConduitRunPolicy.IsFasitConfirmedMark(mark, confirmedMarks);
            bool roomIssue = hasPlannedValues
                ? HasRoomInformationIssue(element, selectedPlan!.Values.RoomName, selectedPlan.Values.RoomNumber)
                : HasRoomInformationIssue(element);
            bool issue = !markConfirmed || roomIssue;
            string reason = string.Join("; ", new[]
            {
                markConfirmed ? string.Empty : "merkestrengen finnes ikke i fasitlisten",
                roomIssue ? "rominformasjon mangler eller er ugyldig" : string.Empty
            }.Where(value => value.Length > 0));

            using OverrideGraphicSettings current = view.GetElementOverrides(element.Id);
            bool isAlertOverride = IsRule17AlertOverride(current);
            bool hasSavedOverride = savedOverrides.TryGetValue(element.UniqueId, out Rule17ColorOverride? saved);
            bool wantsGrey = !issue && (hasPlannedValues || isAlertOverride);
            bool needsChange = issue ? !IsFullOverride(current, solidFillPatternId, AlertRed)
                : wantsGrey && !IsFullOverride(current, solidFillPatternId, OkGray);
            Rule17ColorOverride? ownership = null;
            if ((issue || wantsGrey) && !isAlertOverride)
                ownership = CaptureColorOverride(element.UniqueId, current);
            else if ((issue || wantsGrey) && hasSavedOverride)
                ownership = saved;
            result.Add(new ColorPlan(element, issue, reason, needsChange, ownership, wantsGrey));
        }
        return result.ToArray();
    }

    private static ElementId FindSolidFillPatternId(Document document) =>
        new FilteredElementCollector(document)
            .OfClass(typeof(FillPatternElement))
            .Cast<FillPatternElement>()
            .FirstOrDefault(pattern => pattern.GetFillPattern().IsSolidFill)?.Id
        ?? throw new InvalidOperationException("Fant ikke solid fyllmønster for avviksfargen.");

    private static bool IsFullOverride(OverrideGraphicSettings settings, ElementId solidFillPatternId, Color color) =>
        IsSameColor(settings.ProjectionLineColor, color)
        && IsSameColor(settings.SurfaceForegroundPatternColor, color)
        && settings.SurfaceForegroundPatternId == solidFillPatternId;

    private static void ApplyColorPlan(View view, ColorPlan plan, ElementId solidFillPatternId)
    {
        using OverrideGraphicSettings current = view.GetElementOverrides(plan.Element.Id);
        using var updated = new OverrideGraphicSettings(current);
        Color color = plan.HasIssue ? AlertRed : OkGray;
        updated.SetProjectionLineColor(color);
        updated.SetSurfaceForegroundPatternId(solidFillPatternId)
            .SetSurfaceForegroundPatternColor(color)
            .SetSurfaceForegroundPatternVisible(true);
        view.SetElementOverrides(plan.Element.Id, updated);
    }

    private static Rule17ColorOverride CaptureColorOverride(string uniqueId, OverrideGraphicSettings settings)
    {
        Color line = settings.ProjectionLineColor;
        Color surface = settings.SurfaceForegroundPatternColor;
        return new Rule17ColorOverride
        {
            UniqueId = uniqueId,
            ProjectionLineColorValid = line.IsValid,
            ProjectionLineRed = line.IsValid ? line.Red : 0,
            ProjectionLineGreen = line.IsValid ? line.Green : 0,
            ProjectionLineBlue = line.IsValid ? line.Blue : 0,
            SurfaceColorValid = surface.IsValid,
            SurfaceRed = surface.IsValid ? surface.Red : 0,
            SurfaceGreen = surface.IsValid ? surface.Green : 0,
            SurfaceBlue = surface.IsValid ? surface.Blue : 0,
            SurfacePatternId = settings.SurfaceForegroundPatternId.Value
        };
    }

    private static bool IsRule17AlertOverride(OverrideGraphicSettings settings) =>
        IsSameColor(settings.ProjectionLineColor, AlertRed) || IsSameColor(settings.ProjectionLineColor, OkGray);

    private static void RestoreColorOverride(OverrideGraphicSettings settings, Rule17ColorOverride saved)
    {
        Color line = saved.ProjectionLineColorValid
            ? new Color((byte)saved.ProjectionLineRed, (byte)saved.ProjectionLineGreen, (byte)saved.ProjectionLineBlue)
            : Color.InvalidColorValue;
        Color surface = saved.SurfaceColorValid
            ? new Color((byte)saved.SurfaceRed, (byte)saved.SurfaceGreen, (byte)saved.SurfaceBlue)
            : Color.InvalidColorValue;
        var patternId = new ElementId(saved.SurfacePatternId);
        settings.SetProjectionLineColor(line);
        settings.SetSurfaceForegroundPatternColor(surface);
        settings.SetSurfaceForegroundPatternId(patternId);
        settings.SetSurfaceForegroundPatternVisible(patternId != ElementId.InvalidElementId);
    }

    private static bool MatchesColorOverride(OverrideGraphicSettings settings, Rule17ColorOverride expected)
    {
        Rule17ColorOverride actual = CaptureColorOverride(expected.UniqueId, settings);
        return actual.ProjectionLineColorValid == expected.ProjectionLineColorValid
            && actual.ProjectionLineRed == expected.ProjectionLineRed
            && actual.ProjectionLineGreen == expected.ProjectionLineGreen
            && actual.ProjectionLineBlue == expected.ProjectionLineBlue
            && actual.SurfaceColorValid == expected.SurfaceColorValid
            && actual.SurfaceRed == expected.SurfaceRed
            && actual.SurfaceGreen == expected.SurfaceGreen
            && actual.SurfaceBlue == expected.SurfaceBlue
            && actual.SurfacePatternId == expected.SurfacePatternId;
    }

    private static bool HasRoomInformationIssue(Element element)
    {
        bool requiresPlaceholder = element.GetParameters("FOB_Eksistensstatus") is { Count: 1 } existence
            && existence[0].StorageType == StorageType.String
            && existence[0].Element.Id == element.Id
            && StringComparer.Ordinal.Equals(existence[0].AsString(), "Infoelement");
        var roomNames = element.GetParameters(RoomNameParameter)
            .Select(parameter => (parameter.StorageType.ToString(),
                parameter.StorageType == StorageType.String && parameter.Element.Id == element.Id
                    ? parameter.AsString() : null))
            .ToArray();
        var roomNumbers = element.GetParameters(RoomNumberParameter)
            .Select(parameter => (parameter.StorageType.ToString(),
                parameter.StorageType == StorageType.String && parameter.Element.Id == element.Id
                    ? parameter.AsString() : null))
            .ToArray();
        return Rule14RoomValueValidator.HasRoomInformationIssue(roomNames, roomNumbers, requiresPlaceholder);
    }

    private static bool HasRoomInformationIssue(Element element, string roomName, string roomNumber)
    {
        bool requiresPlaceholder = element.GetParameters("FOB_Eksistensstatus") is { Count: 1 } existence
            && existence[0].StorageType == StorageType.String
            && existence[0].Element.Id == element.Id
            && StringComparer.Ordinal.Equals(existence[0].AsString(), "Infoelement");
        return Rule14RoomValueValidator.HasRoomInformationIssue(
            new[] { ("String", (string?)roomName) },
            new[] { ("String", (string?)roomNumber) },
            requiresPlaceholder);
    }

    private static bool TryReadSingleString(Element element, string name, out string value)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        if (parameters.Count == 1 && parameters[0].StorageType == StorageType.String
            && parameters[0].Element.Id == element.Id)
        {
            value = parameters[0].AsString() ?? string.Empty;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static int? TryReadSingleInteger(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.Integer
            && parameters[0].Element.Id == element.Id
            ? parameters[0].AsInteger() : null;
    }

    private static bool IsSameColor(Color color, Color expected) => color.IsValid
        && color.Red == expected.Red && color.Green == expected.Green && color.Blue == expected.Blue;

    private static void VerifyStillSelectedRun(UIApplication ui, Document document, View view, MemberPlan plan,
        IReadOnlyDictionary<int, string> fasit)
    {
        Element element = plan.Element;
        if (ui.ActiveUIDocument?.ActiveView.Id.Value != view.Id.Value
            || view.IsTemporaryHideIsolateActive()
            || !ui.ActiveUIDocument.Selection.GetElementIds().Contains(element.Id)
            || element.IsHidden(view)
            || document.GetElement(element.Id) is not Element current
            || current.UniqueId != element.UniqueId || !IsConduitOrFitting(current)
            || ReadStringParameter(current, "FOB_Entreprise", required: true) != Enterprise
            || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(ReadStringParameter(current, "Size", required: true))
            || ReadOccurrenceId(current) != plan.OccurrenceId
            || !StringComparer.Ordinal.Equals(plan.MarkParameter.AsString() ?? string.Empty, plan.BeforeMark)
            || !StringComparer.Ordinal.Equals(plan.RoomNameParameter.AsString() ?? string.Empty, plan.BeforeRoomName)
            || !StringComparer.Ordinal.Equals(plan.RoomNumberParameter.AsString() ?? string.Empty, plan.BeforeRoomNumber)
            || plan.PhysicalParameter is null
            || !StringComparer.Ordinal.Equals(plan.PhysicalParameter.AsString() ?? string.Empty, plan.BeforePhysical))
            throw new InvalidOperationException("Strekkets modell-, view-, entreprise-, størrelse- eller ID-grunnlag endret seg før skriving.");

        if (plan.OccurrenceId > 0)
        {
            string currentMark = ReadStringParameter(current, MarkParameter, required: true);
            if (!Rule17ConduitRunPolicy.IsConfirmedOccurrencePair(plan.OccurrenceId, currentMark, fasit))
                throw new InvalidOperationException("Fasitparet endret seg før skriving på ElementId "
                    + current.Id.Value + ".");
        }
    }

    private static void VerifyRegisteredRouteMember(
        UIApplication ui, Document document, View view, MemberPlan plan)
    {
        Element element = plan.Element;
        if (ui.ActiveUIDocument?.ActiveView.Id.Value != view.Id.Value
            || view.IsTemporaryHideIsolateActive()
            || element.IsHidden(view)
            || document.GetElement(element.Id) is not Element current
            || current.UniqueId != element.UniqueId || !IsConduitOrFitting(current)
            || !StringComparer.Ordinal.Equals(ReadStringParameter(current, "FOB_Entreprise", required: true), Enterprise)
            || !Rule14RoomValueValidator.HasSizeAtLeast50Mm(ReadStringParameter(current, "Size", required: true))
            || ReadOccurrenceId(current) != plan.OccurrenceId
            || !StringComparer.Ordinal.Equals(ReadStringParameter(current, MarkParameter, required: true), plan.BeforeMark)
            || !StringComparer.Ordinal.Equals(ReadStringParameter(current, RoomNameParameter, required: true), plan.BeforeRoomName)
            || !StringComparer.Ordinal.Equals(ReadStringParameter(current, RoomNumberParameter, required: true), plan.BeforeRoomNumber)
            || plan.PhysicalParameter is not null
                && !StringComparer.Ordinal.Equals(
                    ReadStringParameter(current, PhysicalMarkParameter, required: true), plan.BeforePhysical))
            throw new InvalidOperationException("Registermedlemmet endret seg før skriving på ElementId "
                + element.Id.Value + ".");

        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, current.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("ElementId " + current.Id.Value
                + " ble eid av en annen bruker før skriving.");

        bool changesRoom = plan.ChangedParameters.Contains(RoomNameParameter)
            || plan.ChangedParameters.Contains(RoomNumberParameter);
        if (changesRoom && plan.OccurrenceId > 0)
        {
            IList<Parameter> roomLocks = current.GetParameters(RoomLockParameter);
            if (roomLocks.Count != 1 || roomLocks[0].StorageType != StorageType.Integer
                || roomLocks[0].Element.Id != current.Id || roomLocks[0].AsInteger() != 0)
                throw new InvalidOperationException("Romrelasjonen ble låst eller ugyldig på ElementId "
                    + current.Id.Value + " før skriving.");
        }
    }

    private static void VerifyRegisteredRouteMemberWrites(IEnumerable<RegisteredRouteSyncPlan> routePlans)
    {
        foreach (RegisteredRouteSyncPlan routePlan in routePlans)
        {
            MemberPlan plan = routePlan.Member;
            Element current = plan.Element.Document.GetElement(plan.Element.Id)
                ?? throw new InvalidOperationException("Elementet mangler etter synkronisering: "
                    + plan.Element.Id.Value + ".");
            if (!TryReadSingleString(current, MarkParameter, out string mark)
                || !StringComparer.Ordinal.Equals(mark, plan.Values.Mark)
                || !TryReadSingleString(current, RoomNameParameter, out string roomName)
                || !StringComparer.Ordinal.Equals(roomName, plan.Values.RoomName)
                || !TryReadSingleString(current, RoomNumberParameter, out string roomNumber)
                || !StringComparer.Ordinal.Equals(roomNumber, plan.Values.RoomNumber)
                || ReadOccurrenceId(current) != plan.OccurrenceId
                || plan.PhysicalParameter is not null
                    && !StringComparer.Ordinal.Equals(
                        ReadStringParameter(current, PhysicalMarkParameter, required: true), plan.BeforePhysical))
                throw new InvalidOperationException("Etterkontroll av registerverdiene feilet på ElementId "
                    + plan.Element.Id.Value + ".");
        }
    }

    private static void VerifyMemberWrites(IEnumerable<MemberPlan> plans)
    {
        foreach (MemberPlan plan in plans)
        {
            if (!StringComparer.Ordinal.Equals(plan.MarkParameter.AsString() ?? string.Empty, plan.Values.Mark)
                || !StringComparer.Ordinal.Equals(plan.RoomNameParameter.AsString() ?? string.Empty, plan.Values.RoomName)
                || !StringComparer.Ordinal.Equals(plan.RoomNumberParameter.AsString() ?? string.Empty, plan.Values.RoomNumber)
                || plan.PhysicalParameter is null
                || !StringComparer.Ordinal.Equals(plan.PhysicalParameter.AsString() ?? string.Empty, plan.Values.Mark))
                throw new InvalidOperationException("Etterkontroll av merkestreng/fysisk merke/romverdier feilet på ElementId "
                    + plan.Element.Id.Value + ".");
        }
    }

    private static void VerifyColorWrites(View view, IEnumerable<ColorPlan> plans)
    {
        ElementId solidFillPatternId = FindSolidFillPatternId(view.Document);
        foreach (ColorPlan plan in plans.Where(plan => plan.NeedsChange))
        {
            using OverrideGraphicSettings actual = view.GetElementOverrides(plan.Element.Id);
            if (!IsFullOverride(actual, solidFillPatternId, plan.HasIssue ? AlertRed : OkGray))
                throw new InvalidOperationException("Fargen (" + (plan.HasIssue ? "rød" : "grå")
                    + ") ble ikke bekreftet på ElementId " + plan.Element.Id.Value + ".");
        }
    }

    private static Rule17ConduitRouteRegistry LoadRegistry(string path, string modelPath, string viewUniqueId)
    {
        Rule17ConduitRouteRegistry registry = File.Exists(path)
            ? JsonSerializer.Deserialize<Rule17ConduitRouteRegistry>(File.ReadAllText(path, Encoding.UTF8), JsonOptions)
                ?? throw new InvalidDataException("Trekkerørsregisteret er tomt.")
            : new Rule17ConduitRouteRegistry { ModelPath = modelPath, ViewUniqueId = viewUniqueId };
        ValidateRegistry(registry, modelPath, viewUniqueId);
        return registry;
    }

    private static void ValidateRegistry(Rule17ConduitRouteRegistry registry, string modelPath, string viewUniqueId)
    {
        if (registry.Schema != 1 || registry.ModelPath != modelPath || registry.ViewUniqueId != viewUniqueId
            || registry.Routes is null || registry.ColorOverrides is null)
            throw new InvalidDataException("Trekkerørsregisteret har feil skjema, modell eller view.");
        var routeIds = new HashSet<string>(StringComparer.Ordinal);
        var allMembers = new HashSet<string>(StringComparer.Ordinal);
        var allOccurrenceIds = new HashSet<int>();
        var allMarks = new HashSet<string>(StringComparer.Ordinal);
        var colorOverrideIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Rule17ConduitRoute route in registry.Routes)
        {
            if (string.IsNullOrWhiteSpace(route.RouteId) || !routeIds.Add(route.RouteId)
                || string.IsNullOrWhiteSpace(route.RepresentativeUniqueId)
                || Rule17RoomFillPolicy.IsMissingRoomText(route.Mark)
                || !allMarks.Add(route.Mark)
                || route.Members is null || route.Members.Count == 0
                || route.Members.All(member => member.UniqueId != route.RepresentativeUniqueId))
                throw new InvalidDataException("Trekkerørsregisteret inneholder en ugyldig rute.");
            foreach (Rule17ConduitRouteMember member in route.Members)
            {
                if (member.ElementId <= 0 || string.IsNullOrWhiteSpace(member.UniqueId)
                    || member.OccurrenceId < 0 || !allMembers.Add(member.UniqueId)
                    || member.OccurrenceId > 0 && !allOccurrenceIds.Add(member.OccurrenceId)
                    || !StringComparer.Ordinal.Equals(member.Mark, route.Mark)
                    || Rule17RoomFillPolicy.IsMissingRoomText(member.RoomName)
                    || Rule17RoomFillPolicy.IsMissingRoomText(member.RoomNumber))
                    throw new InvalidDataException("Trekkerørsregisteret inneholder et ugyldig eller overlappende medlem.");
            }
        }
        foreach (Rule17ColorOverride color in registry.ColorOverrides)
        {
            if (string.IsNullOrWhiteSpace(color.UniqueId) || !colorOverrideIds.Add(color.UniqueId)
                || !IsColorComponent(color.ProjectionLineRed) || !IsColorComponent(color.ProjectionLineGreen)
                || !IsColorComponent(color.ProjectionLineBlue))
                throw new InvalidDataException("Registerets fargereversering inneholder ugyldige data.");
        }
    }

    private static bool IsColorComponent(int value) => value is >= 0 and <= 255;

    private static Rule17ConduitRouteRegistry CloneRegistry(Rule17ConduitRouteRegistry registry) =>
        JsonSerializer.Deserialize<Rule17ConduitRouteRegistry>(
            JsonSerializer.Serialize(registry, JsonOptions), JsonOptions)
        ?? throw new InvalidDataException("Kunne ikke kopiere trekkerørsregisteret.");

    private static Rule17ConduitRoute CloneRoute(Rule17ConduitRoute route) =>
        JsonSerializer.Deserialize<Rule17ConduitRoute>(JsonSerializer.Serialize(route, JsonOptions), JsonOptions)
        ?? throw new InvalidDataException("Kunne ikke kopiere registrert trekkerørsstrekk.");

    private static RegistryBackup SaveRegistryAtomic(string path, Rule17ConduitRouteRegistry registry,
        string? originalContents)
    {
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool existed = File.Exists(path);
        if (existed != (originalContents is not null))
            throw new IOException("Trekkerørsregisteret ble endret under kjøringen.");

        string? backupPath = null;
        try
        {
            string json = JsonSerializer.Serialize(registry, JsonOptions) + Environment.NewLine;
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }

            if (existed)
            {
                if (!StringComparer.Ordinal.Equals(File.ReadAllText(path, Encoding.UTF8), originalContents))
                    throw new IOException("Trekkerørsregisteret endret seg siden det ble lest.");
                string backupDirectory = Path.Combine(Path.GetDirectoryName(path)!, "backup");
                Directory.CreateDirectory(backupDirectory);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                backupPath = Path.Combine(backupDirectory, "Rule17ConduitRoutes " + stamp + ".json");
                if (File.Exists(backupPath)) throw new IOException("Registerbackup finnes allerede: " + backupPath);
                File.Replace(temporaryPath, path, backupPath);
            }
            else
            {
                File.Move(temporaryPath, path);
            }
            return new RegistryBackup(backupPath, existed);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static void RestoreRegistry(string path, RegistryBackup backup, string? originalContents)
    {
        if (!backup.RegistryExisted)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        if (backup.Path is null || !File.Exists(backup.Path) || originalContents is null)
            throw new IOException("Registerbackup mangler; gjenoppretting kan ikke bekreftes.");
        string restorePath = path + "." + Guid.NewGuid().ToString("N") + ".restore";
        try
        {
            File.Copy(backup.Path, restorePath);
            File.Replace(restorePath, path, null);
        }
        finally
        {
            if (File.Exists(restorePath)) File.Delete(restorePath);
        }
    }

    private static void WritePlan(string path, IReadOnlyList<MemberPlan> plans, string routeId)
    {
        string[] header =
        {
            "RouteId", "ElementId", "UniqueId", "OccurrenceId", "Representant",
            "Merkestreng før", "Merkestreng etter", "Romnavn før", "Romnavn etter",
            "Romnummer før", "Romnummer etter", "Endringer"
        };
        var rows = new List<string[]> { header };
        rows.AddRange(plans.Select(plan => new[]
        {
            routeId,
            plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture),
            plan.Element.UniqueId,
            plan.OccurrenceId.ToString(CultureInfo.InvariantCulture),
            plan.IsRepresentative ? "Ja" : "Nei",
            GetPlannedBefore(plan, MarkParameter),
            plan.Values.Mark,
            GetPlannedBefore(plan, RoomNameParameter),
            plan.Values.RoomName,
            GetPlannedBefore(plan, RoomNumberParameter),
            plan.Values.RoomNumber,
            string.Join(", ", plan.ChangedParameters.OrderBy(value => value, StringComparer.Ordinal))
        }));
        File.WriteAllLines(path, rows.Select(row => string.Join("\t", row.Select(Clean))), new UTF8Encoding(false));
    }

    private static string GetPlannedBefore(MemberPlan plan, string name) => name switch
    {
        MarkParameter => plan.BeforeMark,
        RoomNameParameter => plan.BeforeRoomName,
        RoomNumberParameter => plan.BeforeRoomNumber,
        _ => string.Empty
    };

    private static void WriteReport(string path, IReadOnlyList<MemberPlan> memberPlans,
        IReadOnlyList<ColorPlan> colorPlans, Rule17ConduitRoute route, string workbookPath,
        string registryPath, string currentListPath, View view, string mode, string[]? verifiedChanges = null)
    {
        List<string[]> memberRows = memberPlans.Select(plan => new[]
        {
            mode == "Utført og etterkontrollert" ? "VERIFIED" : "PLANNED",
            route.RouteId,
            plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture),
            plan.Element.UniqueId,
            plan.IsRepresentative ? "Ja" : "Nei",
            plan.OccurrenceId.ToString(CultureInfo.InvariantCulture),
            GetPlannedBefore(plan, MarkParameter),
            plan.Values.Mark,
            GetPlannedBefore(plan, RoomNameParameter),
            plan.Values.RoomName,
            GetPlannedBefore(plan, RoomNumberParameter),
            plan.Values.RoomNumber,
            string.Join(", ", plan.ChangedParameters.OrderBy(value => value, StringComparer.Ordinal)),
            plan.ChangedParameters.Count == 0 ? "Verdiene var allerede samsvarende." : "Bare manglende verdier fylles."
        }).ToList();
        List<string[]> colorRows = colorPlans.Select(plan => new[]
        {
            plan.HasIssue ? "RØD" : "OK",
            plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture),
            plan.Element.UniqueId,
            TryReadSingleInteger(plan.Element, OccurrenceParameter)?.ToString(CultureInfo.InvariantCulture) ?? "",
            TryReadSingleString(plan.Element, MarkParameter, out string mark) ? mark : "",
            ReadValueForReport(plan.Element, RoomNameParameter),
            ReadValueForReport(plan.Element, RoomNumberParameter),
            plan.Issue
        }).ToList();
        var summary = new List<string[]>
        {
            new[] { "Modus", mode },
            new[] { "View", view.Name },
            new[] { "View UniqueId", view.UniqueId },
            new[] { "Fasit", workbookPath },
            new[] { "Sammenligning", "Eksakt occurrence-ID og FOB_Merkestreng fra samme rad" },
            new[] { "Strekkregister", registryPath },
            new[] { "Gjeldende Excel-liste", currentListPath },
            new[] { "RouteId", route.RouteId },
            new[] { "Representant UniqueId", route.RepresentativeUniqueId },
            new[] { "Fasitmerke", route.Mark },
            new[] { "Markerte medlemmer", memberPlans.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Nye medlemmer i registeret", route.Members.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Mål i aktivt view for røde avvik", colorPlans.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Elementer med minst ett avvik", colorPlans.Count(plan => plan.HasIssue).ToString(CultureInfo.InvariantCulture) },
            new[] { "Fargeoverstyringer endret", colorPlans.Count(plan => plan.NeedsChange).ToString(CultureInfo.InvariantCulture) }
        };
        if (verifiedChanges is not null)
            summary.Add(new[] { "Etterkontroll", string.Join("; ", verifiedChanges) });
        ExcelListReportWriter.Write(path, new[]
        {
            new ExcelListReportWriter.WorksheetData("Valgt strekk", MemberHeaders, memberRows),
            new ExcelListReportWriter.WorksheetData("Fargeavvik", ColorHeaders, colorRows),
            new ExcelListReportWriter.WorksheetData("Sammendrag", SummaryHeaders, summary)
        }, overwriteExisting: File.Exists(path));
    }

    private static void WriteCurrentRegistryWorkbook(string path, Rule17ConduitRouteRegistry registry)
    {
        string[] memberHeaders =
        {
            "RouteId", "Status", "Modellsti", "ViewUniqueId", "RepresentativeUniqueId",
            "ElementId", "UniqueId", "drofus_occurrence_id ved registrering",
            "drofus_occurrence_id i aktivt view", "FOB_Merkestreng for rute",
            "FOB_Merkestreng ved registrering", "FOB_Merkestreng i aktivt view",
            "Romnavn ved registrering", "Romnavn i aktivt view", "dRofus_RoomfunctionNo ved registrering",
            "dRofus_RoomfunctionNo i aktivt view", "Farge i aktivt view",
            "Kontrollert i aktivt view", "Registrert"
        };
        Rule17ConduitRoute[] orderedRoutes = registry.Routes
            .OrderBy(route => route.RegisteredAt)
            .ThenBy(route => route.RouteId, StringComparer.Ordinal)
            .ToArray();
        List<string[]> memberRows = orderedRoutes
            .SelectMany(route => route.Members.OrderBy(member => member.ElementId)
                .Select(member => new[]
                {
                    route.RouteId,
                    member.ActiveViewStatus ?? "Ikke kontrollert",
                    registry.ModelPath,
                    registry.ViewUniqueId,
                    route.RepresentativeUniqueId,
                    member.ElementId.ToString(CultureInfo.InvariantCulture),
                    member.UniqueId,
                    member.OccurrenceId.ToString(CultureInfo.InvariantCulture),
                    member.ActiveViewOccurrenceId?.ToString(CultureInfo.InvariantCulture) ?? "",
                    route.Mark,
                    member.Mark,
                    member.ActiveViewMark ?? "",
                    member.RoomName,
                    member.ActiveViewRoomName ?? "",
                    member.RoomNumber,
                    member.ActiveViewRoomNumber ?? "",
                    member.ActiveViewColor ?? "Ikke kontrollert",
                    member.ActiveViewCheckedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
                    route.RegisteredAt.ToString("O", CultureInfo.InvariantCulture)
                }))
            .ToList();
        var approvedRoutes = orderedRoutes
            .Where(route => route.Members.All(member =>
                StringComparer.Ordinal.Equals(member.ActiveViewStatus, "Godkjent")))
            .Select(route => new[]
            {
                route.RouteId,
                "Godkjent",
                route.Mark,
                route.RepresentativeUniqueId,
                route.Members.Count.ToString(CultureInfo.InvariantCulture),
                string.Join(", ", route.Members.OrderBy(member => member.ElementId)
                    .Select(member => member.ElementId.ToString(CultureInfo.InvariantCulture))),
                route.RegisteredAt.ToString("O", CultureInfo.InvariantCulture),
                route.LastUpdatedAt?.ToString("O", CultureInfo.InvariantCulture) ?? ""
            })
            .ToList();
        List<string[]> reviewRows = memberRows
            .Where(row => !StringComparer.Ordinal.Equals(row[1], "Godkjent"))
            .ToList();
        var summary = new List<string[]>
        {
            new[] { "Modellsti", registry.ModelPath },
            new[] { "ViewUniqueId", registry.ViewUniqueId },
            new[] { "Registrerte strekk", orderedRoutes.Length.ToString(CultureInfo.InvariantCulture) },
            new[] { "Godkjente strekk", approvedRoutes.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Strekk som krever avklaring", (orderedRoutes.Length - approvedRoutes.Count).ToString(CultureInfo.InvariantCulture) },
            new[] { "Registrerte medlemmer", memberRows.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Medlemmer som krever avklaring", reviewRows.Count.ToString(CultureInfo.InvariantCulture) },
            new[] { "Datamerknad", "Farge, merkestreng og romdata avstemmes fra aktivt view ved hver vellykket farge-/registreringskjøring. Gruppemedlemskap endres ikke av avstemmingen." }
        };
        ExcelListReportWriter.Write(path, new[]
        {
            new ExcelListReportWriter.WorksheetData("Godkjente strekk",
                new[] { "RouteId", "Status", "FOB_Merkestreng", "RepresentativeUniqueId", "Antall medlemmer",
                    "ElementId-er", "Registrert", "Sist oppdatert" }, approvedRoutes),
            new ExcelListReportWriter.WorksheetData("Medlemmer", memberHeaders, memberRows),
            new ExcelListReportWriter.WorksheetData("Avstemming", memberHeaders, reviewRows),
            new ExcelListReportWriter.WorksheetData("Sammendrag", SummaryHeaders, summary)
        }, overwriteExisting: File.Exists(path));
    }

    private static string ReadValueForReport(Element element, string name) =>
        TryReadSingleString(element, name, out string value) ? value : "Uavklart parameter";

    private static string DescribeChanges(MemberPlan plan) => plan.Element.Id.Value.ToString(CultureInfo.InvariantCulture)
        + ": " + (plan.ChangedParameters.Count == 0
            ? "ingen parameterendring"
            : string.Join(", ", plan.ChangedParameters.OrderBy(value => value, StringComparer.Ordinal)));

    private static HashSet<long> GetElementIds(Document document) =>
        new FilteredElementCollector(document).WhereElementIsNotElementType()
            .ToElementIds().Select(id => id.Value).ToHashSet();

    private static string ResolveWorkspaceRoot(string workspaceRoot)
    {
        if (workspaceRoot is null) throw new ArgumentNullException(nameof(workspaceRoot));
        if (workspaceRoot.Length > 1024) throw new ArgumentException("Arbeidsområderoten er for lang.");
        string root = workspaceRoot.Length == 0
            ? Path.GetDirectoryName(typeof(Rule17RegisterConduitRun).Assembly.Location)
                ?? throw new InvalidOperationException("Runnerens plassering er ukjent; oppgi arbeidsområderot.")
            : Path.GetFullPath(workspaceRoot);
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Arbeidsområderoten må være en absolutt katalogbane.");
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
