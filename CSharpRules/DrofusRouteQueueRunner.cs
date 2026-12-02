#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace CW.Assistant.Generated;

public sealed class DrofusRouteQueueRunner
{
    private const string FbuRoot = @"D:\Revit\Python\Revit_BIM_Agent";
    private static string FbuQueuePath => Path.Combine(FbuRoot, @"config\DrofusRouteQueueFBU_BAS.json");
    private static string FbuReports => Path.Combine(FbuRoot, @"logs\reports");
    private static string FbuFasitPath => Path.Combine(FbuRoot, @"config\BAS_FBU_DrofusConfirmedRoutes.xlsx");
    private sealed record AppliedFasitMarkPlan(
        DrofusQueuedRoute Route,
        Element[] Elements,
        string FasitMark,
        List<(Element Element, Parameter Parameter, string Before)> Changes);
    private sealed record FasitModelOccurrencePlan(
        Element Element,
        Parameter OccurrenceParameter,
        Parameter MarkParameter,
        int BeforeOccurrenceId,
        string BeforeMark,
        int ExpectedOccurrenceId,
        string ExpectedMark,
        bool UpdateOccurrenceId,
        bool UpdateMark);

    public string FillRoomInformation(UIApplication ui, Document doc, CancellationToken token, bool previewOnly) =>
        FillRoomInformation(ui, doc, token, previewOnly, activeViewOnly: false);

    public string FillRoomInformationInActiveView(UIApplication ui, Document doc, CancellationToken token,
        bool previewOnly) => FillRoomInformation(ui, doc, token, previewOnly, activeViewOnly: true);

    private string FillRoomInformation(UIApplication ui, Document doc, CancellationToken token, bool previewOnly,
        bool activeViewOnly)
    {
        token.ThrowIfCancellationRequested();
        if (doc.Title != "U_F_BAS_FBU_RIE_XXX" || doc.PathName != DrofusRouteQueueStore.FbuModel
            || ui.ActiveUIDocument?.Document.PathName != doc.PathName
            || ui.ActiveUIDocument.Document.Title != doc.Title)
            throw new InvalidOperationException("Aktiv STA FBU-modell må bekreftes før romutfylling.");
        View scopeView = doc.ActiveView;
        if (activeViewOnly && (scopeView.IsTemplate
            || !DrofusRouteQueueStore.IsRegisterSelectionSourceView(scopeView.UniqueId)))
            throw new InvalidOperationException("Romutfylling i aktivt view krever et støttet STA FBU-utvalgsview.");
        var timer = Stopwatch.StartNew();
        var log = new List<string> { DateTimeOffset.Now.ToString("O"),
            activeViewOnly ? "FillRoomInformationInActiveView" : "FillRoomInformation",
            activeViewOnly
                ? "Bare kabelbroer/fittings synlige i aktivt view '" + scopeView.Name + "' er mål. Verifiserte kilder kan ligge utenfor viewet."
                : "Alle K5B-kabelbroer/fittings, også skjulte, er mål.",
            "Bare manglende Romnavn og dRofus_RoomfunctionNo fylles.",
            "Rom-ID, occurrence-ID, romlås, gyldige romverdier, kø og synlighet bevares."
        };
        Directory.CreateDirectory(FbuReports);
        string reportPath = Path.Combine(FbuReports, "FBU BAS rominformasjon "
            + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + ".xlsx");
        try
        {
            if (!File.Exists(FbuQueuePath))
                throw new InvalidDataException("Mangler autoritativ STA FBU-kø: " + FbuQueuePath);
            var queue = DrofusRouteQueueStore.Load(FbuQueuePath);
            string queueBefore = File.ReadAllText(FbuQueuePath, Encoding.UTF8);
            var membership = queue.Routes.SelectMany(route => route.Members.Select(member => (route, member)))
                .ToLookup(item => item.member.UniqueId, StringComparer.Ordinal);
            var filter = new ElementMulticategoryFilter(new[] {
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting
            });
            IList<Element> CollectTargets()
            {
                var collector = activeViewOnly
                    ? new FilteredElementCollector(doc, scopeView.Id)
                    : new FilteredElementCollector(doc);
                return collector.WherePasses(filter).WhereElementIsNotElementType().ToElements();
            }
            var all = CollectTargets();
            bool IsK5B(Element element)
            {
                var parameters = element.GetParameters("FOB_Entreprise");
                return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
                    && parameters[0].AsString() == "K5B";
            }
            string? OptionalText(Element element, string name)
            {
                var parameters = element.GetParameters(name);
                return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
                    ? parameters[0].AsString() : null;
            }
            (string RoomName, string RoomNumber) RoomText(Element element) =>
                (Text(element, "Romnavn"), Text(element, "dRofus_RoomfunctionNo"));
            var confirmedMarks = activeViewOnly
                ? DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title).Values
                    .ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            DrofusRoomFasitSource[] markRoomSources = activeViewOnly
                ? new FilteredElementCollector(doc).WherePasses(filter).WhereElementIsNotElementType().ToElements()
                    .Where(IsK5B)
                    .Select(source =>
                    {
                        string? mark = OptionalText(source, "FOB_Merkestreng");
                        string? package = OptionalText(source, "FOB_Leveransepakke");
                        string? roomName = OptionalText(source, "Romnavn");
                        string? roomNumber = OptionalText(source, "dRofus_RoomfunctionNo");
                        return mark is null || package is null || roomName is null || roomNumber is null
                            ? null : new DrofusRoomFasitSource(source.Id.Value, mark, package, roomName, roomNumber);
                    })
                    .OfType<DrofusRoomFasitSource>().ToArray()
                : Array.Empty<DrofusRoomFasitSource>();
            var rows = new List<string[]>();
            var changes = new List<(Element Element, Parameter Parameter, string Expected)>();
            var rowElements = new Dictionary<string, Element>(StringComparer.Ordinal);
            var changedElements = new HashSet<string>(StringComparer.Ordinal);
            var plannedRooms = new Dictionary<string, (string RoomName, string RoomNumber)>(StringComparer.Ordinal);
            int scoped = 0, unchanged = 0, blocked = 0, unknownScope = 0;
            foreach (Element element in all.OrderBy(element =>
                element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting ? 1 : 0))
            {
                token.ThrowIfCancellationRequested();
                var enterprises = element.GetParameters("FOB_Entreprise");
                if (enterprises.Count == 1 && enterprises[0].StorageType == StorageType.String
                    && !string.IsNullOrWhiteSpace(enterprises[0].AsString())
                    && enterprises[0].AsString() != "K5B") continue;
                string[] row = { element.Id.Value.ToString(CultureInfo.InvariantCulture), element.UniqueId,
                    element.Category?.Name ?? "", "", "", "", "", "", "", "", "", "" };
                rows.Add(row);
                rowElements.Add(element.UniqueId, element);
                if (!IsK5B(element))
                {
                    row[10] = "Blokkert"; row[11] = "Uavklart entreprise; krever entydig tekstverdi eksakt K5B.";
                    unknownScope++; blocked++;
                    continue;
                }
                scoped++;
                try
                {
                    row[3] = Text(element, "FOB_Leveransepakke");
                    var current = RoomText(element);
                    row[4] = row[6] = current.RoomName;
                    row[5] = row[7] = current.RoomNumber;
                    if (DrofusRouteQueueStore.ValidRoomText(current.RoomName)
                        && DrofusRouteQueueStore.ValidRoomText(current.RoomNumber))
                    {
                        row[10] = "Allerede utfylt"; unchanged++;
                        continue;
                    }
                    var locks = element.GetParameters("drofus_lock_room_relationship");
                    if (locks.Count != 1 || locks[0].StorageType != StorageType.Integer)
                        throw new InvalidDataException("Romlås mangler eller er ikke en entydig heltallsparameter.");
                    if (locks[0].AsInteger() != 0)
                        throw new InvalidDataException("Romrelasjonen er låst; romtekst bevares.");
                    var sources = new List<Element>();
                    if (activeViewOnly)
                    {
                        string mark = Text(element, "FOB_Merkestreng");
                        var selectedSources = DrofusRouteQueueStore.FindRoomFasitSourcesByMark(
                            mark, row[3], element.Id.Value, confirmedMarks, markRoomSources);
                        sources.AddRange(selectedSources.Select(source =>
                            doc.GetElement(new ElementId(source.ElementId))
                                ?? throw new InvalidDataException("Fasitkilden " + source.ElementId
                                    + " mangler i aktiv modell.")));
                        row[9] = "Live FOB_Merkestreng bekreftet i STA FBU-fasiten; samme pakke.";
                    }
                    else
                    {
                        if (element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)
                        {
                            sources.AddRange(ConnectedCableTrayUniqueIds(element).Select(uid => doc.GetElement(uid))
                                .Where(source => IsK5B(source) && source.Location is LocationCurve { Curve: Line }));
                            if (element is FamilyInstance fitting)
                            {
                                Parameter? part = fitting.Symbol.Family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                                string partName = part?.StorageType == StorageType.Integer
                                    ? ((PartType)part.AsInteger()).ToString() : "";
                                if (sources.Count > 1 && partName is "Tee" or "Cross" or "ChannelCableTrayTee"
                                    or "ChannelCableTrayCross" or "LadderCableTrayTee" or "LadderCableTrayCross")
                                {
                                    double maxWidth = sources.Max(source =>
                                        ReadQueueDimension(source, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, "Tray Width"));
                                    sources = sources.Where(source => Math.Abs(ReadQueueDimension(source,
                                        BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, "Tray Width") - maxWidth) <= 0.01).ToList();
                                }
                            }
                            if (sources.Count > 0) row[9] = "Gjensidig fysisk tilkoblet rett kabelbro";
                        }
                        if (sources.Count == 0)
                        {
                            var entries = membership[element.UniqueId].ToArray();
                            if (entries.Length != 1)
                                throw new InvalidDataException("Mangler entydig kømedlemskap og fysisk rettkilde.");
                            var entry = entries[0];
                            row[9] = entry.route.Route + " (" + entry.route.Status + ")";
                            foreach (var member in entry.route.Members)
                            {
                                Element? live = doc.GetElement(member.UniqueId);
                                if (live is null || live.Id.Value != member.ElementId || !IsK5B(live)
                                    || (live.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray
                                        && live.Category?.Id.Value != (long)BuiltInCategory.OST_CableTrayFitting)
                                    || member.IsFitting != (live.Category.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting))
                                    throw new InvalidDataException("Køgruppens nåværende identitet/kategori/entreprise avviker.");
                            }
                            Element? representative = doc.GetElement(entry.route.RepresentativeUniqueId);
                            if (representative is null || representative.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray
                                || representative.Location is not LocationCurve { Curve: Line })
                                throw new InvalidDataException("Kørepresentanten er ikke et eksisterende rett kabelbrosegment.");
                            sources.Add(representative);
                            row[8] = representative.Id.Value.ToString(CultureInfo.InvariantCulture);
                            var representativeRoom = RoomText(representative);
                            if (!DrofusRouteQueueStore.ValidRoomText(representativeRoom.RoomName)
                                || !DrofusRouteQueueStore.ValidRoomText(representativeRoom.RoomNumber))
                                throw new InvalidDataException("Kørepresentanten mangler gyldig romnavn/romnummer: "
                                    + representative.Id.Value);
                            if (!DrofusRouteQueueStore.CanUseRoomInformationRepresentative(entry.route))
                                throw new InvalidDataException("Strekktilhørigheten må avklares: " + entry.route.Detail);
                        }
                    }
                    row[8] = string.Join(", ", sources.Select(source => source.Id.Value));
                    var expected = DrofusRouteQueueStore.PlanRoomTextFill(current.RoomName, current.RoomNumber,
                        sources.Select(source => plannedRooms.TryGetValue(source.UniqueId, out var planned)
                            ? planned : RoomText(source)).ToArray());
                    var elementChanges = new List<(Element Element, Parameter Parameter, string Expected)>();
                    foreach (var field in new[] { (Name: "Romnavn", Current: current.RoomName, Expected: expected.RoomName),
                        (Name: "dRofus_RoomfunctionNo", Current: current.RoomNumber, Expected: expected.RoomNumber) })
                    {
                        if (field.Current == field.Expected) continue;
                        Parameter parameter = StringParameter(element, field.Name);
                        if (parameter.Element.Id != element.Id || parameter.IsReadOnly || doc.IsWorkshared
                            && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                            throw new InvalidDataException("Nødvendig romparameter er ikke skrivbar: " + field.Name);
                        elementChanges.Add((element, parameter, field.Expected));
                    }
                    changes.AddRange(elementChanges);
                    changedElements.Add(element.UniqueId);
                    plannedRooms.Add(element.UniqueId, expected);
                    row[6] = expected.RoomName; row[7] = expected.RoomNumber; row[10] = "Planlagt";
                }
                catch (InvalidDataException exception)
                {
                    row[10] = "Blokkert"; row[11] = exception.Message; blocked++;
                }
                catch (InvalidOperationException exception)
                {
                    row[10] = "Blokkert"; row[11] = exception.Message; blocked++;
                }
            }
            log.Add($"Plan: {scoped} K5B-elementer; {changedElements.Count} elementer / {changes.Count} romverdier å fylle; "
                + $"{unchanged} allerede utfylt; {blocked} blokkerte, hvorav {unknownScope} med uavklart entreprise.");
            foreach (var row in rows.Where(row => row[10] == "Blokkert").Take(8))
                log.Add("Blokkert " + row[0] + ": " + row[11]);
            if (previewOnly)
            {
                RefreshSharedQueueReport(doc, FbuQueuePath, FbuReports, token, log);
                return "Rule12Runner: " + string.Join(Environment.NewLine, log);
            }

            if (changes.Count > 0)
            {
                var states = all.ToDictionary(element => element.UniqueId, element => State(element), StringComparer.Ordinal);
                var views = new[] { scopeView, GetFbuQueueView(doc) }.DistinctBy(view => view.Id.Value).ToArray();
                var hidden = all.ToDictionary(element => element.UniqueId,
                    element => views.Select(view => element.IsHidden(view)).ToArray(), StringComparer.Ordinal);
                var allowed = changes.GroupBy(change => change.Element.UniqueId).ToDictionary(group => group.Key,
                    group => group.Select(change => change.Parameter.Id.Value)
                        .Append((long)BuiltInParameter.EDITED_BY).ToArray(), StringComparer.Ordinal);
                using var group = new TransactionGroup(doc, "Regel 12: fyll rominformasjon på STA FBU-kabelbroer/fittings");
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Romgruppen kunne ikke startes.");
                EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
                {
                    if (args is not TaskDialogShowingEventArgs task) return;
                    string message = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    if (message.Contains("tryingtocheckoutalargenumberofelements"))
                        log.Add("Rom-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                            + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
                    else if (message.Contains("checkout") && message.Contains("workset"))
                        log.Add("Uavklart rom-checkout: " + task.Message);
                };
                ui.DialogBoxShowing += dialog;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (File.ReadAllText(FbuQueuePath, Encoding.UTF8) != queueBefore)
                        throw new InvalidOperationException("Køen ble endret etter kildevalidering.");
                    using (var transaction = new Transaction(doc, "Kopier bare manglende romtekst fra verifiserte kilder"))
                    {
                        if (transaction.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Romtransaksjonen kunne ikke startes.");
                        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                            .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                        foreach (var change in changes)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!change.Parameter.Set(change.Expected))
                                throw new InvalidOperationException("Romverdi kunne ikke settes på " + change.Element.Id.Value);
                        }
                        var status = transaction.Commit();
                        log.Add("Romtransaksjon=" + status);
                        if (status != TransactionStatus.Committed)
                            throw new InvalidOperationException("Romtransaksjonen ble ikke committed.");
                    }
                    var after = CollectTargets();
                    if (!states.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(after.Select(element => element.UniqueId)))
                        throw new InvalidOperationException("Elementmedlemskapet ble endret ved romutfylling.");
                    foreach (Element element in after)
                    {
                        token.ThrowIfCancellationRequested();
                        string state = State(element);
                        bool matches = allowed.TryGetValue(element.UniqueId, out var ids)
                            ? DrofusRouteQueueStore.StateMatchesExceptParameters(states[element.UniqueId], state, element.Id.Value, ids)
                            : states[element.UniqueId] == state;
                        if (!matches || views.Where((view, index) => element.IsHidden(view) != hidden[element.UniqueId][index]).Any())
                            throw new InvalidOperationException("Uventet parameter-, geometri- eller synlighetsendring på " + element.Id.Value);
                    }
                    foreach (var change in changes)
                        if (change.Parameter.AsString() != change.Expected)
                            throw new InvalidOperationException("Rometterkontroll feilet på " + change.Element.Id.Value);
                    if (File.ReadAllText(FbuQueuePath, Encoding.UTF8) != queueBefore)
                        throw new InvalidOperationException("Køen ble endret under romutfylling.");
                    var groupStatus = group.Assimilate();
                    log.Add("Romgruppe=" + groupStatus);
                    if (groupStatus != TransactionStatus.Committed)
                        throw new InvalidOperationException("Romgruppen ble ikke committed.");
                }
                finally
                {
                    ui.DialogBoxShowing -= dialog;
                    if (group.GetStatus() == TransactionStatus.Started)
                    {
                        var status = group.RollBack();
                        log.Add("Romgruppe rollback=" + status);
                        if (status != TransactionStatus.RolledBack)
                            throw new InvalidOperationException("Romgruppen kunne ikke tilbakeføres.");
                    }
                }
            }
            foreach (var row in rows)
            {
                Element element = rowElements[row[1]];
                if (row[10] == "Planlagt") row[10] = "Oppdatert og verifisert";
                var names = element.GetParameters("Romnavn");
                var numbers = element.GetParameters("dRofus_RoomfunctionNo");
                row[6] = string.Join(" | ", names.Select(p => p.StorageType == StorageType.String ? p.AsString() ?? "" : "<feil lagringstype>"));
                row[7] = string.Join(" | ", numbers.Select(p => p.StorageType == StorageType.String ? p.AsString() ?? "" : "<feil lagringstype>"));
            }
            log.Add($"Bekreftet: {changedElements.Count} elementer / {changes.Count} romverdier oppdatert; "
                + $"{unchanged} allerede utfylt; {blocked} blokkerte beholdt uten endring.");
            try
            {
                ExcelListReportWriter.Write(reportPath, "Romkontroll", new[] { "ElementId", "UniqueId", "Revit-kategori",
                    "FOB_Leveransepakke", "Romnavn før", "Romnummer før", "Romnavn etter", "Romnummer etter",
                    "Kilde-ElementId", "Kildegrunnlag", "Status", "Årsak" }, rows);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException("Modellresultatet er committed/verifisert, men romrapporten feilet: " + reportPath, exception);
            }
            log.Add("Rapport: " + reportPath);
            RefreshSharedQueueReport(doc, FbuQueuePath, FbuReports, token, log);
            log.Add("Intern kjøretid: " + timer.ElapsedMilliseconds + " ms. Ingen lagring/synk.");
            return "Rule12Runner: " + string.Join(Environment.NewLine, log);
        }
        catch (Exception exception)
        {
            log.Add("FEIL: " + exception);
            throw;
        }
        finally
        {
            try { DrofusRouteQueueStore.UpdateSharedRunLog(FbuReports, log); }
            catch (Exception exception)
            {
                string fallback = Path.ChangeExtension(reportPath, ".txt");
                File.WriteAllLines(fallback, log.Append("FEIL: felles logg kunne ikke oppdateres: " + exception), new UTF8Encoding(false));
                throw new IOException("Felles kjørelogg feilet; modellresultat og reservestatus er dokumentert i " + fallback, exception);
            }
        }
    }

    public string SyncSequencesFromMarks(UIApplication ui, Document doc, CancellationToken token, bool previewOnly)
    {
        token.ThrowIfCancellationRequested();
        if (doc.PathName != DrofusRouteQueueStore.FbuModel
            || !DrofusRouteQueueStore.IsRegisterSelectionSourceView(doc.ActiveView.UniqueId)
            || ui.ActiveUIDocument?.Document.PathName != doc.PathName)
            throw new InvalidOperationException("Aktiv STA FBU-modell og støttet aktivt view må bekreftes.");
        var timer = Stopwatch.StartNew();
        var log = new List<string> { DateTimeOffset.Now.ToString("O"), "SyncSequencesFromMarks",
            "Hele STA FBU-modellen, også skjulte K5B-kabelbroer/fittings; kun FOB_Sekvensnummer skrives fra eget merke.",
            "Kø/historikk endres ikke. Eldre køsnapshots med endret sekvens kan blokkere Check/Undo; registrer utvalget ferskt."
        };
        Directory.CreateDirectory(FbuReports);
        string reportPath = Path.Combine(FbuReports, "FBU BAS sekvens fra merke "
            + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + ".xlsx");
        try
        {
            var filter = new ElementMulticategoryFilter(new[] {
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting
            });
            var allBefore = new FilteredElementCollector(doc).WherePasses(filter)
                .WhereElementIsNotElementType().ToElements();
            var changes = new List<(Element Element, Parameter Parameter, string Expected, string[] Row)>();
            var rows = new List<string[]>();
            int unchanged = 0, blocked = 0, invalid = 0, scoped = 0, unknownScope = 0;
            foreach (Element element in allBefore)
            {
                token.ThrowIfCancellationRequested();
                var enterpriseParameters = element.GetParameters("FOB_Entreprise");
                if (enterpriseParameters.Count != 1 || enterpriseParameters[0].StorageType != StorageType.String)
                {
                    rows.Add(new[] { element.Id.Value.ToString(CultureInfo.InvariantCulture), element.UniqueId,
                        element.Category?.Name ?? "", "", "", "", "", "Blokkert",
                        "Omfang uavklart: mangler entydig tekstparameter FOB_Entreprise." });
                    blocked++; unknownScope++;
                    continue;
                }
                if ((enterpriseParameters[0].AsString() ?? "").Trim() != "K5B") continue;
                scoped++;
                var markParameters = element.GetParameters("FOB_Merkestreng");
                bool readableMark = markParameters.Count == 1 && markParameters[0].StorageType == StorageType.String;
                string mark = readableMark ? (markParameters[0].AsString() ?? "").Trim() : "";
                var packageParameters = element.GetParameters("FOB_Leveransepakke");
                string package = packageParameters.Count == 1 && packageParameters[0].StorageType == StorageType.String
                    ? packageParameters[0].AsString() ?? "" : "<mangler entydig tekstparameter>";
                var parameters = element.GetParameters("FOB_Sekvensnummer");
                Parameter? parameter = parameters.Count == 1 ? parameters[0] : null;
                string before = parameter?.StorageType == StorageType.String ? parameter.AsString() ?? "" : "";
                string[] row = { element.Id.Value.ToString(CultureInfo.InvariantCulture), element.UniqueId,
                    element.Category?.Name ?? "", package, mark, before, "", "", "" };
                rows.Add(row);
                if (!readableMark)
                {
                    row[7] = "Ugyldig merke"; row[8] = "Mangler entydig tekstparameter FOB_Merkestreng."; invalid++;
                    continue;
                }
                string expected;
                try { expected = DrofusRouteQueueStore.GetRegisterAndColorSequence(mark); }
                catch (InvalidDataException exception)
                {
                    row[7] = "Ugyldig merke"; row[8] = exception.Message; invalid++;
                    continue;
                }
                row[6] = expected;
                if (parameter is null || parameter.StorageType != StorageType.String
                    || parameter.Element.Id.Value != element.Id.Value)
                {
                    row[7] = "Blokkert"; row[8] = "Mangler entydig instans-tekstparameter FOB_Sekvensnummer."; blocked++;
                }
                else if (before == expected)
                {
                    row[7] = "Allerede riktig"; unchanged++;
                }
                else if (parameter.IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    row[7] = "Blokkert"; row[8] = "Parameteren er skrivebeskyttet eller elementet eies av en annen bruker."; blocked++;
                }
                else
                {
                    row[7] = "Planlagt";
                    changes.Add((element, parameter, expected, row));
                }
            }
            log.Add("Plan: " + scoped + " K5B-elementer; " + unknownScope + " med uavklart entreprise; "
                + changes.Count + " endringer; " + unchanged + " allerede riktige; "
                + invalid + " ugyldige merker; " + blocked + " blokkerte.");
            if (previewOnly)
            {
                foreach (var row in rows.Where(row => row[7] != "Allerede riktig").Take(8))
                    log.Add("Eksempel: " + row[0] + " | " + row[4] + " | " + row[5] + " -> " + row[6] + " | " + row[7]);
                RefreshSharedQueueReport(doc, FbuQueuePath, FbuReports, token, log);
                return "Rule12Runner: " + string.Join(Environment.NewLine, log);
            }

            if (changes.Count > 0)
            {
                var changedIds = changes.Select(change => change.Element.UniqueId).ToHashSet(StringComparer.Ordinal);
                var beforeStates = allBefore.ToDictionary(element => element.UniqueId,
                    element => changedIds.Contains(element.UniqueId) ? State(element, "FOB_Sekvensnummer") : State(element),
                    StringComparer.Ordinal);
                var views = new[] { doc.ActiveView, GetFbuQueueView(doc) }.DistinctBy(view => view.Id.Value).ToArray();
                var beforeHidden = allBefore.ToDictionary(element => element.UniqueId,
                    element => views.Select(view => element.IsHidden(view)).ToArray(), StringComparer.Ordinal);
                using var group = new TransactionGroup(doc, "Sekvens fra egen merkestreng på STA FBU-kabelbroer");
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Sekvensgruppen kunne ikke startes.");
                EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
                {
                    if (args is not TaskDialogShowingEventArgs task) return;
                    string normalized = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    if (normalized.Contains("tryingtocheckoutalargenumberofelements"))
                        log.Add("Sekvens-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                            + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
                    else if (normalized.Contains("checkout") && normalized.Contains("workset"))
                        log.Add("Uavklart sekvens-checkout: " + task.Message);
                };
                ui.DialogBoxShowing += dialog;
                try
                {
                    using (var transaction = new Transaction(doc, "Sett FOB_Sekvensnummer fra hvert elements eget merke"))
                    {
                        if (transaction.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Sekvenstransaksjonen kunne ikke startes.");
                        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                            .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                        foreach (var change in changes)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!change.Parameter.Set(change.Expected))
                                throw new InvalidOperationException("Sekvens kunne ikke settes på " + change.Element.Id.Value + ".");
                        }
                        var status = transaction.Commit();
                        log.Add("Sekvenstransaksjon=" + status);
                        if (status != TransactionStatus.Committed)
                            throw new InvalidOperationException("Sekvenstransaksjonen ble ikke committed.");
                    }
                    token.ThrowIfCancellationRequested();
                    var allAfter = new FilteredElementCollector(doc).WherePasses(filter)
                        .WhereElementIsNotElementType().ToElements();
                    if (!beforeStates.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(allAfter.Select(element => element.UniqueId)))
                        throw new InvalidOperationException("Elementmedlemskap endret ved sekvensskriving.");
                    foreach (Element element in allAfter)
                    {
                        token.ThrowIfCancellationRequested();
                        string currentState = changedIds.Contains(element.UniqueId)
                            ? State(element, "FOB_Sekvensnummer") : State(element);
                        if (!DrofusRouteQueueStore.StateMatchesExceptParameter(beforeStates[element.UniqueId], currentState,
                                element.Id.Value, (long)BuiltInParameter.EDITED_BY)
                            || views.Where((view, index) => element.IsHidden(view) != beforeHidden[element.UniqueId][index]).Any())
                            throw new InvalidOperationException("Uventet parameter-, geometri- eller synlighetsendring på " + element.Id.Value + ".");
                    }
                    foreach (var change in changes)
                        if ((change.Parameter.AsString() ?? "") != change.Expected)
                            throw new InvalidOperationException("Sekvensetterkontroll feilet på " + change.Element.Id.Value + ".");
                    var result = group.Assimilate();
                    log.Add("Sekvensgruppe=" + result);
                    if (result != TransactionStatus.Committed)
                        throw new InvalidOperationException("Sekvensgruppen ble ikke committed.");
                    foreach (var change in changes) change.Row[7] = "Oppdatert";
                }
                finally
                {
                    ui.DialogBoxShowing -= dialog;
                    if (group.GetStatus() == TransactionStatus.Started)
                    {
                        var rollback = group.RollBack();
                        log.Add("Sekvensgruppe rollback=" + rollback);
                        if (rollback != TransactionStatus.RolledBack)
                            throw new InvalidOperationException("Sekvensgruppen kunne ikke tilbakeføres.");
                    }
                }
            }
            log.Add("Bekreftet modellresultat: " + changes.Count + " sekvenser oppdatert; "
                + unchanged + " allerede riktige; " + invalid + " ugyldige merker og " + blocked + " blokkerte er urørt.");
            try
            {
                ExcelListReportWriter.Write(reportPath, "Sekvenskontroll",
                    new[] { "ElementId", "UniqueId", "Revit-kategori", "FOB_Leveransepakke", "FOB_Merkestreng",
                        "Sekvens før", "Forventet sekvens", "Status", "Årsak" }, rows);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException("Sekvensresultatet er bekreftet i modellen, men Excel-rapporten feilet: "
                    + reportPath, exception);
            }
            log.Add("Rapport: " + reportPath);
            RefreshSharedQueueReport(doc, FbuQueuePath, FbuReports, token, log);
            log.Add("Intern kjøretid: " + timer.ElapsedMilliseconds + " ms. Ingen lagring/synk; kø, merker og occurrence-ID er urørt.");
            return "Rule12Runner: " + string.Join(Environment.NewLine, log);
        }
        catch (Exception exception)
        {
            log.Add("FEIL: " + exception);
            throw;
        }
        finally
        {
            try { DrofusRouteQueueStore.UpdateSharedRunLog(FbuReports, log); }
            catch (Exception exception)
            {
                File.WriteAllLines(Path.ChangeExtension(reportPath, ".txt"),
                    log.Append("ADVARSEL: felles logg feilet: " + exception.Message), new UTF8Encoding(false));
            }
        }
    }

    public string RefreshFasitColors(UIApplication ui, Document doc, CancellationToken token,
        IReadOnlySet<long>? roomIssueElementIds = null)
    {
        token.ThrowIfCancellationRequested();
        if (doc.PathName != DrofusRouteQueueStore.FbuModel
            || !DrofusRouteQueueStore.IsRegisterSelectionSourceView(doc.ActiveView.UniqueId)
            || ui.ActiveUIDocument?.Document.PathName != doc.PathName)
            throw new InvalidOperationException("Aktiv STA FBU-modell og støttet aktivt view må bekreftes.");

        string reports = FbuReports;
        Directory.CreateDirectory(reports);
        var log = new List<string> {
            DateTimeOffset.Now.ToString("O"), "RefreshFasitColors",
            "FBU: oppdaterer kun fasitfargene i aktivt view; kø, parametere og synlighet endres ikke."
        };
        if (roomIssueElementIds is not null)
            log.Add("Regel 14-romvarsler avgrenset til ElementId: "
                + string.Join(", ", roomIssueElementIds.Order()));
        string report = Path.Combine(reports, "FBU BAS fasitfarger " + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff"));
        try
        {
            var confirmedMarks = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title)
                .Values.ToHashSet(StringComparer.Ordinal);
            UpdateFasitColors(ui, doc, confirmedMarks, token, log, roomIssueElementIds: roomIssueElementIds);
            RefreshSharedQueueReport(doc, FbuQueuePath, reports, token, log);
            return "Rule12Runner: " + string.Join(Environment.NewLine, log);
        }
        catch (Exception exception)
        {
            log.Add("FEIL: " + exception);
            throw;
        }
        finally
        {
            try
            {
                DrofusRouteQueueStore.UpdateSharedRunLog(reports, log);
            }
            catch (Exception exception)
            {
                log.Add("ADVARSEL: felles kjørelogg kunne ikke oppdateres; timestampet reserve-logg ble beholdt: "
                    + exception.Message);
                File.WriteAllLines(report + ".txt", log, new UTF8Encoding(false));
            }
        }
    }

    public string Execute(UIApplication ui, Document doc, string action, CancellationToken token,
        int targetRepresentativeElementId = 0, string routeIds = "", bool previewOnly = false)
    {
        var actionTimer = Stopwatch.StartNew();
        token.ThrowIfCancellationRequested();
        bool copyConfirmedMark = action == DrofusRouteQueueStore.RegisterAndColorAction;
        action = DrofusRouteQueueStore.NormalizeRegisterAction(action);
        if (action == "TransferOccurrence") action = "TransferOccurrenceSelection";
        bool registerSelection = action == "RegisterSelection";
        bool registerFasitMark = action == "RegisterSelectionFromFasit";
        bool syncAppliedFasitMarks = action == "SyncAppliedMarksFromFasit";
        bool syncModelFasitOccurrenceMark = action == "SyncFasitOccurrenceAndMark";
        bool isFbu = doc.PathName == DrofusRouteQueueStore.FbuModel
            && (syncAppliedFasitMarks
                || syncModelFasitOccurrenceMark
                || (registerFasitMark
                ? doc.ActiveView.UniqueId == DrofusRouteQueueStore.FbuSelectionViewUid
                : registerSelection
                    ? DrofusRouteQueueStore.IsRegisterSelectionSourceView(doc.ActiveView.UniqueId)
                    : doc.ActiveView.UniqueId == DrofusRouteQueueStore.FbuViewUid));
        if (!isFbu || ui.ActiveUIDocument?.Document.PathName != doc.PathName)
            throw new InvalidOperationException("Aktiv STA FBU-modell og korrekt kabelbro-view ma bekreftes.");
        if (action is not ("RegisterSelection" or "RegisterSelectionFromFasit" or "AppendSelection"
            or "TransferOccurrenceSelection" or "ReconcileMarkView" or "ReapplyBlockedRoutes"
            or "DetachMember" or "PreviewBatch" or "ApplyBatch" or "UndoRoutes"
            or "SyncAppliedMarksFromFasit" or "SyncFasitOccurrenceAndMark"))
            throw new ArgumentException("Velg RegisterSelection, RegisterSelectionFromFasit, AppendSelection, "
                + "TransferOccurrenceSelection, ReconcileMarkView, ReapplyBlockedRoutes, DetachMember, "
                + "PreviewBatch, ApplyBatch, UndoRoutes, SyncAppliedMarksFromFasit eller SyncFasitOccurrenceAndMark.");

        string queuePath = FbuQueuePath;
        string reports = FbuReports;
        string sharedLog = Path.Combine(reports, "FBU BAS strekk ko.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(queuePath)!);
        Directory.CreateDirectory(reports);
        using var queueLock = new FileStream(queuePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string queueViewUniqueId = registerSelection || registerFasitMark || syncAppliedFasitMarks
            || syncModelFasitOccurrenceMark
            ? DrofusRouteQueueStore.FbuViewUid
            : doc.ActiveView.UniqueId;
        var queue = DrofusRouteQueueStore.Load(queuePath, doc.PathName, queueViewUniqueId);
        View? registerQueueView = registerSelection || syncAppliedFasitMarks || syncModelFasitOccurrenceMark
            ? GetFbuQueueView(doc) : null;
        var log = new List<string> { DateTimeOffset.Now.ToString("O"), copyConfirmedMark ? "RegisterAndColor" : action,
            copyConfirmedMark
                ? "FBU: kopierer fasitbekreftet FOB_Merkestreng, setter FOB_Sekvensnummer fra siste del uten innledende nuller, registrerer/skjuler køen og oppdaterer farger."
                : syncModelFasitOccurrenceMark
                    ? "FBU: hele K5B-modellen sammenlignes med fasiten; gyldig occurrence-ID styrer merkestrengen, og manglende/ukjent ID utledes bare fra et entydig eksakt merke. Fasitfarger oppdateres automatisk når merkestrenger endres."
                : syncAppliedFasitMarks
                    ? "FBU: synkroniserer FOB_Merkestreng for gyldige Applied-køgrupper, fysisk connector-baserte eller manuelt definert i køen, inkludert fittings, mot fasitens occurrence-representant. Fasitfarger oppdateres automatisk etter skriving."
                : action == "UndoRoutes"
                ? "FBU: tilbakefører eksplisitte siste køgrupper, gjenoppretter view-synlighet og bevarer købackup."
                : action == "ApplyBatch"
                ? "FBU: skjuler bare registrerte ekstrasegmenter i aktivt view. Ingen parameterendring, lagring eller synk."
                : action == "PreviewBatch"
                    ? "FBU: lesende forhåndskontroll av registrerte grupper. Ingen modellendring."
                    : action == "AppendSelection"
                        ? "FBU: AppendSelection føyer nye segmenter til en eksplisitt valgt representantgruppe."
                        : action == "RegisterSelectionFromFasit"
                            ? "FBU: registrerer aktiv markering, setter merkestreng fra fasiten for én entydig occurrence-kilde og oppdaterer fasitfarger."
                        : action == "TransferOccurrenceSelection"
                            ? "FBU: flytter én occurrence-ID og synkroniserer kildens merkestreng og sekvensnummer til resten av strekket."
                            : action == "DetachMember"
                                ? "FBU: fjerner ett element fra en køgruppe; ingen modell- eller parameterendring."
                            : action == "ReapplyBlockedRoutes"
                                ? "FBU: registrerer eksplisitt navngitte Blocked-grupper på nytt etter ferske, ensartede merkestrenger; ingen parameterendring."
                                : action == "ReconcileMarkView"
                                ? "FBU: deler Applied-grupper per merkestreng, viser én representant per køført merke og bevarer manuelle skjulingar utenfor køen."
                        : "FBU: RegisterSelection registrerer gruppen og skjuler ekstrasegmenter automatisk etter kontroll." };
        const string reportPrefix = "FBU BAS strekk ko ";
        string report = Path.Combine(reports, reportPrefix + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff"));
        try
        {
            if (syncModelFasitOccurrenceMark)
            {
                var confirmedByOccurrence = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title);
                SyncFasitOccurrenceAndMark(ui, doc, queue, registerQueueView!, queuePath, reports,
                    confirmedByOccurrence, previewOnly, token, log);
            }
            else if (syncAppliedFasitMarks)
            {
                var confirmedByOccurrence = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title);
                SyncAppliedMarksFromFasit(ui, doc, queue, queueView: registerQueueView!, queuePath, reports,
                    confirmedByOccurrence, previewOnly, token, log);
            }
            else if (action == "RegisterSelection")
            {
                var confirmedByOccurrence = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title);
                var confirmedMarks = confirmedByOccurrence.Values.ToHashSet(StringComparer.Ordinal);
                View queueView = registerQueueView!;
                log.Add("RegisterSelection leser markeringen i aktivt view " + doc.ActiveView.Name
                    + " og utfører køsynlighet i " + queueView.Name + ".");
                var registrationTimer = Stopwatch.StartNew();
                if (copyConfirmedMark)
                {
                    RegisterAndColor(ui, doc, queue, queueView, queuePath, reports, confirmedByOccurrence, token, log);
                }
                else
                {
                    var routes = Register(ui, doc, queue, queueView, token, log);
                    ApplyRegisteredSelection(ui, doc, queue, queueView, queuePath, reports, routes, token, log);
                    UpdateFasitColors(ui, doc, confirmedMarks, token, log);
                }
                log.Add("RegisterSelection: køregistrering, kontroll og skjuling "
                    + registrationTimer.ElapsedMilliseconds + " ms.");
            }
            else if (action == "RegisterSelectionFromFasit")
            {
                RegisterSelectionFromFasit(ui, doc, queue, queuePath, reports, token, log);
            }
            else if (action == "AppendSelection")
            {
                DrofusQueuedRoute route = AppendSelection(ui, doc, queue, targetRepresentativeElementId, token, log);
                DrofusRouteQueueStore.Save(queuePath, queue, reports);
                string? issue = Check(doc, route);
                if (issue is not null)
                {
                    route.Status = "Blocked";
                    route.Detail = issue;
                    log.Add(route.Route + ": tillegg registrert, men skjuling blokkert: " + issue);
                }
                else
                {
                    Apply(ui, doc, route, token, log);
                    route.Status = "Applied";
                    route.Detail = "Nye segmenter skjult i aktivt view; eksisterende representant og Revit-parametere er uendret.";
                    log.Add(route.Route + ": tillegg committed; representant beholdt og parametere uendret.");
                }
                DrofusRouteQueueStore.Save(queuePath, queue, reports);
            }
            else if (action == "TransferOccurrenceSelection")
            {
                TransferOccurrenceSelection(ui, doc, queue, queuePath, reports, token, log);
            }
            else if (action == "DetachMember")
            {
                DetachMember(queue, queuePath, reports, routeIds, targetRepresentativeElementId, log);
            }
            else if (action == "ReapplyBlockedRoutes")
            {
                ReapplyBlockedRoutes(ui, doc, queue, queuePath, reports, routeIds, token, log);
            }
            else if (action == "ReconcileMarkView")
            {
                ReconcileMarkView(ui, doc, queue, queuePath, reports, token, log);
            }
            else if (action == "UndoRoutes")
            {
                string[] requestedRouteIds = routeIds.Split(new[] { ',', ';', '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var routesToUndo = DrofusRouteQueueStore.SelectAppliedRoutes(queue, requestedRouteIds);
                UndoRoutes(ui, doc, queue, queuePath, reports, routesToUndo, token, log);
            }
            else
            {
                foreach (var route in queue.Routes.Where(r => r.Status != "Applied"))
                {
                    token.ThrowIfCancellationRequested();
                    if (route.SelectionReason == DrofusRouteQueueStore.RegisterSelectionRemainingReason)
                    {
                        log.Add(route.Route + ": restgruppe hoppet over; krever ny eksplisitt registrering.");
                        continue;
                    }
                    string? issue = Check(doc, route);
                    if (issue != null)
                    {
                        route.Status = "Blocked";
                        route.Detail = issue;
                        log.Add(route.Route + ": blokkert: " + issue);
                        continue;
                    }
                    if (action == "PreviewBatch")
                    {
                        route.Status = "Pending";
                        route.Detail = "Kontrollert; venter pa samlet utforing.";
                    }
                    else
                    {
                        Apply(ui, doc, route, token, log);
                        // Save durable result before promoting links; a retry repairs an interrupted promotion.
                        route.Status = "Applied";
                        route.Detail = "Viewskjuling committed og sammenlignet; parameterberikelse ikke utfort.";
                        DrofusRouteQueueStore.Save(queuePath, queue, reports);
                    }
                }
                DrofusRouteQueueStore.Save(queuePath, queue, reports);
            }
            if ((syncAppliedFasitMarks || syncModelFasitOccurrenceMark) && previewOnly)
                log.Add("PreviewOnly=true: modell og køregister ble ikke endret; felles Excel-liste oppdateres fra gjeldende kø.");
            WriteSharedQueueReport(doc, queue, queuePath, reports, token, log);
            log.Add("Ko: " + queue.Routes.Count + " grupper; Pending=" + queue.Routes.Count(r => r.Status == "Pending")
                + "; Applied=" + queue.Routes.Count(r => r.Status == "Applied") + "; Blocked=" + queue.Routes.Count(r => r.Status == "Blocked"));
            log.Add("Total kjøretid: " + actionTimer.ElapsedMilliseconds + " ms.");
            log.Add("Kjørelogg samles append-only i: " + sharedLog);
            log.Add("Excel-normalapning er ikke testet inne i Revit-rutinen; valider rapporten med Test-ExcelWorkbook.ps1.");
            return "Rule12Runner: " + string.Join(Environment.NewLine, log);
        }
        catch (Exception exception)
        {
            log.Add("FEIL: " + exception);
            throw;
        }
        finally
        {
            try
            {
                DrofusRouteQueueStore.UpdateSharedRunLog(reports, log);
            }
            catch (Exception exception)
            {
                log.Add("ADVARSEL: felles kjørelogg kunne ikke oppdateres; timestampet reserve-logg ble beholdt: " + exception.Message);
                File.WriteAllLines(report + ".txt", log, new UTF8Encoding(false));
            }
        }
    }

    private static void SyncAppliedMarksFromFasit(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, string queuePath, string reports, IReadOnlyDictionary<int, string> confirmedMarks,
        bool previewOnly, CancellationToken token, List<string> log)
    {
        var plans = new List<AppliedFasitMarkPlan>();
        DrofusQueuedRoute[] appliedRoutes = queue.Routes.Where(route => route.Status == "Applied").ToArray();
        int fittingGroups = 0, fittingMembers = 0, blockedGroups = 0, unchangedGroups = 0;

        foreach (DrofusQueuedRoute route in appliedRoutes)
        {
            token.ThrowIfCancellationRequested();
            int routeFittingCount = route.Members.Count(member => member.IsFitting);
            if (routeFittingCount > 0)
            {
                fittingGroups++;
                fittingMembers += routeFittingCount;
            }

            var elements = new List<Element>(route.Members.Count);
            string? missingMember = null;
            foreach (DrofusQueuedMember member in route.Members)
            {
                Element? element = doc.GetElement(member.UniqueId);
                if (element is null || element.Id.Value != member.ElementId)
                {
                    missingMember = member.ElementId + ": kømedlem eller UniqueId mangler i aktiv modell.";
                    break;
                }
                elements.Add(element);
            }
            if (missingMember is not null)
            {
                blockedGroups++;
                log.Add(route.Route + ": hoppet over; " + missingMember);
                continue;
            }

            DrofusQueuedRoute liveRoute = DrofusRouteQueueStore.RestoreSelectionRoute(route);
            try
            {
                liveRoute.Members = elements.Select(ReadMember).ToList();
            }
            catch (InvalidDataException exception)
            {
                blockedGroups++;
                log.Add(route.Route + ": hoppet over; ferske kømedlemsdata er ugyldige: " + exception.Message);
                continue;
            }

            if (!DrofusRouteQueueStore.TryGetAppliedRouteFasitMark(liveRoute, confirmedMarks,
                    out string fasitMark, out string sourceIssue))
            {
                blockedGroups++;
                log.Add(route.Route + ": hoppet over; " + sourceIssue);
                continue;
            }

            string? routeIssue = Check(doc, liveRoute, targetView: queueView);
            if (routeIssue is not null)
            {
                blockedGroups++;
                log.Add(route.Route + ": hoppet over; live kontroll av Applied-gruppen feilet: " + routeIssue);
                continue;
            }

            var changes = new List<(Element Element, Parameter Parameter, string Before)>();
            string? writeIssue = null;
            foreach (Element element in elements)
            {
                Parameter parameter;
                try
                {
                    parameter = StringParameter(element, "FOB_Merkestreng");
                }
                catch (InvalidDataException exception)
                {
                    writeIssue = element.Id.Value + ": " + exception.Message;
                    break;
                }

                if (parameter.Element.Id != element.Id)
                {
                    writeIssue = element.Id.Value + ": FOB_Merkestreng er ikke en instansparameter.";
                    break;
                }

                string before = parameter.AsString() ?? "";
                if (StringComparer.Ordinal.Equals(before, fasitMark)) continue;
                if (parameter.IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    writeIssue = element.Id.Value + ": FOB_Merkestreng er skrivebeskyttet eller elementet eies av en annen bruker.";
                    break;
                }
                changes.Add((element, parameter, before));
            }

            if (writeIssue is not null)
            {
                blockedGroups++;
                log.Add(route.Route + ": hoppet over; " + writeIssue);
                continue;
            }
            if (changes.Count == 0)
            {
                unchangedGroups++;
                log.Add(route.Route + ": alle " + elements.Count + " merker samsvarer allerede med fasit " + fasitMark + ".");
                continue;
            }

            plans.Add(new AppliedFasitMarkPlan(route, elements.ToArray(), fasitMark, changes));
            foreach (var change in changes)
                log.Add(route.Route + ": planlagt ElementId " + change.Element.Id.Value + " FOB_Merkestreng '"
                    + change.Before + "' -> '" + fasitMark + "'.");
        }

        int changedMembers = plans.Sum(plan => plan.Changes.Count);
        log.Add("Fasitmerkeplan: Applied=" + appliedRoutes.Length
            + "; planlagte grupper=" + plans.Count + "; planlagte medlemmer=" + changedMembers
            + "; grupper med fittings=" + fittingGroups + " (" + fittingMembers + " fittings)"
            + "; uavklarte grupper utelatt=" + blockedGroups
            + "; allerede riktige grupper=" + unchangedGroups + ".");
        if (previewOnly || plans.Count == 0) return;

        var beforeStates = new Dictionary<string,
            (string State, string Mark, long ParameterId, int OccurrenceId, bool Hidden)>(StringComparer.Ordinal);
        foreach (AppliedFasitMarkPlan plan in plans)
        {
            foreach (Element element in plan.Elements)
            {
                Parameter parameter = StringParameter(element, "FOB_Merkestreng");
                if (parameter.Element.Id != element.Id)
                    throw new InvalidDataException(element.Id.Value + ": FOB_Merkestreng er ikke en instansparameter.");
                beforeStates.Add(element.UniqueId, (State(element), parameter.AsString() ?? "",
                    parameter.Id.Value, OccurrenceId(element), element.IsHidden(queueView)));
            }
        }

        string originalQueue = File.ReadAllText(queuePath, Encoding.UTF8);
        using var group = new TransactionGroup(doc, "Synkroniser Applied-kømerker fra dRofus-fasit");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Fasitmerkesynkroniseringsgruppen kunne ikke startes.");
        bool queueSaveAttempted = false;
        bool completed = false;
        EventHandler<DialogBoxShowingEventArgs> checkoutDialog = (_, args) =>
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normalized = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (normalized.Contains("tryingtocheckoutalargenumberofelements"))
                log.Add("Fasitmerke-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                    + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
            else if (normalized.Contains("checkout") && normalized.Contains("workset"))
                log.Add("Uavklart fasitmerke-checkout: " + task.Message);
        };
        ui.DialogBoxShowing += checkoutDialog;
        try
        {
            using (var transaction = new Transaction(doc, "Sett FOB_Merkestreng fra dRofus-fasit på Applied-køgrupper"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Fasitmerkesynkroniseringstransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                foreach (AppliedFasitMarkPlan plan in plans)
                {
                    foreach (var change in plan.Changes)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!StringComparer.Ordinal.Equals(change.Parameter.AsString() ?? "", change.Before)
                            || !change.Parameter.Set(plan.FasitMark))
                            throw new InvalidOperationException(change.Element.Id.Value
                                + ": FOB_Merkestreng ble endret under forhåndskontrollen eller kunne ikke skrives.");
                    }
                }

                TransactionStatus status = transaction.Commit();
                log.Add("Fasitmerkesynkroniseringstransaksjon=" + status + ".");
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Fasitmerkesynkroniseringstransaksjonen ble ikke committed.");
            }

            foreach (AppliedFasitMarkPlan plan in plans)
            {
                foreach (Element element in plan.Elements)
                {
                    var before = beforeStates[element.UniqueId];
                    Parameter parameter = StringParameter(element, "FOB_Merkestreng");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", plan.FasitMark)
                        || !DrofusRouteQueueStore.StateMatchesExceptParameters(before.State, State(element),
                            element.Id.Value, before.ParameterId, (long)BuiltInParameter.EDITED_BY)
                        || OccurrenceId(element) != before.OccurrenceId
                        || element.IsHidden(queueView) != before.Hidden)
                        throw new InvalidOperationException(element.Id.Value
                            + ": etterkontroll feilet; endring av andre data, occurrence-ID eller køsynlighet ble oppdaget.");
                }

                plan.Route.Members = plan.Elements.Select(ReadMember).ToList();
                plan.Route.LastUpdatedAt = DateTime.Now;
                string detail = "Applied-gruppens FOB_Merkestreng synkronisert fra dRofus-fasit " + plan.FasitMark + ".";
                plan.Route.Detail = string.IsNullOrWhiteSpace(plan.Route.Detail)
                    ? detail : plan.Route.Detail + " | " + detail;
            }

            queueSaveAttempted = true;
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            UpdateFasitColors(ui, doc, confirmedMarks.Values.ToHashSet(StringComparer.Ordinal),
                token, log, SelectFasitColorView(doc, queueView, log));
            TransactionStatus groupStatus = group.Assimilate();
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Fasitmerkesynkroniseringsgruppen ble ikke committed.");
            completed = true;
            log.Add("Fasitmerkesynkronisering fullført: " + plans.Count + " køgrupper og "
                + changedMembers + " FOB_Merkestreng-verdier oppdatert. Sekvens, romdata, occurrence-ID-er, "
                + "køsynlighet og geometri ble bevart; modellen er ikke lagret eller synkronisert.");
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus status = group.RollBack();
                log.Add("Fasitmerkesynkroniseringsgruppe rollback=" + status);
                if (status != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("Fasitmerkesynkroniseringsgruppen kunne ikke tilbakeføres.");
                else if (exception is not Autodesk.Revit.Exceptions.RegenerationFailedException)
                {
                    foreach (var snapshot in beforeStates)
                    {
                        Element? element = doc.GetElement(snapshot.Key);
                        if (element is null || !StringComparer.Ordinal.Equals(Text(element, "FOB_Merkestreng"), snapshot.Value.Mark)
                            || !DrofusRouteQueueStore.StateMatchesExceptParameter(snapshot.Value.State,
                                State(element), element.Id.Value, (long)BuiltInParameter.EDITED_BY)
                            || OccurrenceId(element) != snapshot.Value.OccurrenceId
                            || element.IsHidden(queueView) != snapshot.Value.Hidden)
                        {
                            rollbackException = new InvalidOperationException(
                                "Fasitmerkesynkroniseringens tilbakeføring bestod ikke etterkontrollen.");
                            break;
                        }
                    }
                }
            }
            try
            {
                if (queueSaveAttempted
                    && !string.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue, StringComparison.Ordinal))
                {
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                    log.Add("Køregisteret ble gjenopprettet etter mislykket fasitmerkesynkronisering.");
                }
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("Fasitmerkesynkroniseringen feilet, og køregisteret kunne ikke gjenopprettes.",
                    exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("Fasitmerkesynkroniseringen feilet, og modelltilbakeføringen kunne ikke bekreftes.",
                    exception, rollbackException);
            throw;
        }
        finally
        {
            ui.DialogBoxShowing -= checkoutDialog;
        }
    }

    private static void SyncFasitOccurrenceAndMark(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, string queuePath, string reports, IReadOnlyDictionary<int, string> confirmedByOccurrence,
        bool previewOnly, CancellationToken token, List<string> log)
    {
        var filter = new ElementMulticategoryFilter(new[] {
            BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting
        });
        Element[] all = new FilteredElementCollector(doc).WherePasses(filter)
            .WhereElementIsNotElementType().ToElements()
            .OrderBy(element => element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting ? 1 : 0)
            .ThenBy(element => element.Id.Value).ToArray();
        var rows = new List<string[]>();
        var rowsByUniqueId = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var candidates = new List<(Element Element, Parameter? OccurrenceParameter, int? OccurrenceId,
            Parameter? MarkParameter, string? Mark, string? Issue)>();
        int unknownScope = 0;

        string[] NewRow(Element element, string enterprise) =>
            new[] { element.Id.Value.ToString(CultureInfo.InvariantCulture), element.UniqueId,
                element.Category?.Name ?? "", enterprise, "", "", "", "", "", "", "", "" };

        foreach (Element element in all)
        {
            token.ThrowIfCancellationRequested();
            IList<Parameter> enterprises = element.GetParameters("FOB_Entreprise");
            if (enterprises.Count == 1 && enterprises[0].StorageType == StorageType.String
                && enterprises[0].Element.Id == element.Id
                && !string.IsNullOrWhiteSpace(enterprises[0].AsString())
                && !StringComparer.Ordinal.Equals(enterprises[0].AsString(), "K5B"))
                continue;

            string enterprise = enterprises.Count == 1 && enterprises[0].StorageType == StorageType.String
                ? enterprises[0].AsString() ?? "" : "<mangler/duplisert/feil type>";
            string[] row = NewRow(element, enterprise);
            rows.Add(row);
            rowsByUniqueId.Add(element.UniqueId, row);
            if (enterprises.Count != 1 || enterprises[0].StorageType != StorageType.String
                || enterprises[0].Element.Id != element.Id
                || !StringComparer.Ordinal.Equals(enterprises[0].AsString(), "K5B"))
            {
                row[10] = "Blokkert";
                row[11] = "FOB_Entreprise må være én tekst-instansparameter med eksakt verdi K5B.";
                unknownScope++;
                continue;
            }

            Parameter? occurrenceParameter = null;
            int? occurrenceId = null;
            Parameter? markParameter = null;
            string? mark = null;
            var issues = new List<string>();
            try
            {
                occurrenceParameter = OccurrenceParameter(element);
                if (occurrenceParameter.Element.Id != element.Id)
                    throw new InvalidOperationException("drofus_occurrence_id er ikke en instansparameter.");
                occurrenceId = occurrenceParameter.AsInteger();
            }
            catch (InvalidOperationException exception)
            {
                occurrenceParameter = null;
                issues.Add(exception.Message);
            }
            try
            {
                markParameter = StringParameter(element, "FOB_Merkestreng");
                if (markParameter.Element.Id != element.Id)
                    throw new InvalidOperationException("FOB_Merkestreng er ikke en instansparameter.");
                mark = markParameter.AsString() ?? "";
            }
            catch (InvalidOperationException exception)
            {
                markParameter = null;
                issues.Add(exception.Message);
            }
            candidates.Add((element, occurrenceParameter, occurrenceId, markParameter, mark,
                issues.Count == 0 ? null : string.Join(" ", issues)));
            if (occurrenceId is > 0) row[4] = occurrenceId.Value.ToString(CultureInfo.InvariantCulture);
            if (mark is not null) row[5] = mark;
        }

        var modelOccurrenceCounts = candidates.Where(candidate => candidate.OccurrenceId is > 0)
            .GroupBy(candidate => candidate.OccurrenceId!.Value)
            .ToDictionary(group => group.Key, group => group.Count());
        var modelMarkCounts = candidates.Where(candidate => candidate.Mark is not null)
            .GroupBy(candidate => candidate.Mark!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        Dictionary<string, int[]> confirmedByMark =
            DrofusRouteQueueStore.IndexConfirmedOccurrencesByMark(confirmedByOccurrence);
        var queuedMembers = queue.Routes.SelectMany(route => route.Members.Select(member => (Route: route, Member: member)))
            .ToLookup(entry => entry.Member.UniqueId, StringComparer.Ordinal);
        var plans = new List<FasitModelOccurrencePlan>();
        int blocked = unknownScope, unchanged = 0;

        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            string[] row = rowsByUniqueId[candidate.Element.UniqueId];
            if (candidate.Issue is not null || candidate.OccurrenceParameter is null
                || candidate.OccurrenceId is null || candidate.MarkParameter is null || candidate.Mark is null)
            {
                row[10] = "Blokkert";
                row[11] = candidate.Issue ?? "Occurrence-ID eller merkestreng kunne ikke leses entydig.";
                blocked++;
                continue;
            }

            FasitOccurrenceResolution resolution = DrofusRouteQueueStore.PlanFasitOccurrenceSync(
                candidate.OccurrenceId.Value, candidate.Mark, confirmedByOccurrence, confirmedByMark,
                modelOccurrenceCounts, modelMarkCounts);
            if (resolution.Issue is not null)
            {
                row[10] = "Blokkert";
                row[11] = resolution.Issue;
                blocked++;
                continue;
            }

            row[6] = resolution.OccurrenceId.ToString(CultureInfo.InvariantCulture);
            row[7] = resolution.Mark;
            row[8] = resolution.OccurrenceId.ToString(CultureInfo.InvariantCulture);
            row[9] = resolution.Mark;
            if (!resolution.UpdateOccurrenceId && !resolution.UpdateMark)
            {
                row[10] = "Allerede riktig";
                unchanged++;
                continue;
            }

            var memberships = queuedMembers[candidate.Element.UniqueId].ToArray();
            string? queueIssue = null;
            foreach (var membership in memberships)
            {
                if (membership.Member.ElementId != candidate.Element.Id.Value
                    || membership.Member.IsFitting != (candidate.Element.Category?.Id.Value
                        == (long)BuiltInCategory.OST_CableTrayFitting))
                {
                    queueIssue = "Kømedlemmets ElementId eller kategoriflagg samsvarer ikke med aktiv modell.";
                    break;
                }
                if (resolution.UpdateOccurrenceId && (membership.Route.OccurrenceIdSnapshot.Count > 0
                    || membership.Route.TransferredOccurrenceId.HasValue
                    || membership.Route.OccurrenceTransferSourceUniqueId is not null
                    || membership.Route.OccurrenceTransferTargetUniqueId is not null))
                {
                    queueIssue = "Occurrence-ID-en inngår i bevart overføringshistorikk; køhistorikken endres ikke.";
                    break;
                }
            }
            if (queueIssue is null && memberships.Length > 0)
            {
                try { _ = ReadMember(candidate.Element); }
                catch (InvalidOperationException exception) { queueIssue = "Køsnapshot kan ikke oppdateres: " + exception.Message; }
            }
            if (queueIssue is not null)
            {
                row[10] = "Blokkert";
                row[11] = queueIssue;
                blocked++;
                continue;
            }

            if (resolution.UpdateOccurrenceId && candidate.OccurrenceParameter.IsReadOnly
                || resolution.UpdateMark && candidate.MarkParameter.IsReadOnly
                || doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, candidate.Element.Id)
                    == CheckoutStatus.OwnedByOtherUser)
            {
                row[10] = "Blokkert";
                row[11] = "Nødvendig parameter er skrivebeskyttet eller elementet eies av en annen bruker.";
                blocked++;
                continue;
            }

            var plan = new FasitModelOccurrencePlan(candidate.Element, candidate.OccurrenceParameter,
                candidate.MarkParameter, candidate.OccurrenceId.Value, candidate.Mark, resolution.OccurrenceId,
                resolution.Mark, resolution.UpdateOccurrenceId, resolution.UpdateMark);
            plans.Add(plan);
            row[10] = "Planlagt";
            row[11] = "Forekomst-ID/merkestreng følger fasit.";
            log.Add("Planlagt ElementId " + candidate.Element.Id.Value + ": occurrence "
                + candidate.OccurrenceId.Value + " -> " + resolution.OccurrenceId + "; FOB_Merkestreng '"
                + candidate.Mark + "' -> '" + resolution.Mark + "'.");
        }

        int occurrenceUpdates = plans.Count(plan => plan.UpdateOccurrenceId);
        int markUpdates = plans.Count(plan => plan.UpdateMark);
        int queuedUpdateCount = plans.Count(plan => queuedMembers[plan.Element.UniqueId].Any());
        log.Add("Fasitplan: alle kategorier OST_CableTray/OST_CableTrayFitting, alle view/faser; eksakt K5B="
            + candidates.Count + "; ID-endringer=" + occurrenceUpdates + "; merkendringer=" + markUpdates
            + "; elementer allerede riktige=" + unchanged + "; blokkerte/utenfor avklart entreprise="
            + blocked + " (uavklart entreprise=" + unknownScope + "); berørte kømedlemmer="
            + queuedUpdateCount + ".");
        foreach (string[] row in rows.Where(row => row[10] == "Blokkert").Take(20))
            log.Add("Blokkert ElementId " + row[0] + ": " + row[11]);
        if (previewOnly) return;

        string reportPath = Path.Combine(reports, "FBU BAS fasit forekomst og merke "
            + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + ".xlsx");
        if (plans.Count > 0)
        {
            var beforeStates = all.ToDictionary(element => element.UniqueId, element => State(element),
                StringComparer.Ordinal);
            View[] views = new[] { doc.ActiveView, queueView }.DistinctBy(view => view.Id.Value).ToArray();
            var hiddenBefore = all.ToDictionary(element => element.UniqueId,
                element => views.Select(view => element.IsHidden(view)).ToArray(), StringComparer.Ordinal);
            var allowedParameterIds = plans.ToDictionary(plan => plan.Element.UniqueId,
                plan => new[] { plan.OccurrenceParameter.Id.Value, plan.MarkParameter.Id.Value,
                    (long)BuiltInParameter.EDITED_BY }, StringComparer.Ordinal);
            var plansByUniqueId = plans.ToDictionary(plan => plan.Element.UniqueId, StringComparer.Ordinal);
            string originalQueue = File.ReadAllText(queuePath, Encoding.UTF8);
            var queueStructure = queue.Routes.ToDictionary(route => route.Route,
                route => (route.Status, route.RepresentativeUniqueId,
                    Members: string.Join("\n", route.Members.Select(member => member.UniqueId))),
                StringComparer.Ordinal);
            using var group = new TransactionGroup(doc, "Synkroniser occurrence-ID og merkestreng fra STA FBU-fasit");
            if (group.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Fasit-ID-/merkegruppen kunne ikke startes.");
            bool queueSaveAttempted = false;
            bool completed = false;
            EventHandler<DialogBoxShowingEventArgs> checkoutDialog = (_, args) =>
            {
                if (args is not TaskDialogShowingEventArgs task) return;
                string normalized = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                if (normalized.Contains("tryingtocheckoutalargenumberofelements"))
                    log.Add("Fasit-ID-/merke-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                        + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
                else if (normalized.Contains("checkout") && normalized.Contains("workset"))
                    log.Add("Uavklart fasit-ID-/merke-checkout: " + task.Message);
            };
            ui.DialogBoxShowing += checkoutDialog;
            try
            {
                if (!StringComparer.Ordinal.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue))
                    throw new InvalidOperationException("Køregisteret ble endret etter forhåndskontrollen.");
                using (var transaction = new Transaction(doc, "Sett K5B occurrence-ID og FOB_Merkestreng fra fasit"))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Fasit-ID-/merke-transaksjonen kunne ikke startes.");
                    transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                        .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                    foreach (FasitModelOccurrencePlan plan in plans)
                    {
                        token.ThrowIfCancellationRequested();
                        if (plan.OccurrenceParameter.AsInteger() != plan.BeforeOccurrenceId
                            || !StringComparer.Ordinal.Equals(plan.MarkParameter.AsString() ?? "", plan.BeforeMark))
                            throw new InvalidOperationException(plan.Element.Id.Value
                                + ": occurrence-ID eller merkestreng ble endret etter forhåndskontrollen.");
                        if (plan.UpdateOccurrenceId && !plan.OccurrenceParameter.Set(plan.ExpectedOccurrenceId))
                            throw new InvalidOperationException(plan.Element.Id.Value + ": occurrence-ID kunne ikke skrives.");
                        if (plan.UpdateMark && !plan.MarkParameter.Set(plan.ExpectedMark))
                            throw new InvalidOperationException(plan.Element.Id.Value + ": FOB_Merkestreng kunne ikke skrives.");
                    }
                    TransactionStatus status = transaction.Commit();
                    log.Add("Fasit-ID-/merke-transaksjon=" + status + ".");
                    if (status != TransactionStatus.Committed)
                        throw new InvalidOperationException("Fasit-ID-/merke-transaksjonen ble ikke committed.");
                }

                Element[] after = new FilteredElementCollector(doc).WherePasses(filter)
                    .WhereElementIsNotElementType().ToElements().ToArray();
                if (!beforeStates.Keys.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(after.Select(element => element.UniqueId)))
                    throw new InvalidOperationException("Elementmedlemskapet i kabelbro-/fittingkategoriene ble endret.");
                foreach (Element element in after)
                {
                    token.ThrowIfCancellationRequested();
                    bool stateMatches = allowedParameterIds.TryGetValue(element.UniqueId, out long[]? allowed)
                        && allowed is not null
                        ? DrofusRouteQueueStore.StateMatchesExceptParameters(beforeStates[element.UniqueId],
                            State(element), element.Id.Value, allowed)
                        : StringComparer.Ordinal.Equals(beforeStates[element.UniqueId], State(element));
                    if (!stateMatches || views.Where((view, index) =>
                        element.IsHidden(view) != hiddenBefore[element.UniqueId][index]).Any())
                        throw new InvalidOperationException("Uventet parameter-, geometri- eller synlighetsendring på ElementId "
                            + element.Id.Value + ".");
                }

                foreach (FasitModelOccurrencePlan plan in plans)
                {
                    if (plan.OccurrenceParameter.AsInteger() != plan.ExpectedOccurrenceId
                        || !StringComparer.Ordinal.Equals(plan.MarkParameter.AsString() ?? "", plan.ExpectedMark))
                        throw new InvalidOperationException(plan.Element.Id.Value
                            + ": separat etterkontroll av occurrence-ID/merkestreng feilet.");
                }

                int refreshedQueueMembers = 0;
                foreach (DrofusQueuedRoute route in queue.Routes)
                {
                    for (int index = 0; index < route.Members.Count; index++)
                    {
                        DrofusQueuedMember member = route.Members[index];
                        if (!plansByUniqueId.TryGetValue(member.UniqueId, out FasitModelOccurrencePlan? plan)
                            || plan is null) continue;
                        if (member.ElementId != plan.Element.Id.Value)
                            throw new InvalidOperationException("Kømedlemmets ElementId avviker for UniqueId " + member.UniqueId + ".");
                        route.Members[index] = ReadMember(plan.Element);
                        refreshedQueueMembers++;
                    }
                }
                DrofusRouteQueueStore.Validate(queue);
                foreach (DrofusQueuedRoute route in queue.Routes)
                {
                    var expectedStructure = queueStructure[route.Route];
                    if (route.Status != expectedStructure.Status
                        || route.RepresentativeUniqueId != expectedStructure.RepresentativeUniqueId
                        || string.Join("\n", route.Members.Select(member => member.UniqueId)) != expectedStructure.Members)
                        throw new InvalidOperationException("Køens medlemskap, representant eller status ble endret for "
                            + route.Route + ".");
                }
                if (refreshedQueueMembers > 0)
                {
                    queueSaveAttempted = true;
                    DrofusRouteQueueStore.Save(queuePath, queue, reports);
                    DrofusRouteQueue reloaded = DrofusRouteQueueStore.Load(queuePath, doc.PathName,
                        DrofusRouteQueueStore.FbuViewUid);
                    if (reloaded.Routes.Count != queueStructure.Count)
                        throw new InvalidOperationException("Køens gruppetall ble endret ved snapshotoppdateringen.");
                    foreach (DrofusQueuedRoute route in reloaded.Routes)
                    {
                        if (!queueStructure.TryGetValue(route.Route, out var expectedStructure)
                            || route.Status != expectedStructure.Status
                            || route.RepresentativeUniqueId != expectedStructure.RepresentativeUniqueId
                            || string.Join("\n", route.Members.Select(member => member.UniqueId))
                                != expectedStructure.Members)
                            throw new InvalidOperationException("Køens medlemskap, representant eller status ble endret for "
                                + route.Route + ".");
                        DrofusQueuedRoute inMemory = queue.Routes.Single(candidate => candidate.Route == route.Route);
                        if (!route.SelectionMarkSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                                .SequenceEqual(inMemory.SelectionMarkSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                            || !route.SelectionSequenceSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                                .SequenceEqual(inMemory.SelectionSequenceSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                            || !route.SelectionRoomNameSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                                .SequenceEqual(inMemory.SelectionRoomNameSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                            || !route.SelectionRoomFunctionNoSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                                .SequenceEqual(inMemory.SelectionRoomFunctionNoSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                            || !route.OccurrenceIdSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                                .SequenceEqual(inMemory.OccurrenceIdSnapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)))
                            throw new InvalidOperationException("Køens undo-/occurrence-snapshots ble endret for "
                                + route.Route + ".");
                    }
                    foreach (FasitModelOccurrencePlan plan in plans)
                    {
                        foreach (DrofusQueuedRoute route in reloaded.Routes.Where(route =>
                            route.Members.Any(member => member.UniqueId == plan.Element.UniqueId)))
                        {
                            DrofusQueuedMember member = route.Members.Single(candidate =>
                                candidate.UniqueId == plan.Element.UniqueId);
                            if (member.ElementId != plan.Element.Id.Value
                                || member.OccurrenceId != plan.ExpectedOccurrenceId
                                || !StringComparer.Ordinal.Equals(member.Mark, plan.ExpectedMark)
                                || !StringComparer.Ordinal.Equals(member.State, State(plan.Element)))
                                throw new InvalidOperationException("Køsnapshot etterkontroll feilet for ElementId "
                                    + plan.Element.Id.Value + ".");
                        }
                    }
                }

                if (markUpdates > 0)
                    UpdateFasitColors(ui, doc, confirmedByOccurrence.Values.ToHashSet(StringComparer.Ordinal),
                        token, log, SelectFasitColorView(doc, queueView, log));

                TransactionStatus groupStatus = group.Assimilate();
                if (groupStatus != TransactionStatus.Committed)
                    throw new InvalidOperationException("Fasit-ID-/merkegruppen ble ikke committed.");
                completed = true;
                log.Add("Fasit-synk fullført: " + occurrenceUpdates + " occurrence-ID-er og " + markUpdates
                    + " merkestrenger oppdatert; " + refreshedQueueMembers
                    + " kømedlemssnapshots oppdatert. Gruppestatus og medlemskap er uendret; undo-snapshots er bevart. "
                    + "Modellen er ikke lagret eller synkronisert.");
                foreach (FasitModelOccurrencePlan plan in plans)
                {
                    string[] row = rowsByUniqueId[plan.Element.UniqueId];
                    row[8] = plan.OccurrenceParameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                    row[9] = plan.MarkParameter.AsString() ?? "";
                    row[10] = "Oppdatert og verifisert";
                }
            }
            catch (Exception exception)
            {
                if (completed) throw;
                Exception? rollbackException = null;
                if (group.GetStatus() == TransactionStatus.Started)
                {
                    TransactionStatus status = group.RollBack();
                    log.Add("Fasit-ID-/merkegruppe rollback=" + status + ".");
                    if (status != TransactionStatus.RolledBack)
                        rollbackException = new InvalidOperationException("Fasit-ID-/merkegruppen kunne ikke tilbakeføres.");
                    else if (exception is not Autodesk.Revit.Exceptions.RegenerationFailedException)
                    {
                        foreach (Element element in all)
                        {
                            Element? restored = doc.GetElement(element.UniqueId);
                            bool stateMatches = false;
                            if (restored is not null)
                            {
                                stateMatches = plansByUniqueId.TryGetValue(restored.UniqueId,
                                    out FasitModelOccurrencePlan? plan) && plan is not null
                                    ? DrofusRouteQueueStore.StateMatchesExceptParameters(beforeStates[element.UniqueId],
                                        State(restored), restored.Id.Value, plan.OccurrenceParameter.Id.Value,
                                        plan.MarkParameter.Id.Value, (long)BuiltInParameter.EDITED_BY)
                                        && OccurrenceId(restored) == plan.BeforeOccurrenceId
                                        && StringComparer.Ordinal.Equals(Text(restored, "FOB_Merkestreng"), plan.BeforeMark)
                                    : StringComparer.Ordinal.Equals(beforeStates[element.UniqueId], State(restored));
                            }
                            if (!stateMatches || views.Where((view, index) =>
                                restored!.IsHidden(view) != hiddenBefore[element.UniqueId][index]).Any())
                            {
                                rollbackException = new InvalidOperationException(
                                    "Fasit-ID-/merkegruppens modelltilbakeføring bestod ikke etterkontrollen.");
                                break;
                            }
                        }
                    }
                }
                try
                {
                    if (queueSaveAttempted
                        && !StringComparer.Ordinal.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue))
                    {
                        DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                        log.Add("Køregisteret ble gjenopprettet etter mislykket fasit-ID-/merkesynk.");
                    }
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException("Fasit-ID-/merkesynk feilet, og køregisteret kunne ikke gjenopprettes.",
                        exception, restoreException);
                }
                if (rollbackException is not null)
                    throw new AggregateException("Fasit-ID-/merkesynk feilet, og modelltilbakeføringen kunne ikke bekreftes.",
                        exception, rollbackException);
                throw;
            }
            finally
            {
                ui.DialogBoxShowing -= checkoutDialog;
            }
        }

        try
        {
            ExcelListReportWriter.Write(reportPath, "Fasitkontroll", new[] {
                "ElementId", "UniqueId", "Revit-kategori", "FOB_Entreprise", "Occurrence-ID før",
                "FOB_Merkestreng før", "Fasit occurrence-ID", "Fasit FOB_Merkestreng",
                "Occurrence-ID etter", "FOB_Merkestreng etter", "Status", "Årsak"
            }, rows);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("Fasit-ID-/merkesynken er committed/verifisert, men Excel-rapporten feilet: "
                + reportPath, exception);
        }
        log.Add("Excel-rapport: " + reportPath + " (tidligere rapporter beholdt).");
    }

    private static void ApplyRegisteredSelection(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, string queuePath, string reports, IReadOnlyList<DrofusQueuedRoute> routes,
        CancellationToken token, List<string> log, bool requireApplied = false)
    {
        queue.Routes.AddRange(routes.Where(route => !queue.Routes.Contains(route)));
        DrofusRouteQueueStore.Save(queuePath, queue, reports);
        var issues = routes.ToDictionary(route => route, route => Check(doc, route, targetView: queueView));
        foreach (var route in routes)
        {
            string? issue = issues[route] ?? Check(doc, route, targetView: queueView);
            if (issue is not null)
            {
                if (requireApplied)
                    throw new InvalidOperationException("RegisterAndColor kunne ikke skjule gruppen: " + issue);
                route.Status = "Blocked";
                route.Detail = issue;
                log.Add(route.Route + ": registrert, men automatisk skjuling blokkert: " + issue);
            }
            else
            {
                Apply(ui, doc, route, token, log, queueView);
                route.Status = "Applied";
                route.Detail = route.SelectionMarkSnapshot.Count > 0
                    ? route.SelectionRoomNameSnapshot.Count > 0
                        ? "RegisterAndColor overførte fasitbekreftet merkestreng, satte sekvens fra siste del, fylte bare manglende romtekst fra occurrence-representanten og skjulte ekstramedlemmer."
                        : route.SelectionSequenceSnapshot.Count > 0
                            ? "RegisterAndColor overførte fasitbekreftet merkestreng, satte sekvens fra siste del og skjulte ekstramedlemmer; øvrige parametere er uendret."
                            : "RegisterAndColor overførte fasitbekreftet merkestreng og skjulte ekstramedlemmer; øvrige parametere er uendret."
                    : "RegisterSelection skjulte ekstrasegmentene i KS dRofus kabelbroer; parametere er uendret.";
                log.Add(route.Route + ": registrert og automatisk skjult.");
            }
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
        }
    }

    // Fittings i markeringen kan ikke være kømedlemmer (kategorien er skjult i køviewet); de får samme
    // merkestreng og sekvens som kabelbroene i samme kjøring, uten kø eller skjuling.
    private static void RegisterAndColor(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, string queuePath, string reports, IReadOnlyDictionary<int, string> confirmedMarks,
        CancellationToken token, List<string> log)
    {
        SetPhysicalMarkDashes(doc, log);
        RegisterAndColorCore(ui, doc, queue, queueView, queuePath, reports, confirmedMarks, token, log);
    }

    // FOB_FysiskMerke skal alltid være "--" på alle kabelbroer og fittings i hele modellen; kontrolleres ved hver kjøring.
    private static void SetPhysicalMarkDashes(Document doc, List<string> log)
    {
        const string dash = "--";
        var elements = new List<Element>();
        foreach (var category in new[] { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting })
            elements.AddRange(new FilteredElementCollector(doc).OfCategory(category).WhereElementIsNotElementType());
        var changes = new List<(Element Element, Parameter Parameter, string Old)>();
        int skipped = 0;
        foreach (Element element in elements.ToList())
        {
            Parameter? parameter = element.LookupParameter("FOB_FysiskMerke");
            if (parameter == null || parameter.StorageType != StorageType.String)
            {
                elements.Remove(element);
                continue;
            }
            string old = parameter.AsString() ?? "";
            if (old == dash) continue;
            if (parameter.IsReadOnly || doc.IsWorkshared
                && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
            {
                skipped++;
                log.Add("FOB_FysiskMerke kan ikke skrives på ElementId " + element.Id.Value + " (skrivebeskyttet eller eid av annen bruker).");
                elements.Remove(element);
                continue;
            }
            changes.Add((element, parameter, old));
        }
        if (changes.Count > 0)
        {
            using var transaction = new Transaction(doc, "Sett FOB_FysiskMerke til -- på kabelbroer og fittings");
            transaction.Start();
            foreach (var change in changes)
                if (!change.Parameter.Set(dash))
                    throw new InvalidOperationException("FOB_FysiskMerke ble ikke satt på " + change.Element.Id.Value + ".");
            if (transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("FOB_FysiskMerke-transaksjonen ble ikke committed.");
        }
        if (elements.Any(element => Text(element, "FOB_FysiskMerke") != dash))
            throw new InvalidOperationException("FOB_FysiskMerke ble ikke bekreftet som '--' på alle kabelbroer og fittings.");
        foreach (var change in changes)
            log.Add("RegisterAndColor " + change.Element.Id.Value + ": FOB_FysiskMerke '" + change.Old + "' -> '" + dash + "'.");
        log.Add("FOB_FysiskMerke '--' bekreftet på " + elements.Count + " kabelbroer/fittings; " + changes.Count + " endret; " + skipped + " kunne ikke skrives.");
    }

    private static void RegisterAndColorCore(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, string queuePath, string reports, IReadOnlyDictionary<int, string> confirmedMarks,
        CancellationToken token, List<string> log)
    {
        var selection = ui.ActiveUIDocument.Selection;
        var originalIds = selection.GetElementIds().ToList();
        var fittings = originalIds.Select(id => doc.GetElement(id))
            .Where(element => element?.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)
            .Cast<Element>().ToList();
        if (fittings.Count == 0)
        {
            RegisterAndColorTrays(ui, doc, queue, queueView, queuePath, reports, confirmedMarks, token, log);
            return;
        }
        var trayIds = originalIds.Where(id => fittings.All(fitting => fitting.Id != id)).ToList();
        if (trayIds.Count == 0)
            throw new InvalidOperationException("Markeringen må inneholde minst én kabelbro i tillegg til fittings.");
        selection.SetElementIds(trayIds);
        var (mark, sequence) = RegisterAndColorTrays(ui, doc, queue, queueView, queuePath, reports, confirmedMarks, token, log);
        selection.SetElementIds(originalIds);
        foreach (Element fitting in fittings)
        {
            string? scope = QueueMemberScope(doc, fitting);
            if (scope is not null) throw new InvalidOperationException(fitting.Id.Value + ": " + scope);
            foreach (string name in new[] { "FOB_Merkestreng", "FOB_Sekvensnummer" })
                if (StringParameter(fitting, name).IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, fitting.Id) == CheckoutStatus.OwnedByOtherUser)
                    throw new InvalidOperationException(name + " kan ikke skrives på fitting " + fitting.Id.Value + ".");
        }
        var before = fittings.ToDictionary(fitting => fitting.Id.Value,
            fitting => (Mark: Text(fitting, "FOB_Merkestreng"), Sequence: Text(fitting, "FOB_Sekvensnummer")));
        using var group = new TransactionGroup(doc, "RegisterAndColor fittings");
        group.Start();
        try
        {
            using (var transaction = new Transaction(doc, "Sett merkestreng og sekvens på fittings"))
            {
                transaction.Start();
                foreach (Element fitting in fittings)
                {
                    Parameter markParameter = StringParameter(fitting, "FOB_Merkestreng");
                    Parameter sequenceParameter = StringParameter(fitting, "FOB_Sekvensnummer");
                    if ((markParameter.AsString() ?? "") != mark && !markParameter.Set(mark))
                        throw new InvalidOperationException("FOB_Merkestreng ble ikke satt på " + fitting.Id.Value + ".");
                    if ((sequenceParameter.AsString() ?? "") != sequence && !sequenceParameter.Set(sequence))
                        throw new InvalidOperationException("FOB_Sekvensnummer ble ikke satt på " + fitting.Id.Value + ".");
                }
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Fitting-transaksjonen ble ikke committed.");
            }
            if (fittings.Any(fitting => Text(fitting, "FOB_Merkestreng") != mark || Text(fitting, "FOB_Sekvensnummer") != sequence))
                throw new InvalidOperationException("Merkestreng eller sekvens ble ikke bekreftet på alle fittings.");
            UpdateFasitColors(ui, doc, confirmedMarks.Values.ToHashSet(StringComparer.Ordinal), token, log);
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Fitting-gruppen ble ikke committed.");
        }
        catch
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            log.Add("Fittings ble tilbakeført; kabelbroene er registrert som vanlig.");
            throw;
        }
        foreach (Element fitting in fittings)
            log.Add("RegisterAndColor fitting " + fitting.Id.Value + ": FOB_Merkestreng '" + before[fitting.Id.Value].Mark
                + "' -> '" + mark + "'; FOB_Sekvensnummer '" + before[fitting.Id.Value].Sequence + "' -> '" + sequence + "'.");
    }

    private static (string Mark, string Sequence) RegisterAndColorTrays(UIApplication ui, Document doc,
        DrofusRouteQueue queue, View queueView, string queuePath, string reports,
        IReadOnlyDictionary<int, string> confirmedMarks, CancellationToken token, List<string> log)
    {
        if (ui.ActiveUIDocument.Selection.GetElementIds().Count == 1)
            return RegisterAndColorSingleTray(ui, doc, confirmedMarks, token, log);
        string originalQueue = File.ReadAllText(queuePath, Encoding.UTF8);
        var routes = Register(ui, doc, queue, queueView, token, log);
        var route = routes.Single();
        string mark = DrofusRouteQueueStore.GetRegisterAndColorMark(route, confirmedMarks);
        string sequence = DrofusRouteQueueStore.GetRegisterAndColorSequence(mark);
        var source = route.Members.Single(member => member.UniqueId == route.RepresentativeUniqueId);
        int sourceMatches = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
            .WhereElementIsNotElementType().ToElements().Count(element => OccurrenceId(element) == source.OccurrenceId);
        if (sourceMatches != 1)
            throw new InvalidOperationException("Representantens occurrence-ID er ikke entydig i modellen.");
        var elements = route.Members.Select(member => doc.GetElement(member.UniqueId)
            ?? throw new InvalidOperationException("Mangler valgt medlem ved merkestrengsoverføring.")).ToArray();
        var parameters = elements.ToDictionary(element => element.UniqueId,
            element => StringParameter(element, "FOB_Merkestreng"), StringComparer.Ordinal);
        var sequenceParameters = elements.ToDictionary(element => element.UniqueId,
            element => StringParameter(element, "FOB_Sekvensnummer"), StringComparer.Ordinal);
        var roomNameParameters = elements.ToDictionary(element => element.UniqueId,
            element => StringParameter(element, "Romnavn"), StringComparer.Ordinal);
        var roomFunctionNoParameters = elements.ToDictionary(element => element.UniqueId,
            element => StringParameter(element, "dRofus_RoomfunctionNo"), StringComparer.Ordinal);
        Element sourceElement = elements.Single(element => element.UniqueId == source.UniqueId);
        var sourceRoom = (RoomName: Text(sourceElement, "Romnavn"),
            RoomNumber: Text(sourceElement, "dRofus_RoomfunctionNo"));
        var plannedRooms = new Dictionary<string, (string RoomName, string RoomNumber)>(StringComparer.Ordinal);
        var roomNameChanges = new List<(Element Element, Parameter Parameter, string Expected)>();
        var roomFunctionNoChanges = new List<(Element Element, Parameter Parameter, string Expected)>();
        foreach (var element in elements)
        {
            token.ThrowIfCancellationRequested();
            Parameter roomNameParameter = roomNameParameters[element.UniqueId];
            Parameter roomFunctionNoParameter = roomFunctionNoParameters[element.UniqueId];
            if (roomNameParameter.Element.Id != element.Id || roomFunctionNoParameter.Element.Id != element.Id)
                throw new InvalidOperationException("Romparametere må være instansparametere på ElementId " + element.Id.Value + ".");
            int occurrenceId = OccurrenceId(element);
            bool hasPositiveOccurrenceId = occurrenceId > 0;
            string currentRoomName = roomNameParameter.AsString() ?? "";
            string currentRoomFunctionNo = roomFunctionNoParameter.AsString() ?? "";
            var plannedRoom = DrofusRouteQueueStore.PlanRegisterAndColorRoomText(currentRoomName,
                currentRoomFunctionNo, sourceRoom, hasPositiveOccurrenceId);
            plannedRooms.Add(element.UniqueId, plannedRoom);
            bool changesRoomName = !StringComparer.Ordinal.Equals(currentRoomName, plannedRoom.RoomName);
            bool changesRoomFunctionNo = !StringComparer.Ordinal.Equals(currentRoomFunctionNo, plannedRoom.RoomNumber);
            if (hasPositiveOccurrenceId && (changesRoomName || changesRoomFunctionNo))
            {
                var roomLocks = element.GetParameters("drofus_lock_room_relationship");
                if (roomLocks.Count != 1 || roomLocks[0].StorageType != StorageType.Integer)
                    throw new InvalidOperationException("Romlås mangler eller er ikke en entydig heltallsparameter på ElementId "
                        + element.Id.Value + ".");
                if (roomLocks[0].AsInteger() != 0)
                    throw new InvalidOperationException("Romrelasjonen er låst; romtekst bevares på ElementId "
                        + element.Id.Value + ".");
            }
            if (changesRoomName)
            {
                if (roomNameParameter.IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                    throw new InvalidOperationException("Romnavn kan ikke skrives på ElementId " + element.Id.Value + ".");
                roomNameChanges.Add((element, roomNameParameter, plannedRoom.RoomName));
            }
            if (changesRoomFunctionNo)
            {
                if (roomFunctionNoParameter.IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                    throw new InvalidOperationException("dRofus_RoomfunctionNo kan ikke skrives på ElementId "
                        + element.Id.Value + ".");
                roomFunctionNoChanges.Add((element, roomFunctionNoParameter, plannedRoom.RoomNumber));
            }
            if (Text(element, "FOB_Merkestreng") != mark
                && (parameters[element.UniqueId].IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser))
                throw new InvalidOperationException("FOB_Merkestreng kan ikke skrives på ElementId " + element.Id.Value + ".");
            if (Text(element, "FOB_Sekvensnummer") != sequence
                && (sequenceParameters[element.UniqueId].IsReadOnly || doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser))
                throw new InvalidOperationException("FOB_Sekvensnummer kan ikke skrives på ElementId " + element.Id.Value + ".");
        }
        route.SelectionMarkSnapshot = elements.ToDictionary(element => element.UniqueId,
            element => Text(element, "FOB_Merkestreng"), StringComparer.Ordinal);
        route.SelectionSequenceSnapshot = elements.ToDictionary(element => element.UniqueId,
            element => Text(element, "FOB_Sekvensnummer"), StringComparer.Ordinal);
        route.SelectionRoomNameSnapshot = elements.ToDictionary(element => element.UniqueId,
            element => Text(element, "Romnavn"), StringComparer.Ordinal);
        route.SelectionRoomFunctionNoSnapshot = elements.ToDictionary(element => element.UniqueId,
            element => Text(element, "dRofus_RoomfunctionNo"), StringComparer.Ordinal);
        route.SelectionColorViewUniqueId = doc.ActiveView.UniqueId;
        var beforeState = elements.ToDictionary(element => element.UniqueId,
            element => State(element, "FOB_Merkestreng", "FOB_Sekvensnummer", "Romnavn",
                "dRofus_RoomfunctionNo"), StringComparer.Ordinal);
        var beforeHidden = elements.ToDictionary(element => element.UniqueId,
            element => element.IsHidden(queueView), StringComparer.Ordinal);
        using var group = new TransactionGroup(doc, "RegisterAndColor med merkestrengsoverføring");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("RegisterAndColor-gruppen kunne ikke startes.");
        bool queueSaveAttempted = false;
        bool completed = false;
        try
        {
            EventHandler<DialogBoxShowingEventArgs> checkoutDialog = (_, args) =>
            {
                if (args is not TaskDialogShowingEventArgs task) return;
                string normalized = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                if (normalized.Contains("tryingtocheckoutalargenumberofelements"))
                    log.Add("Merkestreng-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                        + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
                else if (normalized.Contains("checkout") && normalized.Contains("workset"))
                    log.Add("Uavklart merkestreng-checkout: " + task.Message);
            };
            ui.DialogBoxShowing += checkoutDialog;
            try
            {
                using var transaction = new Transaction(doc, "Sett fasitmerke, sekvens og manglende romtekst på markeringen");
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Merkestrengtransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                foreach (var element in elements)
                {
                    token.ThrowIfCancellationRequested();
                    Parameter parameter = parameters[element.UniqueId];
                    if ((parameter.AsString() ?? "") != mark && !parameter.Set(mark))
                        throw new InvalidOperationException("FOB_Merkestreng ble ikke satt på " + element.Id.Value + ".");
                    Parameter sequenceParameter = sequenceParameters[element.UniqueId];
                    if ((sequenceParameter.AsString() ?? "") != sequence && !sequenceParameter.Set(sequence))
                        throw new InvalidOperationException("FOB_Sekvensnummer ble ikke satt på " + element.Id.Value + ".");
                }
                foreach (var change in roomNameChanges)
                {
                    token.ThrowIfCancellationRequested();
                    if (!change.Parameter.Set(change.Expected))
                        throw new InvalidOperationException("Romnavn ble ikke satt på " + change.Element.Id.Value + ".");
                }
                foreach (var change in roomFunctionNoChanges)
                {
                    token.ThrowIfCancellationRequested();
                    if (!change.Parameter.Set(change.Expected))
                        throw new InvalidOperationException("dRofus_RoomfunctionNo ble ikke satt på "
                            + change.Element.Id.Value + ".");
                }
                var status = transaction.Commit();
                log.Add("Merkestrengtransaksjon=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Merkestrengtransaksjonen ble ikke committed.");
            }
            finally { ui.DialogBoxShowing -= checkoutDialog; }

            foreach (var element in elements)
            {
                token.ThrowIfCancellationRequested();
                string currentState = State(element, "FOB_Merkestreng", "FOB_Sekvensnummer", "Romnavn",
                    "dRofus_RoomfunctionNo");
                if (Text(element, "FOB_Merkestreng") != mark
                    || Text(element, "FOB_Sekvensnummer") != sequence
                    || !StringComparer.Ordinal.Equals(Text(element, "Romnavn"),
                        plannedRooms[element.UniqueId].RoomName)
                    || !StringComparer.Ordinal.Equals(Text(element, "dRofus_RoomfunctionNo"),
                        plannedRooms[element.UniqueId].RoomNumber)
                    || !DrofusRouteQueueStore.StateMatchesExceptParameter(beforeState[element.UniqueId], currentState,
                        element.Id.Value, (long)BuiltInParameter.EDITED_BY)
                    || element.IsHidden(queueView) != beforeHidden[element.UniqueId])
                    throw new InvalidOperationException("Uventet data- eller synlighetsendring ved merkestrengsoverføring på "
                        + element.Id.Value + "; merke=" + Text(element, "FOB_Merkestreng")
                        + "; sekvens=" + Text(element, "FOB_Sekvensnummer")
                        + "; skjult=" + element.IsHidden(queueView) + " (før=" + beforeHidden[element.UniqueId]
                        + "); " + DescribeStateDifference(beforeState[element.UniqueId], currentState));
            }
            route.Members = elements.Select(ReadMember).ToList();
            queueSaveAttempted = true;
            ApplyRegisteredSelection(ui, doc, queue, queueView, queuePath, reports, routes, token, log, requireApplied: true);
            UpdateFasitColors(ui, doc, confirmedMarks.Values.ToHashSet(StringComparer.Ordinal), token, log);
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("RegisterAndColor-gruppen ble ikke committed.");
            completed = true;
            log.Add("RegisterAndColor: FOB_Merkestreng '" + mark + "' bekreftet på " + elements.Length
                + " valgte medlemmer; " + route.SelectionMarkSnapshot.Count(item => item.Value != mark)
                + " merkeverdier endret. FOB_Sekvensnummer '" + sequence + "' bekreftet på alle medlemmer; "
                + route.SelectionSequenceSnapshot.Count(item => item.Value != sequence)
                + " sekvensverdier endret. Fra occurrence-representant " + source.ElementId
                + " ble " + roomNameChanges.Count + " Romnavn- og " + roomFunctionNoChanges.Count
                + " dRofus_RoomfunctionNo-verdier fylt. Gyldige romverdier, occurrence-ID-er og øvrige parametere er bevart.");
            return (mark, sequence);
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                var status = group.RollBack();
                log.Add("RegisterAndColor rollback=" + status);
                if (status != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("RegisterAndColor kunne ikke rulles tilbake.");
            }
            try
            {
                if (queueSaveAttempted && File.ReadAllText(queuePath, Encoding.UTF8) != originalQueue)
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("RegisterAndColor feilet og køen kunne ikke gjenopprettes.",
                    exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("RegisterAndColor feilet og modelltilbakeføring feilet.", exception, rollbackException);
            ui.ActiveUIDocument.Selection.SetElementIds(elements.Select(element => element.Id).ToList());
            log.Add("Den opprinnelige markeringen ble gjenopprettet etter tilbakeføring.");
            throw;
        }
    }

    // En enkelt kabelbro er sin egen representant: ingen kø, ingen skjuling, bare fasitmerke, sekvens og farger.
    private static (string Mark, string Sequence) RegisterAndColorSingleTray(UIApplication ui, Document doc,
        IReadOnlyDictionary<int, string> confirmedMarks, CancellationToken token, List<string> log)
    {
        Element element = doc.GetElement(ui.ActiveUIDocument.Selection.GetElementIds().Single())
            ?? throw new InvalidOperationException("Mangler valgt element.");
        if (element.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray)
            throw new InvalidOperationException("Enkeltvalg må være en kabelbro (ikke fitting).");
        string? scope = QueueMemberScope(doc, element);
        if (scope is not null) throw new InvalidOperationException(element.Id.Value + ": " + scope);
        int occurrenceId = OccurrenceId(element);
        if (occurrenceId <= 0 || !confirmedMarks.TryGetValue(occurrenceId, out string? mark))
            throw new InvalidOperationException(element.Id.Value + ": occurrence-ID finnes ikke i fasitlisten.");
        string sequence = DrofusRouteQueueStore.GetRegisterAndColorSequence(mark);
        Parameter markParameter = StringParameter(element, "FOB_Merkestreng");
        Parameter sequenceParameter = StringParameter(element, "FOB_Sekvensnummer");
        string oldMark = markParameter.AsString() ?? "";
        string oldSequence = sequenceParameter.AsString() ?? "";
        using var group = new TransactionGroup(doc, "RegisterAndColor enkelt kabelbro");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("RegisterAndColor-gruppen kunne ikke startes.");
        try
        {
            using (var transaction = new Transaction(doc, "Sett fasitmerke og sekvens på enkelt kabelbro"))
            {
                transaction.Start();
                if (oldMark != mark && !markParameter.Set(mark))
                    throw new InvalidOperationException("FOB_Merkestreng ble ikke satt på " + element.Id.Value + ".");
                if (oldSequence != sequence && !sequenceParameter.Set(sequence))
                    throw new InvalidOperationException("FOB_Sekvensnummer ble ikke satt på " + element.Id.Value + ".");
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Merkestrengtransaksjonen ble ikke committed.");
            }
            if (Text(element, "FOB_Merkestreng") != mark || Text(element, "FOB_Sekvensnummer") != sequence)
                throw new InvalidOperationException("Merkestreng eller sekvens ble ikke bekreftet på " + element.Id.Value + ".");
            UpdateFasitColors(ui, doc, confirmedMarks.Values.ToHashSet(StringComparer.Ordinal), token, log);
            if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("RegisterAndColor-gruppen ble ikke committed.");
        }
        catch
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            throw;
        }
        log.Add("RegisterAndColor enkelt kabelbro " + element.Id.Value + ": ikke registrert i køen (ingen medlemmer å skjule). "
            + "FOB_Merkestreng '" + oldMark + "' -> '" + mark + "'; FOB_Sekvensnummer '" + oldSequence + "' -> '" + sequence + "'.");
        return (mark, sequence);
    }

    private static IReadOnlyList<DrofusQueuedRoute> Register(UIApplication ui, Document doc, DrofusRouteQueue queue,
        View queueView, CancellationToken token, List<string> log)
    {
        var ids = ui.ActiveUIDocument.Selection.GetElementIds();
        if (ids.Count < 2) throw new InvalidOperationException("Marker minst to kabelbroelementer, inkludert et rett segment.");
        var elements = ids.Select(id => doc.GetElement(id) ?? throw new InvalidOperationException("Mangler valgt element.")).ToArray();
        var visible = Visible(doc, includeFittings: true);
        var members = new List<DrofusQueuedMember>();
        foreach (Element element in elements)
        {
            token.ThrowIfCancellationRequested();
            string? issue = QueueMemberScope(doc, element);
            if (issue is not null || !visible.Contains(element.Id.Value))
                throw new InvalidOperationException(element.Id.Value + ": " + (issue ?? "Ikke synlig i aktivt view."));
            members.Add(ReadMember(element));
        }
        DrofusQueuedMember? missingPackage = members.FirstOrDefault(member => string.IsNullOrWhiteSpace(member.DeliveryPackage));
        if (missingPackage is not null)
            throw new InvalidOperationException(missingPackage.ElementId + ": mangler FOB_Leveransepakke.");
        if (!DrofusRouteQueueStore.CanRegisterAsOneRoute(members))
            throw new InvalidOperationException("Det valgte strekket har inkompatibel familie eller dimensjoner.");
        var choice = DrofusRouteQueueStore.ChooseRegisterRepresentative(members, preserveUniqueOccurrence: true);
        int fittingCount = members.Count(member => member.IsFitting);
        if (fittingCount > 0)
            log.Add("RegisterSelection inkluderer " + fittingCount + " fitting(er) som kømedlemmer; "
                + members.Count(member => member.IsFitting && member.OccurrenceId > 0)
                + " har positiv occurrence-ID som beholdes uendret selv om fittinget skjules.");
        DateTime registeredAt = DateTime.Now;
        var priorVisibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (DrofusQueuedMember member in members)
        {
            Element current = doc.GetElement(member.UniqueId)
                ?? throw new InvalidOperationException("Mangler valgt medlem ved køerstatning: " + member.ElementId);
            priorVisibility.Add(member.UniqueId, current.IsHidden(queueView));
        }
        var route = new DrofusQueuedRoute {
            Route = "FBU-" + choice.Member.ElementId,
            RepresentativeUniqueId = choice.Member.UniqueId,
            SelectionReason = DrofusRouteQueueStore.RegisterSelectionReplacementReason,
            RegisteredAt = registeredAt,
            LastUpdatedAt = registeredAt,
            Members = members,
            TransferVisibilitySnapshot = priorVisibility,
            Detail = "Hele markeringen registreres som én ny gruppe; umarkerte medlemmer beholder kømedlemskap og synlighet."
        };
        DrofusRouteQueueStore.ReplaceSelectionMembership(queue, route);
        log.Add("RegisterSelection opprettet én gruppe for hele markeringen; "
            + route.SelectionOriginalRoutes.Count + " tidligere grupper berørt. Umarkerte medlemmer og deres synlighet er bevart.");
        return new[] { route };
    }

    private static void RegisterSelectionFromFasit(UIApplication ui, Document doc, DrofusRouteQueue queue,
        string queuePath, string reports, CancellationToken token, List<string> log)
    {
        View selectionView = doc.ActiveView;
        if (selectionView.UniqueId != DrofusRouteQueueStore.FbuSelectionViewUid
            || selectionView.Name != DrofusRouteQueueStore.FbuSelectionViewName)
            throw new InvalidOperationException("Aktivt utvalgsview må være KS Alle kabelbroer K5B.");
        View targetView = doc.GetElement(queue.ViewUniqueId) as View
            ?? throw new InvalidOperationException("Køens målview finnes ikke i aktiv modell.");
        if (targetView.UniqueId != DrofusRouteQueueStore.FbuViewUid || targetView.Name != "KS dRofus kabelbroer"
            || targetView.IsTemplate)
            throw new InvalidOperationException("Køen må være knyttet til viewet KS dRofus kabelbroer.");

        ElementId[] selectedIds = ui.ActiveUIDocument.Selection.GetElementIds().ToArray();
        if (selectedIds.Length < 2) throw new InvalidOperationException("Marker kilde og minst ett målsegment i aktivt view.");
        Element[] elements = selectedIds.Select(id =>
            doc.GetElement(id) ?? throw new InvalidOperationException("Mangler valgt element.")).ToArray();
        if (elements.Any(element => element.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray))
            throw new InvalidOperationException("Fasitoverføring godtar bare kabelbrosegmenter, ikke fittings eller andre kategorier.");

        var visible = Visible(doc, selectionView);
        var selectedUniqueIds = elements.Select(element => element.UniqueId).ToHashSet(StringComparer.Ordinal);
        var members = new List<DrofusQueuedMember>(elements.Length);
        foreach (Element element in elements)
        {
            token.ThrowIfCancellationRequested();
            string? scope = Scope(doc, element);
            if (scope is not null || !visible.Contains(element.Id.Value))
                throw new InvalidOperationException(element.Id.Value + ": " + (scope ?? "Elementet er ikke synlig i utvalgsviewet."));
            members.Add(ReadMember(element));
        }

        if (members.Any(member => string.IsNullOrWhiteSpace(member.DeliveryPackage))
            || members.Select(member => member.DeliveryPackage).Distinct(StringComparer.Ordinal).Count() != 1
            || !DrofusRouteQueueStore.CanRegisterAsOneRoute(members))
            throw new InvalidOperationException("Markeringen må ha én leveransepakke og kompatibel familie/dimensjon.");
        DrofusQueuedMember[] sources = members.Where(member => member.OccurrenceId > 0).ToArray();
        if (sources.Length != 1)
            throw new InvalidOperationException("Fasitoverføring krever nøyaktig én positiv occurrence-ID i markeringen.");
        DrofusQueuedMember sourceMember = sources[0];

        Dictionary<int, string> fasit = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title);
        if (!fasit.TryGetValue(sourceMember.OccurrenceId, out string? confirmedMark))
            throw new InvalidOperationException("Occurrence-ID " + sourceMember.OccurrenceId + " finnes ikke i aktiv modellrad i fasiten.");
        if (!StringComparer.Ordinal.Equals(sourceMember.Mark, confirmedMark))
            throw new InvalidOperationException("Kildens FOB_Merkestreng avviker fra fasiten; ingen verdier ble endret.");

        DrofusQueuedRoute[] selectedRoutes = queue.Routes.Where(route =>
            route.Members.Any(member => selectedUniqueIds.Contains(member.UniqueId))).ToArray();
        if (!DrofusRouteQueueStore.CanMergeFasitMarkRoutes(selectedRoutes, selectedUniqueIds,
                sourceMember.UniqueId, sourceMember.OccurrenceId))
            throw new InvalidOperationException("Markeringen må dekke hele den Applied-kildegruppen og alle berørte Blocked-singletoner uten occurrence-ID.");

        var used = queue.Routes.SelectMany(route => route.Members).Select(member => member.UniqueId)
            .ToHashSet(StringComparer.Ordinal);
        if (selectedRoutes.SelectMany(route => route.Members).Any(member =>
                !selectedUniqueIds.Contains(member.UniqueId))
            || elements.Any(element => !used.Contains(element.UniqueId)))
            throw new InvalidOperationException("Markeringen overlapper uvalgte kømedlemmer eller inneholder elementer uten eksisterende køgruppe.");
        foreach (Element element in elements)
        {
            Parameter markParameter = StringParameter(element, "FOB_Merkestreng");
            if (markParameter.IsReadOnly)
                throw new InvalidOperationException(element.Id.Value + ": FOB_Merkestreng er skrivebeskyttet.");
        }
        foreach (Element element in elements.Where(element => element.UniqueId != sourceMember.UniqueId))
            if (Text(element, "FOB_Merkestreng") == confirmedMark)
                throw new InvalidOperationException(element.Id.Value + ": målsegmentet har allerede fasitverdien; avklar markeringen før ny registrering.");

        var snapshots = selectedRoutes.Select(existing =>
        {
            var fresh = new DrofusQueuedRoute {
                Route = existing.Route,
                RepresentativeUniqueId = existing.RepresentativeUniqueId,
                SelectionReason = existing.SelectionReason,
                Status = existing.Status,
                Detail = existing.Detail,
                RegisteredAt = existing.RegisteredAt,
                LastUpdatedAt = existing.LastUpdatedAt,
                OccurrenceTransferSourceUniqueId = existing.OccurrenceTransferSourceUniqueId,
                OccurrenceTransferTargetUniqueId = existing.OccurrenceTransferTargetUniqueId,
                TransferredOccurrenceId = existing.TransferredOccurrenceId,
                OccurrenceIdSnapshot = new Dictionary<string, int>(existing.OccurrenceIdSnapshot, StringComparer.Ordinal),
                SupersededRouteSnapshots = existing.SupersededRouteSnapshots.ToList(),
                TransferVisibilitySnapshot = new Dictionary<string, bool>(existing.TransferVisibilitySnapshot, StringComparer.Ordinal),
                Members = existing.Members.Select(member => ReadMember(doc.GetElement(member.UniqueId)
                    ?? throw new InvalidOperationException("Mangler kømedlem " + member.ElementId + "."))).ToList()
            };
            return DrofusRouteQueueStore.SnapshotSupersededRoute(fresh);
        }).ToList();
        var priorVisibility = elements.ToDictionary(element => element.UniqueId,
            element => element.IsHidden(targetView), StringComparer.Ordinal);
        string routeId = "FBU-" + sourceMember.ElementId.ToString(CultureInfo.InvariantCulture);
        if (queue.Routes.Any(route => route.Route == routeId && selectedRoutes.All(selected => selected.Route != route.Route)))
            throw new InvalidOperationException("RouteId " + routeId + " er allerede i bruk utenfor den valgte markeringen.");

        var route = new DrofusQueuedRoute {
            Route = routeId,
            RepresentativeUniqueId = sourceMember.UniqueId,
            SelectionReason = DrofusRouteQueueStore.RegisterSelectionFasitMarkReason,
            RegisteredAt = DateTime.Now,
            LastUpdatedAt = DateTime.Now,
            Members = members,
            SupersededRouteSnapshots = snapshots,
            TransferVisibilitySnapshot = priorVisibility,
            Detail = "Venter på fasitoverføring og køregistrering."
        };
        string originalQueue = File.ReadAllText(queuePath, Encoding.UTF8);
        using var group = new TransactionGroup(doc, "Overfør fasitmerkestreng og registrer kabelbrostrekk");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen for fasitoverføring kunne ikke startes.");
        bool queueReplacementAttempted = false;
        bool completed = false;
        EventHandler<DialogBoxShowingEventArgs> checkoutDialog = (_, args) =>
        {
            if (args is TaskDialogShowingEventArgs task
                && task.DialogId.Contains("CheckoutElements", StringComparison.OrdinalIgnoreCase))
                log.Add("Checkout-dialog: " + task.Message + " | accepted=" + task.OverrideResult((int)TaskDialogResult.Ok));
        };
        ui.DialogBoxShowing += checkoutDialog;
        try
        {
            using (var transaction = new Transaction(doc, "Sett fasitmerkestreng på kabelbrostrekket"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Merkestrengtransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                token.ThrowIfCancellationRequested();
                foreach (Element element in elements)
                {
                    Parameter parameter = StringParameter(element, "FOB_Merkestreng");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", confirmedMark)
                        && !parameter.Set(confirmedMark))
                        throw new InvalidOperationException(element.Id.Value + ": kunne ikke skrive fasitmerkestrengen.");
                }
                TransactionStatus status = transaction.Commit();
                log.Add("Merkestrengtransaksjon=" + status + "; fasit " + confirmedMark
                    + " fra occurrence-ID " + sourceMember.OccurrenceId + ".");
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Merkestrengtransaksjonen ble ikke committed.");
            }

            route.Members = elements.Select(ReadMember).ToList();
            DrofusQueuedRoute[] sourceRoute = selectedRoutes.Where(existing =>
                existing.Members.Any(member => member.UniqueId == sourceMember.UniqueId)).ToArray();
            if (sourceRoute.Length != 1)
                throw new InvalidOperationException("Fant ikke en entydig opprinnelig fasit-køgruppe.");
            route.RepresentativeUniqueId = sourceMember.UniqueId;
            string? issue = Check(doc, route, targetView: targetView);
            if (issue is not null)
                throw new InvalidOperationException("Fasitstrekket kan ikke skjules i køviewet: " + issue);

            queue.Routes.RemoveAll(existing => selectedRoutes.Any(selected => selected.Route == existing.Route));
            queue.Routes.Add(route);
            Apply(ui, doc, route, token, log, targetView);
            route.Status = "Applied";
            route.Detail = "Fasitmerkestreng overført til hele markeringen; målsegmenter skjult i KS dRofus kabelbroer.";
            queueReplacementAttempted = true;
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            UpdateFasitColors(ui, doc, fasit.Values.ToHashSet(StringComparer.Ordinal), token, log, selectionView);
            TransactionStatus groupStatus = group.Assimilate();
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Fasitoverføringsgruppen ble ikke committed.");
            completed = true;
            log.Add(route.Route + ": " + confirmedMark + " overført til " + elements.Length
                + " valgte kabelbrosegmenter; " + (elements.Length - 1) + " segment(er) håndteres som ekstramedlemmer i køviewet.");
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Fasitoverføringsgruppe rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("Revit-transaksjonsgruppen kunne ikke tilbakeføres.");
            }
            try
            {
                if (queueReplacementAttempted
                    && !string.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue, StringComparison.Ordinal))
                {
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                    log.Add("Køregisteret ble gjenopprettet etter mislykket fasitoverføring.");
                }
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("Fasitoverføring feilet, og køregisteret kunne ikke gjenopprettes automatisk.",
                    exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("Fasitoverføring feilet, og Revit-transaksjonsgruppen kunne ikke tilbakeføres.",
                    exception, rollbackException);
            throw;
        }
        finally
        {
            ui.DialogBoxShowing -= checkoutDialog;
        }
    }

    private static View GetFbuQueueView(Document doc)
    {
        View view = doc.GetElement(DrofusRouteQueueStore.FbuViewUid) as View
            ?? throw new InvalidOperationException("Køviewet finnes ikke i aktiv modell.");
        if (view.Name != DrofusRouteQueueStore.FbuViewName || view.IsTemplate)
            throw new InvalidOperationException("Køen må være knyttet til viewet KS dRofus kabelbroer.");
        return view;
    }

    private static View SelectFasitColorView(Document doc, View queueView, List<string> log)
    {
        View activeView = doc.ActiveView;
        if (DrofusRouteQueueStore.IsRegisterSelectionSourceView(activeView.UniqueId))
            return activeView;

        log.Add("Fasitfarger: aktivt view '" + activeView.Name
            + "' er ikke et støttet utvalgsview; oppdaterer køviewet '" + queueView.Name + "' i stedet.");
        return queueView;
    }

    private static void UpdateFasitColors(UIApplication ui, Document doc, IReadOnlySet<string> confirmedMarks,
        CancellationToken token, List<string> log, View? targetView = null,
        IReadOnlySet<long>? roomIssueElementIds = null)
    {
        var timer = Stopwatch.StartNew();
        View view = targetView ?? doc.ActiveView;
        if (doc.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(doc, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("Aktivt view eies av en annen bruker; fasitfargene ble ikke oppdatert.");

        ElementId solidFillPatternId = new FilteredElementCollector(doc)
            .OfClass(typeof(FillPatternElement))
            .Cast<FillPatternElement>()
            .FirstOrDefault(pattern => pattern.GetFillPattern().IsSolidFill)?.Id
            ?? throw new InvalidOperationException("Fant ikke solid fyllmønster for fasitfargene.");
        var categoryFilter = new ElementMulticategoryFilter(new[] {
            BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting
        });
        var candidates = new FilteredElementCollector(doc, view.Id)
            .WherePasses(categoryFilter)
            .WhereElementIsNotElementType()
            .ToElements();
        var eligible = new List<(Element Element, bool Confirmed, bool RoomInformationMissing)>();
        var matchedRoomIssueIds = new HashSet<long>();
        var busbarTypeCache = new Dictionary<long, bool>();
        int outOfScope = 0;
        foreach (Element element in candidates)
        {
            token.ThrowIfCancellationRequested();
            string? scope = element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTray
                ? Scope(doc, element, busbarTypeCache)
                : FittingScope(doc, element, busbarTypeCache);
            if (scope is not null)
            {
                outOfScope++;
                continue;
            }
            string mark = Text(element, "FOB_Merkestreng");
            bool isRoomIssueTarget = roomIssueElementIds is null || roomIssueElementIds.Contains(element.Id.Value);
            if (roomIssueElementIds?.Contains(element.Id.Value) == true)
                matchedRoomIssueIds.Add(element.Id.Value);
            bool roomInformationMissing = isRoomIssueTarget && IsCableTrayRoomInformationMissing(element);
            eligible.Add((element,
                DrofusRouteQueueStore.IsFasitConfirmedMark(mark, confirmedMarks),
                roomInformationMissing));
        }
        if (roomIssueElementIds is not null)
        {
            long[] unmatchedIds = roomIssueElementIds.Except(matchedRoomIssueIds).Order().ToArray();
            if (unmatchedIds.Length > 0)
                log.Add("Romvarselmål som ikke finnes som relevante elementer i viewet: "
                    + string.Join(", ", unmatchedIds));
        }

        HashSet<long> noOccurrenceRunIds = FindRunsWithoutOccurrenceId(eligible.Select(item => item.Element));
        long analysisMilliseconds = timer.ElapsedMilliseconds;
        var changes = new List<(Element Element, OverrideGraphicSettings Settings, Color? Alert)>();
        Color alertRed = new(255, 0, 0);
        Color alertOrange = new(255, 165, 0);
        try
        {
            foreach (var item in eligible)
            {
                token.ThrowIfCancellationRequested();
                using OverrideGraphicSettings current = view.GetElementOverrides(item.Element.Id);
                var updated = new OverrideGraphicSettings(current);
                bool changed = false;
                bool shouldBeRed = !item.Confirmed || item.RoomInformationMissing;
                Color? alert = shouldBeRed ? alertRed
                    : noOccurrenceRunIds.Contains(item.Element.Id.Value) ? alertOrange : null;
                if (alert is not null)
                {
                    if (!IsSameColor(current.ProjectionLineColor, alert))
                    {
                        updated.SetProjectionLineColor(alert);
                        changed = true;
                    }
                    if (!IsSameColor(current.SurfaceForegroundPatternColor, alert)
                        || current.SurfaceForegroundPatternId != solidFillPatternId)
                    {
                        updated.SetSurfaceForegroundPatternId(solidFillPatternId)
                            .SetSurfaceForegroundPatternColor(alert)
                            .SetSurfaceForegroundPatternVisible(true);
                        changed = true;
                    }
                }
                else
                {
                    if (IsAlertColor(current.ProjectionLineColor))
                    {
                        updated.SetProjectionLineColor(Color.InvalidColorValue);
                        changed = true;
                    }
                    if (IsAlertColor(current.CutLineColor))
                    {
                        updated.SetCutLineColor(Color.InvalidColorValue);
                        changed = true;
                    }
                    if (IsAlertColor(current.SurfaceForegroundPatternColor))
                    {
                        updated.SetSurfaceForegroundPatternColor(Color.InvalidColorValue);
                        if (current.SurfaceForegroundPatternId == solidFillPatternId)
                        {
                            updated.SetSurfaceForegroundPatternId(ElementId.InvalidElementId)
                                .SetSurfaceForegroundPatternVisible(false);
                        }
                        changed = true;
                    }
                }

                if (changed) changes.Add((item.Element, updated, alert));
                else updated.Dispose();
            }

            long changeDetectionMilliseconds = timer.ElapsedMilliseconds - analysisMilliseconds;
            int roomInformationIssues = eligible.Count(item => item.RoomInformationMissing);
            int unconfirmedMarks = eligible.Count(item => !item.Confirmed);
            int redElements = eligible.Count(item => !item.Confirmed || item.RoomInformationMissing);
            int orangeElements = eligible.Count(item => item.Confirmed && !item.RoomInformationMissing
                && noOccurrenceRunIds.Contains(item.Element.Id.Value));
            if (changes.Count == 0)
            {
                log.Add("Fargevarsler i view '" + view.Name + "' er allerede oppdatert: "
                    + eligible.Count(item => item.Confirmed) + " fasitbekreftet, "
                    + unconfirmedMarks + " ikke-fasitmerker, " + roomInformationIssues
                    + " kabelbroer med romavvik, " + redElements + " røde totalt, " + orangeElements + " oransje (strekk uten occurrence-ID), "
                    + outOfScope + " utenfor omfang; kontroll " + timer.ElapsedMilliseconds + " ms.");
                return;
            }

            var beforeStates = new Dictionary<string, string>(changes.Count, StringComparer.Ordinal);
            var beforeHidden = new Dictionary<string, bool>(changes.Count, StringComparer.Ordinal);
            foreach (var change in changes)
            {
                beforeStates.Add(change.Element.UniqueId, State(change.Element));
                beforeHidden.Add(change.Element.UniqueId, change.Element.IsHidden(view));
            }
            long stateSnapshotMilliseconds = timer.ElapsedMilliseconds
                - analysisMilliseconds - changeDetectionMilliseconds;
            long transactionStartMilliseconds = timer.ElapsedMilliseconds;
            using var group = new TransactionGroup(doc, "Oppdater fasit- og rominformasjonsfarger i view");
            if (group.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Fargetransaksjonsgruppen kunne ikke startes.");
            EventHandler<DialogBoxShowingEventArgs> checkoutDialog = (_, args) =>
            {
                if (args is not TaskDialogShowingEventArgs task) return;
                string normalized = new string(task.Message.Where(char.IsLetterOrDigit).ToArray())
                    .ToLowerInvariant();
                if (normalized.Contains("tryingtocheckoutalargenumberofelements"))
                    log.Add("Farge-checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                        + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
                else if (normalized.Contains("checkout") && normalized.Contains("workset"))
                    log.Add("Uavklart farge-checkout: " + task.Message);
            };
            ui.DialogBoxShowing += checkoutDialog;
            try
            {
                using (var transaction = new Transaction(doc, "Oppdater fasit- og rominformasjonsfarger i view"))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Fargetransaksjonen kunne ikke startes.");
                    transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                        .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                    foreach (var change in changes)
                    {
                        token.ThrowIfCancellationRequested();
                        view.SetElementOverrides(change.Element.Id, change.Settings);
                    }
                    TransactionStatus status = transaction.Commit();
                    log.Add("Fargetransaksjon=" + status + " for " + changes.Count + " elementer.");
                    if (status != TransactionStatus.Committed)
                        throw new InvalidOperationException("Fargetransaksjonen ble ikke committed.");
                }

                long transactionMilliseconds = timer.ElapsedMilliseconds - transactionStartMilliseconds;
                long verificationStartMilliseconds = timer.ElapsedMilliseconds;
                token.ThrowIfCancellationRequested();
                foreach (var change in changes)
                {
                    Element element = change.Element;
                    if (State(element) != beforeStates[element.UniqueId]
                        || element.IsHidden(view) != beforeHidden[element.UniqueId])
                        throw new InvalidOperationException("Fargeoppdateringen endret elementdata eller synlighet for "
                            + element.Id.Value + ".");
                    using OverrideGraphicSettings actual = view.GetElementOverrides(element.Id);
                    if (change.Alert is not null
                        && (!IsSameColor(actual.ProjectionLineColor, change.Alert)
                            || !IsSameColor(actual.SurfaceForegroundPatternColor, change.Alert)
                            || actual.SurfaceForegroundPatternId != solidFillPatternId))
                        throw new InvalidOperationException("Varselfarge ble ikke satt for ElementId "
                            + element.Id.Value + ".");
                    if (change.Alert is null
                        && (IsAlertColor(actual.ProjectionLineColor)
                            || IsAlertColor(actual.CutLineColor)
                            || IsAlertColor(actual.SurfaceForegroundPatternColor)))
                        throw new InvalidOperationException("Varselfarge ble ikke fjernet for ElementId "
                            + element.Id.Value + ".");
                }

                TransactionStatus groupStatus = group.Assimilate();
                log.Add("Fargegruppe=" + groupStatus);
                if (groupStatus != TransactionStatus.Committed)
                    throw new InvalidOperationException("Fargetransaksjonsgruppen ble ikke committed.");
                long verificationMilliseconds = timer.ElapsedMilliseconds - verificationStartMilliseconds;
                log.Add("Fasitfarger tidsbruk: " + analysisMilliseconds + " ms skann, "
                    + changeDetectionMilliseconds + " ms sammenligning, " + stateSnapshotMilliseconds
                    + " ms tilstandssnapshot, " + transactionMilliseconds + " ms transaksjon, "
                    + verificationMilliseconds + " ms etterkontroll; totalt " + timer.ElapsedMilliseconds + " ms.");
            }
            finally
            {
                ui.DialogBoxShowing -= checkoutDialog;
                if (group.GetStatus() == TransactionStatus.Started)
                {
                    TransactionStatus rollback = group.RollBack();
                    log.Add("Fargegruppe rollback=" + rollback);
                    if (rollback != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Fargetransaksjonsgruppen kunne ikke rulles tilbake.");
                }
            }

            log.Add("Fargevarsler oppdatert i view '" + view.Name + "': "
                + eligible.Count(item => item.Confirmed) + " fasitbekreftet, "
                + unconfirmedMarks + " ikke-fasitmerker, " + roomInformationIssues
                + " kabelbroer med romavvik, " + redElements + " røde totalt, " + orangeElements + " oransje (strekk uten occurrence-ID), "
                + outOfScope + " utenfor omfang; " + analysisMilliseconds + " ms analyse, "
                + (timer.ElapsedMilliseconds - analysisMilliseconds) + " ms oppdatering/verifisering.");
        }
        finally
        {
            foreach (var change in changes) change.Settings.Dispose();
        }
    }

    private static bool IsCableTrayRoomInformationMissing(Element element)
    {
        if (element.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray)
            return false;
        if (element.Document.GetElement(element.CreatedPhaseId) is Phase phase
            && string.Equals(phase.Name, "PERMANENT", StringComparison.Ordinal))
            return false;

        IList<Parameter> existenceParameters = element.GetParameters("FOB_Eksistensstatus");
        bool requiresPlaceholder = existenceParameters.Count == 1
            && existenceParameters[0].StorageType == StorageType.String
            && string.Equals(existenceParameters[0].AsString(), "Infoelement", StringComparison.Ordinal);
        var roomNames = element.GetParameters("Romnavn")
            .Select(parameter => (parameter.StorageType.ToString(),
                parameter.StorageType == StorageType.String ? parameter.AsString() : null))
            .ToArray();
        var roomFunctionNumbers = element.GetParameters("dRofus_RoomfunctionNo")
            .Select(parameter => (parameter.StorageType.ToString(),
                parameter.StorageType == StorageType.String ? parameter.AsString() : null))
            .ToArray();
        return Rule14RoomValueValidator.HasRoomInformationIssue(
            roomNames, roomFunctionNumbers, requiresPlaceholder);
    }

    private static bool IsAlertRed(Color color) => color.IsValid && color.Red == 255
        && color.Green == 0 && color.Blue == 0;

    private static bool IsAlertOrange(Color color) => color.IsValid && color.Red == 255
        && color.Green == 165 && color.Blue == 0;

    private static bool IsAlertColor(Color color) => IsAlertRed(color) || IsAlertOrange(color);

    private static bool IsSameColor(Color color, Color expected) => color.IsValid
        && color.Red == expected.Red && color.Green == expected.Green && color.Blue == expected.Blue;

    // Et strekk er alle kabelbroer/fittings med samme FOB_Merkestreng. Strekk uten én eneste
    // kabelbro med occurrence-ID > 0 skal fargelegges oransje.
    private static HashSet<long> FindRunsWithoutOccurrenceId(IEnumerable<Element> elements)
    {
        Element[] all = elements.ToArray();
        var marksWithOccurrence = new HashSet<string>(StringComparer.Ordinal);
        foreach (Element element in all)
        {
            if (element.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray) continue;
            Parameter? occurrence = element.LookupParameter("drofus_occurrence_id");
            if (occurrence is { StorageType: StorageType.Integer } && occurrence.AsInteger() > 0)
                marksWithOccurrence.Add(Text(element, "FOB_Merkestreng"));
        }
        return all.Where(element => !marksWithOccurrence.Contains(Text(element, "FOB_Merkestreng")))
            .Select(element => element.Id.Value).ToHashSet();
    }

    private static void DetachMember(DrofusRouteQueue queue, string queuePath, string reports,
        string routeIds, int elementId, List<string> log)
    {
        string[] requested = routeIds.Split(new[] { ',', ';', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requested.Length != 1) throw new InvalidOperationException("DetachMember krever nøyaktig én RouteId.");
        DrofusQueuedRoute route = queue.Routes.SingleOrDefault(r => r.Route == requested[0])
            ?? throw new InvalidOperationException(requested[0] + ": finnes ikke i køen.");
        if (route.SelectionReason == DrofusRouteQueueStore.RegisterSelectionReplacementReason)
            throw new InvalidOperationException("Bruk RegisterSelection med den nye markeringen i stedet for DetachMember; markeringshistorikken må bevares.");
        DrofusQueuedMember member = route.Members.SingleOrDefault(m => m.ElementId == elementId)
            ?? throw new InvalidOperationException(elementId + ": er ikke medlem av " + route.Route + ".");
        if (route.Members.Count < 3) throw new InvalidOperationException("Gruppen må beholde minst to segmenter.");
        if (member.UniqueId == route.RepresentativeUniqueId)
            throw new InvalidOperationException("Representanten kan ikke fjernes; velg et annet medlem.");
        string? representativeMark = route.Members.First(m => m.UniqueId == route.RepresentativeUniqueId).Mark;
        if (route.OccurrenceTransferTargetUniqueId == member.UniqueId || route.OccurrenceTransferSourceUniqueId == member.UniqueId)
        {
            route.TransferredOccurrenceId = null;
            route.OccurrenceTransferSourceUniqueId = null;
            route.OccurrenceTransferTargetUniqueId = null;
            route.TransferVisibilitySnapshot.Clear();
        }
        route.Members.Remove(member);
        route.TransferVisibilitySnapshot.Remove(member.UniqueId);
        route.SupersededRouteSnapshots.Clear();
        route.Status = "Blocked";
        route.LastUpdatedAt = DateTime.Now;
        route.Detail = "Element " + elementId + " fjernet fra gruppen etter brukerens avklaring; gruppen må avstemmes på nytt (" + representativeMark + ").";
        DrofusRouteQueueStore.Save(queuePath, queue, reports);
        log.Add(route.Route + ": element " + elementId + " fjernet fra køgruppen; status Blocked, " + route.Members.Count + " medlemmer igjen. Ingen modellendring.");
    }

    private static void ReapplyBlockedRoutes(UIApplication ui, Document doc, DrofusRouteQueue queue,
        string queuePath, string reports, string routeIds, CancellationToken token, List<string> log)
    {
        string[] requested = routeIds.Split(new[] { ',', ';', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0) throw new InvalidOperationException("ReapplyBlockedRoutes krever eksplisitte RouteId-er.");
        var allTrays = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
            .WhereElementIsNotElementType().ToElements();
        foreach (string routeId in requested)
        {
            token.ThrowIfCancellationRequested();
            DrofusQueuedRoute old = queue.Routes.SingleOrDefault(route => route.Route == routeId)
                ?? throw new InvalidOperationException(routeId + ": finnes ikke i køen.");
            if (!DrofusRouteQueueStore.CanReapplyBlockedRoute(old))
                throw new InvalidOperationException(routeId + ": må være en vanlig Blocked-gruppe uten transfer- eller erstatningshistorikk.");
            var members = new List<DrofusQueuedMember>();
            foreach (DrofusQueuedMember queued in old.Members)
            {
                Element element = doc.GetElement(queued.UniqueId)
                    ?? throw new InvalidOperationException(queued.ElementId + ": mangler i modellen.");
                string? scope = Scope(doc, element);
                if (scope is not null || element.Id.Value != queued.ElementId)
                    throw new InvalidOperationException(queued.ElementId + ": " + (scope ?? "UniqueId/ElementId avviker."));
                members.Add(ReadMember(element));
            }
            string? issue = DrofusRouteQueueStore.ReapplyBlockedRouteIssue(members);
            if (issue is not null) throw new InvalidOperationException(routeId + ": " + issue);
            string mark = members[0].Mark;
            var memberIds = members.Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
            if (allTrays.Any(element => !memberIds.Contains(element.UniqueId)
                && string.Equals(element.LookupParameter("FOB_Merkestreng")?.AsString(), mark, StringComparison.Ordinal)))
                throw new InvalidOperationException(routeId + ": merkestrengen " + mark + " brukes også av segmenter utenfor gruppen.");
            var choice = DrofusRouteQueueStore.ChooseRegisterRepresentative(members, preserveUniqueOccurrence: false);
            var priorVisibility = members.ToDictionary(member => member.UniqueId,
                member => doc.GetElement(member.UniqueId).IsHidden(doc.ActiveView), StringComparer.Ordinal);
            DateTime now = DateTime.Now;
            var route = new DrofusQueuedRoute {
                Route = "FBU-" + choice.Member.ElementId,
                RepresentativeUniqueId = choice.Member.UniqueId,
                SelectionReason = DrofusRouteQueueStore.ReapplyBlockedRouteReason,
                RegisteredAt = now,
                LastUpdatedAt = now,
                Members = members,
                SupersededRouteSnapshots = new List<string> { DrofusRouteQueueStore.SnapshotSupersededRoute(old) },
                TransferVisibilitySnapshot = priorVisibility,
                Detail = "Blokkert gruppe registrert på nytt etter ferske modellverdier; forrige kø og view-synlighet kan gjenopprettes med UndoRoutes."
            };
            if (queue.Routes.Any(existing => existing.Route == route.Route && !ReferenceEquals(existing, old)))
                throw new InvalidOperationException("RouteId " + route.Route + " er allerede i bruk; avklar køhistorikken først.");
            string? checkIssue = Check(doc, route);
            if (checkIssue is not null) throw new InvalidOperationException(routeId + ": " + checkIssue);
            queue.Routes.Remove(old);
            queue.Routes.Add(route);
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            Apply(ui, doc, route, token, log);
            route.Status = "Applied";
            route.Detail = "Blokkert gruppe registrert på nytt etter ferske modellverdier; representant " + choice.Member.ElementId
                + ", merkestreng " + mark + ". Parametere er uendret av denne handlingen.";
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            log.Add(routeId + " → " + route.Route + ": Blocked → Applied; representant " + choice.Member.ElementId
                + ", merkestreng " + mark + ", " + members.Count + " segmenter.");
        }
    }

    private static string? Check(Document doc, DrofusQueuedRoute route, bool allowTransferValueChanges = false,
        bool allowRegisterValueChanges = false, bool allowBlockedMarkTransfer = false,
        bool allowMissingOccurrenceRepresentative = false, View? targetView = null)
    {
        allowMissingOccurrenceRepresentative |= route.TransferredOccurrenceId.HasValue;
        View view = targetView ?? doc.ActiveView;
        var visible = Visible(doc, view, includeFittings: true);
        foreach (var member in route.Members)
        {
            Element? e = doc.GetElement(member.UniqueId);
            if (e == null || e.Id.Value != member.ElementId) return route.Route + ": element/UniqueId mangler.";
            string? scope = QueueMemberScope(doc, e);
            if (scope != null) return scope;
            if (member.IsFitting != (e.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting))
                return member.ElementId + ": køens elementkategori samsvarer ikke med modellen.";
            if (allowBlockedMarkTransfer)
            {
                DrofusQueuedMember currentMember = ReadMember(e);
                if (string.IsNullOrWhiteSpace(currentMember.DeliveryPackage))
                    return member.ElementId + ": mangler FOB_Leveransepakke i aktiv modell.";
                if (currentMember.TypeName != member.TypeName || currentMember.FamilyName != member.FamilyName
                    || currentMember.IsC4 != member.IsC4
                    || Math.Abs(currentMember.WidthMm - member.WidthMm) > 0.01
                    || Math.Abs(currentMember.HeightMm - member.HeightMm) > 0.01
                    || Math.Abs(currentMember.LengthFeet - member.LengthFeet) > 1e-6)
                    return member.ElementId + ": type eller dimensjoner endret siden Blocked-gruppen ble registrert.";
            }
            string currentState = State(e);
            if (currentState != member.State
                && !(route.SelectionMarkSnapshot.Count > 0
                    && DrofusRouteQueueStore.StateMatchesExceptParameter(member.State, currentState,
                        e.Id.Value, (long)BuiltInParameter.EDITED_BY))
                && (!allowTransferValueChanges || !StateMatchesExceptTransferValues(member.State, currentState, e))
                && (!allowBlockedMarkTransfer || !StateMatchesForBlockedMarkTransfer(member.State, currentState, e))
                && (!allowRegisterValueChanges || !StateMatchesForRegisterMerge(member.State, currentState, e)))
                return member.ElementId + ": modelldata endret siden registrering; registrer pa nytt etter avklaring.";
            bool kept = member.UniqueId == route.RepresentativeUniqueId;
            if (kept && OccurrenceId(e) <= 0 && !allowMissingOccurrenceRepresentative)
                return "Representanten mangler positiv occurrence-ID.";
            if (kept && !visible.Contains(e.Id.Value) && (!e.IsHidden(view) || route.Status == "Applied"))
                return "Representanten er ikke synlig.";
            if (!kept && !e.IsHidden(view) && (!visible.Contains(e.Id.Value) || !e.CanBeHidden(view)))
                return member.ElementId + ": kan ikke skjules i view.";
            if (route.Status == "Applied" && !kept && !e.IsHidden(view)) return "Tidligere utfort skjuling er endret.";
        }
        return null;
    }

    private static DrofusQueuedRoute AppendSelection(UIApplication ui, Document doc, DrofusRouteQueue queue,
        int targetRepresentativeElementId, CancellationToken token, List<string> log, View? queueView = null)
    {
        var routes = queue.Routes.Where(route => route.Members.Any(member => member.ElementId == targetRepresentativeElementId
            && member.UniqueId == route.RepresentativeUniqueId)).ToArray();
        if (routes.Length != 1) throw new InvalidOperationException("ElementId peker ikke på én entydig registrert representant.");
        var route = routes[0];
        if (route.SelectionMarkSnapshot.Count > 0)
            throw new InvalidOperationException("Bruk en ny RegisterAndColor-markering i stedet for AppendSelection; merkestrenghistorikken må bevares.");
        if (route.Status != "Applied") throw new InvalidOperationException("Bare en ferdig Applied-gruppe kan utvides.");
        string? existingIssue = Check(doc, route, allowMissingOccurrenceRepresentative: true, targetView: queueView);
        if (existingIssue is not null) throw new InvalidOperationException("Eksisterende gruppe kan ikke utvides: " + existingIssue);

        var ids = DrofusRouteQueueStore.AppendCandidateElementIds(
            ui.ActiveUIDocument.Selection.GetElementIds().Select(id => id.Value), targetRepresentativeElementId);
        if (ids.Count < 1) throw new InvalidOperationException("Marker minst ett nytt synlig segment i tillegg til representanten.");
        var used = queue.Routes.SelectMany(existing => existing.Members).Select(member => member.UniqueId).ToHashSet();
        var visible = Visible(doc);
        var additions = new List<DrofusQueuedMember>();
        foreach (long elementId in ids)
        {
            token.ThrowIfCancellationRequested();
            var id = new ElementId(elementId);
            Element element = doc.GetElement(id) ?? throw new InvalidOperationException("Mangler valgt element.");
            string? scope = Scope(doc, element);
            if (scope is not null || !visible.Contains(element.Id.Value) || used.Contains(element.UniqueId))
                throw new InvalidOperationException(element.Id.Value + ": " + (scope ?? "Tillegget er ikke synlig eller er allerede registrert."));
            additions.Add(ReadMember(element));
        }
        if (!DrofusRouteQueueStore.CanAppendToRoute(route, additions))
            throw new InvalidOperationException("Tilleggene må ha samme merkestreng, familie og høyde som gruppen, med utfylt leveransepakke og uten overlapp.");

        var currentMembers = route.Members.Select(member => doc.GetElement(member.UniqueId)
            ?? throw new InvalidOperationException("Mangler eksisterende kømedlem: " + member.ElementId))
            .Select(ReadMember).Concat(additions).ToArray();
        var representative = DrofusRouteQueueStore.ChooseVisibleRepresentative(currentMembers).Member;
        route.Members.AddRange(additions);
        if (route.TransferVisibilitySnapshot.Count > 0)
            foreach (DrofusQueuedMember addition in additions) route.TransferVisibilitySnapshot[addition.UniqueId] = false;
        route.RepresentativeUniqueId = representative.UniqueId;
        route.Status = "Pending";
        route.LastUpdatedAt = DateTime.Now;
        route.Detail = "Nye segmenter venter på skjuling; representant valgt fra ferske occurrence- og romdata.";
        log.Add(route.Route + ": la til " + additions.Count + " segment(er); representant " + representative.ElementId + ".");
        return route;
    }

    private static void TransferOccurrenceSelection(UIApplication ui, Document doc, DrofusRouteQueue queue,
        string queuePath, string reports, CancellationToken token, List<string> log)
    {
        var selectedIds = ui.ActiveUIDocument.Selection.GetElementIds();
        if (selectedIds.Count < 2) throw new InvalidOperationException("Marker kort kildeelement og minst ett nytt kabelbrosegment.");
        var selectedElements = selectedIds.Select(id => doc.GetElement(id)
            ?? throw new InvalidOperationException("Mangler valgt element.")).ToArray();
        Element[] selectedCableTrays = selectedElements.Where(element =>
            element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTray).ToArray();
        Element[] selectedFittings = selectedElements.Where(element =>
            element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting).ToArray();
        if (selectedElements.Length != selectedCableTrays.Length + selectedFittings.Length)
            throw new InvalidOperationException("Markeringen kan bare inneholde rette kabelbrosegmenter og tilkoblede kabelbrofittings.");
        if (selectedCableTrays.Length < 2)
            throw new InvalidOperationException("Marker minst to rette kabelbrosegmenter; fittings kan bare være connector-kontekst.");
        var selectedCableTrayUniqueIds = selectedCableTrays.Select(element => element.UniqueId)
            .ToHashSet(StringComparer.Ordinal);
        var matchingRoutes = queue.Routes.Where(route => route.Members.Any(member =>
            selectedCableTrayUniqueIds.Contains(member.UniqueId))).ToArray();
        if (matchingRoutes.Any(route => route.Members.Any(member => member.IsFitting)
            || route.SelectionMarkSnapshot.Count > 0))
            throw new InvalidOperationException("TransferOccurrence støtter ikke grupper med registrerte fittings eller RegisterAndColor-merkestrenghistorikk. Bruk ny registrering eller undo først.");
        DrofusQueuedRoute? existingRoute = null;
        DrofusQueuedRoute? blockedSourceRoute = null;
        DrofusQueuedRoute? blockedNoOccurrenceTargetRoute = null;
        DrofusQueuedRoute? appliedTargetRoute = null;
        DrofusQueuedRoute[] appliedSingletonRoutesToMerge = Array.Empty<DrofusQueuedRoute>();
        DrofusQueuedRoute[] supersededRoutes = Array.Empty<DrofusQueuedRoute>();
        if (matchingRoutes.Length == 1)
        {
            DrofusQueuedRoute candidate = matchingRoutes[0];
            DrofusQueuedMember[] matchingMembers = candidate.Members.Where(member =>
                selectedCableTrayUniqueIds.Contains(member.UniqueId)).ToArray();
            if (candidate.Status == "Applied" && matchingMembers.Length == 1
                && matchingMembers[0].UniqueId == candidate.RepresentativeUniqueId)
            {
                if (DrofusRouteQueueStore.CanUseAppliedRouteAsTransferTarget(candidate, selectedCableTrayUniqueIds))
                {
                    string? targetIssue = Check(doc, candidate);
                    if (targetIssue is not null)
                        throw new InvalidOperationException("Målgruppen kan ikke inngå i occurrence-sammenslåingen: " + targetIssue);
                    appliedTargetRoute = candidate;
                    supersededRoutes = new[] { candidate };
                }
                else existingRoute = candidate;
            }
            else if (DrofusRouteQueueStore.CanSupersedeBlockedRoute(candidate, selectedCableTrayUniqueIds))
                supersededRoutes = new[] { candidate };
            else if (DrofusRouteQueueStore.CanUseBlockedNoOccurrenceRouteAsTransferTarget(candidate,
                selectedCableTrayUniqueIds))
            {
                blockedNoOccurrenceTargetRoute = candidate;
                supersededRoutes = new[] { candidate };
            }
            else
                throw new InvalidOperationException("Markeringen overlapper en blokkert eller flerleddet køgruppe; hele Blocked-gruppen må være valgt for å avstemme den ved occurrence-overføring.");
        }
        else if (matchingRoutes.Length == 2)
        {
            DrofusQueuedRoute[] blockedSources = matchingRoutes.Where(route =>
                DrofusRouteQueueStore.CanTransferFromBlockedMarkRoute(route, selectedCableTrayUniqueIds)).ToArray();
            DrofusQueuedRoute[] appliedTargets = matchingRoutes.Where(route =>
                DrofusRouteQueueStore.CanUseAppliedRouteAsTransferTarget(route, selectedCableTrayUniqueIds)).ToArray();
            if (blockedSources.Length == 1 && appliedTargets.Length == 1)
            {
                blockedSourceRoute = blockedSources[0];
                appliedTargetRoute = appliedTargets[0];
                supersededRoutes = new[] { blockedSourceRoute, appliedTargetRoute };
            }
            else if (DrofusRouteQueueStore.CanMergeAppliedSingletonRoutes(matchingRoutes, selectedCableTrayUniqueIds))
            {
                appliedSingletonRoutesToMerge = matchingRoutes;
                supersededRoutes = matchingRoutes;
            }
            else if (matchingRoutes.All(route =>
                DrofusRouteQueueStore.CanSupersedeBlockedRoute(route, selectedCableTrayUniqueIds)))
                supersededRoutes = matchingRoutes;
            else
                throw new InvalidOperationException("Markeringen overlapper flere køgrupper; bare fullt valgte Blocked-grupper med foreldet pakke/merke-blokkering kan avstemmes ved occurrence-overføring.");
        }
        else if (matchingRoutes.Length > 2)
        {
            if (DrofusRouteQueueStore.CanMergeAppliedSingletonRoutes(matchingRoutes, selectedCableTrayUniqueIds))
            {
                appliedSingletonRoutesToMerge = matchingRoutes;
                supersededRoutes = matchingRoutes;
            }
            else if (matchingRoutes.All(route =>
                DrofusRouteQueueStore.CanSupersedeBlockedRoute(route, selectedCableTrayUniqueIds)))
                supersededRoutes = matchingRoutes;
            else
                throw new InvalidOperationException("Markeringen overlapper flere køgrupper; bare fullt valgte Blocked-grupper med foreldet pakke/merke-blokkering kan avstemmes ved occurrence-overføring.");
        }
        var supersededRouteIds = supersededRoutes.Select(route => route.Route).ToHashSet(StringComparer.Ordinal);
        var supersededMemberUniqueIds = supersededRoutes.SelectMany(route => route.Members)
            .Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        if (blockedSourceRoute is not null && appliedTargetRoute is not null)
        {
            foreach (DrofusQueuedRoute supersededRoute in supersededRoutes)
            {
                string? issue = Check(doc, supersededRoute,
                    allowBlockedMarkTransfer: ReferenceEquals(supersededRoute, blockedSourceRoute));
                if (issue is not null)
                    throw new InvalidOperationException("Køgruppen kan ikke inngå i occurrence-overføringen: " + issue);
            }
        }
        var connectorAllowedUniqueIds = selectedCableTrays.Select(element => element.UniqueId)
            .ToHashSet(StringComparer.Ordinal);
        if (existingRoute is not null)
            connectorAllowedUniqueIds.UnionWith(existingRoute.Members.Select(member => member.UniqueId));
        connectorAllowedUniqueIds.UnionWith(supersededMemberUniqueIds);
        foreach (Element fitting in selectedFittings)
        {
            token.ThrowIfCancellationRequested();
            string? scope = FittingScope(doc, fitting);
            if (scope is not null)
                throw new InvalidOperationException(fitting.Id.Value + ": " + scope);
            HashSet<string> connectedUniqueIds = ConnectedCableTrayUniqueIds(fitting);
            if (connectedUniqueIds.Count == 0 || connectedUniqueIds.Any(uniqueId => !connectorAllowedUniqueIds.Contains(uniqueId)))
                throw new InvalidOperationException(fitting.Id.Value + ": Fittinget må være direkte gjensidig tilkoblet bare kabelbrosegmenter i det valgte strekket.");
        }
        bool createRoute = existingRoute is null;
        bool coalesceAppliedTransfer = appliedTargetRoute is not null && blockedSourceRoute is null;
        bool coalesceAppliedSingletons = appliedSingletonRoutesToMerge.Length > 0;
        DrofusQueuedRoute route;
        Element source;
        DrofusQueuedMember sourceSnapshot;
        DrofusQueuedMember? mergeTargetMember = null;
        var additions = new List<DrofusQueuedMember>();
        var used = queue.Routes.SelectMany(existing => existing.Members).Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        var visible = Visible(doc);
        if (existingRoute is null)
        {
            var selectedMembers = new List<DrofusQueuedMember>();
            IEnumerable<string> membersToTransfer = blockedSourceRoute is not null && appliedTargetRoute is not null
                ? supersededRoutes.SelectMany(route => route.Members).Select(member => member.UniqueId)
                : coalesceAppliedTransfer
                    ? supersededRoutes.SelectMany(route => route.Members).Select(member => member.UniqueId)
                        .Concat(selectedCableTrays.Select(element => element.UniqueId))
                    : coalesceAppliedSingletons
                        ? supersededRoutes.SelectMany(route => route.Members).Select(member => member.UniqueId)
                            .Concat(selectedCableTrays.Select(element => element.UniqueId))
                    : selectedCableTrays.Select(element => element.UniqueId);
            foreach (string uniqueId in membersToTransfer.Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                Element element = doc.GetElement(uniqueId)
                    ?? throw new InvalidOperationException("Mangler køført overføringselement.");
                string? scope = Scope(doc, element);
                if (scope is not null || (!visible.Contains(element.Id.Value) && !element.IsHidden(doc.ActiveView))
                    || used.Contains(element.UniqueId) && !supersededMemberUniqueIds.Contains(element.UniqueId))
                    throw new InvalidOperationException(element.Id.Value + ": " + (scope ?? "Direkte overføring krever uregistrerte elementer som er synlige eller eksplisitt skjult i aktivt view."));
                selectedMembers.Add(ReadMember(element));
            }
            if (selectedMembers.Any(member => string.IsNullOrWhiteSpace(member.DeliveryPackage)))
                throw new InvalidOperationException("Direkte occurrence-overføring krever utfylt FOB_Leveransepakke på alle valgte segmenter.");
            if (coalesceAppliedSingletons && !DrofusRouteQueueStore.CanRegisterAsOneRoute(selectedMembers))
                throw new InvalidOperationException("Applied-singletons kan bare slås sammen når familie og dimensjoner er kompatible.");
            if (coalesceAppliedTransfer)
            {
                (mergeTargetMember, sourceSnapshot) = DrofusRouteQueueStore.SelectOccurrenceMergeMembers(selectedMembers);
                source = doc.GetElement(sourceSnapshot.UniqueId)
                    ?? throw new InvalidOperationException("Mangler elementet med occurrence-ID som skal nullstilles.");
                var freshMembersByUniqueId = selectedMembers.ToDictionary(member => member.UniqueId, StringComparer.Ordinal);
                string[] restoredSnapshots = supersededRoutes.Select(supersededRoute =>
                {
                    DrofusQueuedRoute restoredRoute = ReferenceEquals(supersededRoute, appliedTargetRoute)
                        ? new DrofusQueuedRoute {
                            Route = supersededRoute.Route,
                            RepresentativeUniqueId = supersededRoute.RepresentativeUniqueId,
                            SelectionReason = "Applied-gruppe snapshot før uttrykkelig occurrence-sammenslåing.",
                            Status = "Applied",
                            Detail = "Medlemskap og førtilstand før occurrence-sammenslåing.",
                            RegisteredAt = supersededRoute.RegisteredAt,
                            LastUpdatedAt = supersededRoute.LastUpdatedAt,
                            Members = supersededRoute.Members.Select(member => freshMembersByUniqueId[member.UniqueId]).ToList()
                        }
                        : supersededRoute;
                    return DrofusRouteQueueStore.SnapshotSupersededRoute(restoredRoute);
                }).ToArray();
                DateTime registeredAt = DateTime.Now;
                route = new DrofusQueuedRoute {
                    RepresentativeUniqueId = DrofusRouteQueueStore.ChooseVisibleRepresentative(selectedMembers).Member.UniqueId,
                    OccurrenceTransferTargetUniqueId = mergeTargetMember.UniqueId,
                    OccurrenceIdSnapshot = selectedMembers.ToDictionary(member => member.UniqueId,
                        member => member.OccurrenceId, StringComparer.Ordinal),
                    SelectionReason = "Occurrence-sammenslåing; komplett datamedlem beholdt.",
                    Status = "Applied",
                    RegisteredAt = registeredAt,
                    LastUpdatedAt = registeredAt,
                    Members = selectedMembers,
                    SupersededRouteSnapshots = restoredSnapshots.ToList()
                };
            }
            else if (coalesceAppliedSingletons)
            {
                DrofusQueuedMember[] completeOccurrenceMembers = selectedMembers
                    .Where(DrofusRouteQueueStore.HasCompleteOccurrenceData).ToArray();
                if (completeOccurrenceMembers.Length != 1)
                    throw new InvalidOperationException("Sammenslåing krever nøyaktig ett valgt medlem med komplett merke-, rom- og occurrence-data.");
                sourceSnapshot = DrofusRouteQueueStore.SelectOccurrenceTransferSource(selectedMembers);
                if (sourceSnapshot.UniqueId != completeOccurrenceMembers[0].UniqueId)
                    throw new InvalidOperationException("Den eneste forekomst-ID-en må tilhøre det komplette merkede og romutfylte medlemmet.");
                mergeTargetMember = sourceSnapshot;
                source = doc.GetElement(sourceSnapshot.UniqueId)
                    ?? throw new InvalidOperationException("Mangler komplett occurrence-medlem.");
                var freshMembersByUniqueId = selectedMembers.ToDictionary(member => member.UniqueId, StringComparer.Ordinal);
                string[] restoredSnapshots = supersededRoutes.Select(supersededRoute =>
                {
                    var refreshedRoute = new DrofusQueuedRoute {
                        Route = supersededRoute.Route,
                        RepresentativeUniqueId = supersededRoute.RepresentativeUniqueId,
                        SelectionReason = supersededRoute.SelectionReason,
                        Status = supersededRoute.Status,
                        Detail = supersededRoute.Detail,
                        RegisteredAt = supersededRoute.RegisteredAt,
                        LastUpdatedAt = supersededRoute.LastUpdatedAt,
                        Members = supersededRoute.Members.Select(member => freshMembersByUniqueId[member.UniqueId]).ToList()
                    };
                    return DrofusRouteQueueStore.SnapshotSupersededRoute(refreshedRoute);
                }).ToArray();
                DateTime registeredAt = DateTime.Now;
                route = new DrofusQueuedRoute {
                    Route = appliedSingletonRoutesToMerge.OrderByDescending(oldRoute => oldRoute.LastUpdatedAt ?? oldRoute.RegisteredAt)
                        .ThenByDescending(oldRoute => oldRoute.Route, StringComparer.Ordinal).First().Route,
                    RepresentativeUniqueId = sourceSnapshot.UniqueId,
                    OccurrenceTransferTargetUniqueId = sourceSnapshot.UniqueId,
                    OccurrenceIdSnapshot = selectedMembers.ToDictionary(member => member.UniqueId,
                        member => member.OccurrenceId, StringComparer.Ordinal),
                    SelectionReason = "Fully selected Applied singletons merged; complete occurrence member retained.",
                    Status = "Applied",
                    RegisteredAt = registeredAt,
                    LastUpdatedAt = registeredAt,
                    Members = selectedMembers,
                    SupersededRouteSnapshots = restoredSnapshots.ToList()
                };
            }
            else
            {
                sourceSnapshot = DrofusRouteQueueStore.SelectOccurrenceTransferSource(selectedMembers);
                if (blockedSourceRoute is not null && sourceSnapshot.UniqueId != blockedSourceRoute.RepresentativeUniqueId)
                    throw new InvalidOperationException("Blocked-kildegruppen må ha sin eneste positive occurrence-ID på den valgte representanten.");
                source = doc.GetElement(sourceSnapshot.UniqueId)
                    ?? throw new InvalidOperationException("Mangler valgt kildeelement.");
                additions.AddRange(selectedMembers.Where(member => member.UniqueId != sourceSnapshot.UniqueId));
                var freshMembersByUniqueId = selectedMembers.ToDictionary(member => member.UniqueId, StringComparer.Ordinal);
                string[] restoredSnapshots = supersededRoutes.Select(supersededRoute =>
                {
                    var refreshedRoute = new DrofusQueuedRoute {
                        Route = supersededRoute.Route,
                        RepresentativeUniqueId = supersededRoute.RepresentativeUniqueId,
                        SelectionReason = supersededRoute.SelectionReason,
                        Status = supersededRoute.Status,
                        Detail = supersededRoute.Detail,
                        RegisteredAt = supersededRoute.RegisteredAt,
                        LastUpdatedAt = supersededRoute.LastUpdatedAt,
                        Members = supersededRoute.Members.Select(member => freshMembersByUniqueId[member.UniqueId]).ToList()
                    };
                    return DrofusRouteQueueStore.SnapshotSupersededRoute(refreshedRoute);
                }).ToArray();
                DateTime registeredAt = DateTime.Now;
                route = new DrofusQueuedRoute {
                    RepresentativeUniqueId = sourceSnapshot.UniqueId,
                    SelectionReason = blockedSourceRoute is not null
                        ? "Occurrence-overføring fra Blocked-merkerepresentant til Applied-målgruppe."
                        : blockedNoOccurrenceTargetRoute is not null
                        ? "Occurrence-overføring til fullt valgt Blocked-gruppe uten occurrence-ID."
                        : "Direkte occurrence-overføring fra valgt kort kildeelement.",
                    Status = "Applied",
                    RegisteredAt = registeredAt,
                    LastUpdatedAt = registeredAt,
                    Members = new List<DrofusQueuedMember> { sourceSnapshot },
                    SupersededRouteSnapshots = restoredSnapshots.ToList()
                };
            }
        }
        else
        {
            route = existingRoute;
            if (route.Status != "Applied") throw new InvalidOperationException("Occurrence kan bare overføres fra en ferdig Applied-gruppe.");
            if (route.TransferredOccurrenceId.HasValue)
                throw new InvalidOperationException("Angre den eksisterende occurrence-overføringen før en ny transfer startes fra gruppen.");
            string? existingIssue = Check(doc, route, allowTransferValueChanges: true);
            if (existingIssue is not null) throw new InvalidOperationException("Kildegruppen kan ikke overføres: " + existingIssue);

            DrofusQueuedMember sourceMember = route.Members.Single(member => member.UniqueId == route.RepresentativeUniqueId);
            source = doc.GetElement(sourceMember.UniqueId)
                ?? throw new InvalidOperationException("Mangler kort representant.");
            sourceSnapshot = ReadMember(source);
            if (route.Members.Any(member => member.UniqueId != source.UniqueId && member.OccurrenceId != 0))
                throw new InvalidOperationException("Kildegruppen har flere occurrence-ID-er; overføringen er tvetydig.");

            foreach (Element element in selectedCableTrays.Where(element => element.UniqueId != source.UniqueId))
            {
                token.ThrowIfCancellationRequested();
                string? scope = Scope(doc, element);
                if (scope is not null || (!visible.Contains(element.Id.Value) && !element.IsHidden(doc.ActiveView))
                    || used.Contains(element.UniqueId))
                    throw new InvalidOperationException(element.Id.Value + ": " + (scope ?? "Tillegget er verken synlig eller eksplisitt skjult i aktivt view, eller er allerede registrert."));
                additions.Add(ReadMember(element));
            }
        }
        if (!coalesceAppliedTransfer && !coalesceAppliedSingletons
            && !DrofusRouteQueueStore.CanTransferOccurrenceToRoute(route, additions))
            throw new InvalidOperationException("Målsegmentene må være synlige, uregistrerte, ha utfylt leveransepakke og være kompatible med kildens familie og dimensjoner.");

        var combined = route.Members.Select(member => ReadMember(doc.GetElement(member.UniqueId)
                ?? throw new InvalidOperationException("Mangler eksisterende delstrekk i transfer-ruten.")))
            .Concat(additions).ToArray();
        if (!coalesceAppliedTransfer && combined.Any(member => member.UniqueId != source.UniqueId && member.OccurrenceId != 0))
            throw new InvalidOperationException("Bare kildegruppen kan ha occurrence-ID; målstrekket inneholder allerede en ID.");
        IReadOnlyList<DrofusQueuedMember> targetCandidates = appliedTargetRoute is null
            ? additions
            : additions.Where(member => appliedTargetRoute.Members.Any(target => target.UniqueId == member.UniqueId)).ToArray();
        DrofusQueuedMember targetMember = mergeTargetMember
            ?? DrofusRouteQueueStore.SelectOccurrenceTransferTarget(sourceSnapshot, targetCandidates);
        Element target = doc.GetElement(targetMember.UniqueId)
            ?? throw new InvalidOperationException("Mangler valgt målrepresentant.");
        if (createRoute)
        {
            route.Route = coalesceAppliedTransfer && appliedTargetRoute is not null
                ? appliedTargetRoute.Route : "FBU-" + targetMember.ElementId;
            if (queue.Routes.Any(existing => existing.Route == route.Route
                && !supersededRouteIds.Contains(existing.Route)))
                throw new InvalidOperationException("RouteId " + route.Route + " er allerede i bruk; avklar køhistorikken først.");
        }
        int occurrenceId = sourceSnapshot.OccurrenceId;
        var all = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
            .WhereElementIsNotElementType().ToElements();
        Element[] occurrenceMatches = all.Where(element => OccurrenceId(element) == occurrenceId).ToArray();
        if (occurrenceMatches.Length != 1 || occurrenceMatches[0].UniqueId != source.UniqueId)
            throw new InvalidOperationException("Occurrence-ID-en er ikke entydig i modellen.");

        View view = doc.ActiveView;
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("View eies av annen bruker.");
        DrofusQueuedMember visibleRepresentativeMember = DrofusRouteQueueStore
            .ChooseOccurrenceTransferRepresentative(combined, sourceSnapshot.UniqueId, targetMember.UniqueId);
        Element visibleRepresentative = doc.GetElement(visibleRepresentativeMember.UniqueId)
            ?? throw new InvalidOperationException("Mangler lengste delstrekk i overføringsgruppen.");
        var hideElements = combined.Where(member => member.UniqueId != visibleRepresentative.UniqueId)
            .Select(member => doc.GetElement(member.UniqueId) ?? throw new InvalidOperationException("Mangler strekkmedlem."))
            .Where(element => !element.IsHidden(view)).ToArray();
        if (hideElements.Any(element => !element.CanBeHidden(view)))
            throw new InvalidOperationException("Et eller flere segmenter kan ikke skjules i aktivt view.");
        ElementId[] unhideIds = visibleRepresentative.IsHidden(view)
            ? new[] { visibleRepresentative.Id } : Array.Empty<ElementId>();

        var transferMemberUniqueIds = combined.Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        string StateForTransfer(Element element) => transferMemberUniqueIds.Contains(element.UniqueId)
            ? State(element, "drofus_occurrence_id", "Edited by")
            : State(element, "drofus_occurrence_id");
        var beforeState = all.ToDictionary(element => element.UniqueId,
            StateForTransfer, StringComparer.Ordinal);
        var beforeHidden = all.ToDictionary(element => element.UniqueId, element => element.IsHidden(view), StringComparer.Ordinal);
        var beforeOccurrence = all.ToDictionary(element => element.UniqueId,
            element => OccurrenceId(element), StringComparer.Ordinal);
        if (createRoute)
            route.TransferVisibilitySnapshot = combined.ToDictionary(member => member.UniqueId,
                member => beforeHidden[member.UniqueId], StringComparer.Ordinal);
        var hideIds = hideElements.Select(element => element.Id.Value).ToHashSet();
        string? originalQueue = File.Exists(queuePath) ? File.ReadAllText(queuePath, Encoding.UTF8) : null;
        using var group = new TransactionGroup(doc, "Overfør dRofus occurrence til lengre strekk");
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Overføringsgruppen kunne ikke startes.");
        bool queueSaveAttempted = false;
        bool completed = false;
        EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normal = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (normal.Contains("tryingtocheckoutalargenumberofelements"))
                log.Add("Checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                    + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
            else if (normal.Contains("checkout") && normal.Contains("workset")) log.Add("Uavklart checkout: " + task.Message);
        };
        ui.DialogBoxShowing += dialog;
        try
        {
            using (var transaction = new Transaction(doc, "Flytt occurrence-ID og vis lengste delstrekk"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Overføringstransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                token.ThrowIfCancellationRequested();
                Parameter sourceParameter = OccurrenceParameter(source);
                Parameter targetParameter = OccurrenceParameter(target);
                if (coalesceAppliedSingletons)
                {
                    if (sourceParameter.AsInteger() != sourceSnapshot.OccurrenceId)
                        throw new InvalidOperationException("Den beholdte occurrence-ID-en endret seg før sammenslåingen.");
                }
                else if (coalesceAppliedTransfer)
                {
                    if (sourceParameter.IsReadOnly || !sourceParameter.Set(0))
                        throw new InvalidOperationException("Den ekstra occurrence-ID-en kunne ikke nullstilles ved sammenslåing.");
                }
                else if (sourceParameter.IsReadOnly || targetParameter.IsReadOnly
                    || !sourceParameter.Set(0) || !targetParameter.Set(occurrenceId))
                    throw new InvalidOperationException("Occurrence-ID kunne ikke flyttes fra kilde til mål.");
                if (unhideIds.Length > 0) view.UnhideElements(unhideIds);
                if (hideElements.Length > 0) view.HideElements(hideElements.Select(element => element.Id).ToList());
                TransactionStatus status = transaction.Commit();
                log.Add("Transfer transaction=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Overføringstransaksjonen ble ikke committed.");
            }

            token.ThrowIfCancellationRequested();
            var after = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
                .WhereElementIsNotElementType().ToElements();
            var postcheckIssues = new List<string>();
            if (after.Count != all.Count)
                postcheckIssues.Add("CableTray-antall før/etter=" + all.Count + "/" + after.Count);
            foreach (Element element in after)
            {
                if (!beforeState.TryGetValue(element.UniqueId, out string? state))
                {
                    postcheckIssues.Add(element.Id.Value + ": nytt eller ukjent kabelbroelement etter overføring.");
                    continue;
                }
                string currentState = StateForTransfer(element);
                if (state != currentState)
                    postcheckIssues.Add(element.Id.Value + ": øvrig modelldata endret: " + DescribeStateDifference(state, currentState));
                int expectedOccurrence = coalesceAppliedSingletons ? beforeOccurrence[element.UniqueId]
                    : element.UniqueId == source.UniqueId ? 0
                    : element.UniqueId == target.UniqueId && !coalesceAppliedTransfer
                        ? occurrenceId : beforeOccurrence[element.UniqueId];
                if (OccurrenceId(element) != expectedOccurrence)
                    postcheckIssues.Add(element.Id.Value + ": occurrence-ID før/etter/forventet="
                        + beforeOccurrence[element.UniqueId] + "/" + OccurrenceId(element) + "/" + expectedOccurrence);
                bool expectedHidden = element.UniqueId == visibleRepresentative.UniqueId ? false
                    : beforeHidden[element.UniqueId] || hideIds.Contains(element.Id.Value);
                if (element.IsHidden(view) != expectedHidden)
                    postcheckIssues.Add(element.Id.Value + ": skjult før/etter/forventet="
                        + beforeHidden[element.UniqueId] + "/" + element.IsHidden(view) + "/" + expectedHidden);
            }
            if (postcheckIssues.Count > 0)
            {
                foreach (string issue in postcheckIssues.Take(20)) log.Add("POSTKONTROLL: " + issue);
                throw new InvalidOperationException("Uventet modellendring ved occurrence-overføring; tilbakefører gruppen.");
            }

            route.Members.AddRange(additions);
            route.RepresentativeUniqueId = visibleRepresentative.UniqueId;
            route.OccurrenceTransferTargetUniqueId = target.UniqueId;
            route.SelectionReason = createRoute
                ? coalesceAppliedSingletons
                    ? "Fully selected Applied singletons merged; complete occurrence member retained."
                    : coalesceAppliedTransfer
                    ? "Komplett occurrence-medlem beholdt; ekstra ID nullstilt og synlig representant valgt fra hele gruppen."
                    : "Occurrence-ID overført til valgt mål; synlig representant valgt fra hele gruppen."
                : "Occurrence-ID overført til valgt mål; synlig representant valgt fra hele gruppen.";
            if (!coalesceAppliedTransfer && !coalesceAppliedSingletons)
            {
                route.OccurrenceTransferSourceUniqueId = source.UniqueId;
                route.TransferredOccurrenceId = occurrenceId;
            }
            route.Status = "Applied";
            route.LastUpdatedAt = DateTime.Now;
            route.Detail = coalesceAppliedSingletons
                ? "Applied-singletoner samlet; den eneste komplette occurrence-ID-en ble bevart. Komplett kandidat vises. Førtilstand kan gjenopprettes med UndoRoutes."
                : coalesceAppliedTransfer
                ? "Komplett occurrence-medlem beholdt; ekstra occurrence-ID fjernet fra valget. Komplett kandidat vises, fallback brukt hvis ingen kompletterer. Øvrige medlemmer skjules. Andre parametere er uendret."
                : "Occurrence-ID flyttet til valgt mål; metadata-kvalifisert representant vises, ellers brukes fallback. Øvrige medlemmer skjules. Merkestreng og sekvensnummer er uendret.";
            foreach (DrofusQueuedMember member in route.Members)
            {
                Element current = doc.GetElement(member.UniqueId)
                    ?? throw new InvalidOperationException("Mangler medlem etter occurrence-overføring.");
                DrofusQueuedMember refreshed = ReadMember(current);
                member.OccurrenceId = refreshed.OccurrenceId;
                member.State = refreshed.State;
            }
            if (supersededRouteIds.Count > 0)
                queue.Routes.RemoveAll(existing => supersededRouteIds.Contains(existing.Route));
            if (createRoute) queue.Routes.Add(route);
            queueSaveAttempted = true;
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            TransactionStatus groupStatus = group.Assimilate();
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Overføringsgruppen ble ikke committed.");
            completed = true;
            log.Add(coalesceAppliedSingletons
                ? route.Route + ": slo sammen " + supersededRoutes.Length + " Applied-singletons; beholdt occurrence-ID "
                    + occurrenceId + " på komplett ElementId " + target.Id.Value + "; synlig representant ElementId "
                    + visibleRepresentative.Id.Value + "; øvrige metadata kontrollert uendret."
                : coalesceAppliedTransfer
                ? route.Route + ": beholdt occurrence-ID " + beforeOccurrence[target.UniqueId] + " på komplett ElementId "
                    + target.Id.Value + "; nullstilte ekstra ID " + occurrenceId + " på ElementId " + source.Id.Value
                    + "; synlig representant ElementId " + visibleRepresentative.Id.Value + "; øvrige metadata kontrollert uendret."
                : route.Route + ": flyttet occurrence-ID " + occurrenceId + " fra ElementId " + source.Id.Value
                    + " til ElementId " + target.Id.Value + "; synlig representant ElementId " + visibleRepresentative.Id.Value
                    + "; merkestreng og sekvensnummer ble ikke endret; " + selectedFittings.Length
                    + " connector-fitting(er) brukt kun som kontekst; øvrige occurrence-ID-er kontrollert uendret.");
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Transfer group rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("Revit-overføringsgruppen kunne ikke tilbakeføres.");
            }
            try
            {
                if (queueSaveAttempted && originalQueue is null && File.Exists(queuePath))
                {
                    File.Delete(queuePath);
                    log.Add("Ny køfil fjernet etter tilbakeført occurrence-overføring.");
                }
                else if (queueSaveAttempted && originalQueue is not null
                    && !string.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue, StringComparison.Ordinal))
                {
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                    log.Add("Køkeregisteret ble gjenopprettet etter mislykket occurrence-overføring.");
                }
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("Occurrence-overføring feilet, og køregisteret kunne ikke gjenopprettes automatisk.", exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("Occurrence-overføring feilet, og Revit ikke kunne tilbakeføres.", exception, rollbackException);
            throw;
        }
        finally
        {
            ui.DialogBoxShowing -= dialog;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Transfer cleanup rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Ufullført occurrence-overføringsgruppe kunne ikke rulles tilbake.");
            }
        }
    }

    private static void Apply(UIApplication ui, Document doc, DrofusQueuedRoute route, CancellationToken token,
        List<string> log, View? targetView = null)
    {
        View view = targetView ?? doc.ActiveView;
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("View eies av annen bruker.");
        Element representative = doc.GetElement(route.RepresentativeUniqueId)
            ?? throw new InvalidOperationException("Mangler valgt kørepresentant.");
        if (OccurrenceId(representative) <= 0)
            throw new InvalidOperationException("Valgt kørepresentant mangler positiv occurrence-ID.");
        var visible = Visible(doc, view, includeFittings: true);
        if (!visible.Contains(representative.Id.Value) && !representative.IsHidden(view))
            throw new InvalidOperationException("Representanten faller utenfor viewets synlige område eller treffes av et viewfilter.");
        var unhide = representative.IsHidden(view) ? new List<ElementId> { representative.Id } : new List<ElementId>();
        var hide = route.Members.Where(m => m.UniqueId != route.RepresentativeUniqueId)
            .Select(m => doc.GetElement(m.UniqueId)).Where(e => !e.IsHidden(view)).Select(e => e.Id).ToList();
        var all = VerificationElements(doc, new[] { route });
        var before = all.ToDictionary(e => e.UniqueId, e => State(e));
        var beforeHidden = all.ToDictionary(e => e.UniqueId, e => e.IsHidden(view));
        var hiddenIds = hide.Select(id => id.Value).ToHashSet();
        var unhiddenIds = unhide.Select(id => id.Value).ToHashSet();
        if (hide.Count == 0 && unhide.Count == 0) { log.Add(route.Route + ": synlighet allerede avstemt; modellkontroll bestatt."); return; }
        using var group = new TransactionGroup(doc, "Samlet dRofus-view: " + route.Route);
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Gruppe kunne ikke startes.");
        EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normal = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (normal.Contains("tryingtocheckoutalargenumberofelements"))
                log.Add("Checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                    + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
            else if (normal.Contains("checkout") && normal.Contains("workset")) log.Add("Uavklart checkout: " + task.Message);
        };
        ui.DialogBoxShowing += dialog;
        try
        {
            using (var transaction = new Transaction(doc, "Skjul registrerte ekstrasegmenter"))
            {
                if (transaction.Start() != TransactionStatus.Started) throw new InvalidOperationException("Start feilet.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                token.ThrowIfCancellationRequested();
                if (unhide.Count > 0) view.UnhideElements(unhide);
                if (hide.Count > 0) view.HideElements(hide);
                var status = transaction.Commit();
                log.Add(route.Route + ": Transaction=" + status);
                if (status != TransactionStatus.Committed) throw new InvalidOperationException("Commit feilet.");
            }
            token.ThrowIfCancellationRequested();
            var after = VerificationElements(doc, new[] { route });
            if (after.Count != before.Count || after.Any(e => !before.TryGetValue(e.UniqueId, out string? state)
                || state != State(e) || e.IsHidden(view) != ((beforeHidden[e.UniqueId] && !unhiddenIds.Contains(e.Id.Value))
                    || hiddenIds.Contains(e.Id.Value))))
                throw new InvalidOperationException("Uventet modellendring; tilbakeforer gruppen.");
            var result = group.Assimilate();
            log.Add(route.Route + ": Group=" + result);
            if (result != TransactionStatus.Committed) throw new InvalidOperationException("Gruppecommit feilet.");
        }
        finally
        {
            ui.DialogBoxShowing -= dialog;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                var result = group.RollBack();
                log.Add(route.Route + ": Rollback=" + result);
                if (result != TransactionStatus.RolledBack) throw new InvalidOperationException("Rollback feilet.");
            }
        }
    }

    private static void UndoRoutes(UIApplication ui, Document doc, DrofusRouteQueue queue,
        string queuePath, string reports, IReadOnlyList<DrofusQueuedRoute> routes, CancellationToken token, List<string> log)
    {
        View view = doc.ActiveView;
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("View eies av annen bruker.");
        foreach (DrofusQueuedRoute route in routes)
        {
            if (route.SelectionReason == DrofusRouteQueueStore.RegisterSelectionReplacementReason
                && route.Status != "Applied")
            {
                foreach (DrofusQueuedMember member in route.Members)
                {
                    Element element = doc.GetElement(member.UniqueId)
                        ?? throw new InvalidOperationException("Mangler medlem ved markeringsundo: " + member.ElementId);
                    if (element.Id.Value != member.ElementId || State(element) != member.State
                        && !(route.SelectionMarkSnapshot.Count > 0
                            && DrofusRouteQueueStore.StateMatchesExceptParameter(member.State, State(element),
                                element.Id.Value, (long)BuiltInParameter.EDITED_BY)))
                        throw new InvalidOperationException("Modelldata er endret siden markeringen; undo blokkert.");
                }
                continue;
            }
            string? issue = Check(doc, route);
            if (issue is not null) throw new InvalidOperationException("Kan ikke angre " + route.Route + ": " + issue);
        }

        var routeIds = routes.Select(route => route.Route).ToHashSet(StringComparer.Ordinal);
        var selectionOriginals = DrofusRouteQueueStore.CheckSelectionUndo(queue, routes);
        foreach (var snapshot in routes.SelectMany(route => route.SelectionRemainingRoutes))
            routeIds.Add(DrofusRouteQueueStore.RestoreSelectionRoute(snapshot).Route);
        var supersededRoutes = routes.SelectMany(route => route.SupersededRouteSnapshots)
            .Select(DrofusRouteQueueStore.RestoreSupersededRoute).Concat(selectionOriginals).ToArray();
        if (supersededRoutes.Select(route => route.Route).Distinct(StringComparer.Ordinal).Count() != supersededRoutes.Length)
            throw new InvalidOperationException("Undo inneholder dupliserte erstattede køgrupper.");
        var markRestores = new Dictionary<string, (Element Element, string Mark)>(StringComparer.Ordinal);
        var sequenceRestores = new Dictionary<string, (Element Element, string Sequence)>(StringComparer.Ordinal);
        var roomNameRestores = new Dictionary<string, (Element Element, string RoomName)>(StringComparer.Ordinal);
        var roomFunctionNoRestores = new Dictionary<string, (Element Element, string RoomFunctionNo)>(StringComparer.Ordinal);
        var markColorViews = routes.Where(route => route.SelectionMarkSnapshot.Count > 0)
            .Select(route => route.SelectionColorViewUniqueId).Distinct(StringComparer.Ordinal)
            .Select(uniqueId => doc.GetElement(uniqueId) as View
                ?? throw new InvalidOperationException("Mangler opprinnelig fargeview ved RegisterAndColor-undo.")).ToArray();
        foreach (var route in routes.Where(route => route.SelectionMarkSnapshot.Count > 0))
        {
            foreach (var snapshot in route.SelectionMarkSnapshot)
            {
                Element element = doc.GetElement(snapshot.Key)
                    ?? throw new InvalidOperationException("Mangler medlem ved RegisterAndColor-undo.");
                var member = route.Members.Single(member => member.UniqueId == snapshot.Key);
                Parameter parameter = StringParameter(element, "FOB_Merkestreng");
                if ((parameter.AsString() ?? "") != member.Mark
                    || parameter.IsReadOnly && member.Mark != snapshot.Value)
                    throw new InvalidOperationException("Merkestreng er endret eller skrivebeskyttet; RegisterAndColor-undo blokkert.");
                if (!markRestores.TryAdd(element.UniqueId, (element, snapshot.Value)))
                    throw new InvalidOperationException("Undo inneholder overlappende merkestrengsnapshots.");
            }
        }
        foreach (var route in routes.Where(route => route.SelectionSequenceSnapshot.Count > 0))
        {
            foreach (var snapshot in route.SelectionSequenceSnapshot)
            {
                Element element = doc.GetElement(snapshot.Key)
                    ?? throw new InvalidOperationException("Mangler medlem ved sekvensundo.");
                var member = route.Members.Single(member => member.UniqueId == snapshot.Key);
                Parameter parameter = StringParameter(element, "FOB_Sekvensnummer");
                if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", member.Sequence)
                    || member.Sequence != snapshot.Value && (parameter.IsReadOnly || doc.IsWorkshared
                        && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser))
                    throw new InvalidOperationException("Sekvens er endret eller kan ikke skrives; RegisterAndColor-undo blokkert.");
                if (!sequenceRestores.TryAdd(element.UniqueId, (element, snapshot.Value)))
                    throw new InvalidOperationException("Undo inneholder overlappende sekvenssnapshots.");
            }
        }
        foreach (var route in routes.Where(route => route.SelectionRoomNameSnapshot.Count > 0))
        {
            foreach (var snapshot in route.SelectionRoomNameSnapshot)
            {
                Element element = doc.GetElement(snapshot.Key)
                    ?? throw new InvalidOperationException("Mangler medlem ved Romnavn-undo.");
                var member = route.Members.Single(member => member.UniqueId == snapshot.Key);
                Parameter parameter = StringParameter(element, "Romnavn");
                string currentValue = parameter.AsString() ?? "";
                if (!StringComparer.Ordinal.Equals(currentValue, member.RoomName)
                    || !StringComparer.Ordinal.Equals(member.RoomName, snapshot.Value)
                        && (parameter.IsReadOnly || doc.IsWorkshared
                            && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser))
                    throw new InvalidOperationException("Romnavn er endret eller kan ikke gjenopprettes; RegisterAndColor-undo blokkert.");
                if (!roomNameRestores.TryAdd(element.UniqueId, (element, snapshot.Value)))
                    throw new InvalidOperationException("Undo inneholder overlappende Romnavn-snapshots.");
            }
        }
        foreach (var route in routes.Where(route => route.SelectionRoomFunctionNoSnapshot.Count > 0))
        {
            foreach (var snapshot in route.SelectionRoomFunctionNoSnapshot)
            {
                Element element = doc.GetElement(snapshot.Key)
                    ?? throw new InvalidOperationException("Mangler medlem ved dRofus_RoomfunctionNo-undo.");
                var member = route.Members.Single(member => member.UniqueId == snapshot.Key);
                Parameter parameter = StringParameter(element, "dRofus_RoomfunctionNo");
                string currentValue = parameter.AsString() ?? "";
                if (!StringComparer.Ordinal.Equals(currentValue, member.RoomNumber)
                    || !StringComparer.Ordinal.Equals(member.RoomNumber, snapshot.Value)
                        && (parameter.IsReadOnly || doc.IsWorkshared
                            && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser))
                    throw new InvalidOperationException("dRofus_RoomfunctionNo er endret eller kan ikke gjenopprettes; RegisterAndColor-undo blokkert.");
                if (!roomFunctionNoRestores.TryAdd(element.UniqueId, (element, snapshot.Value)))
                    throw new InvalidOperationException("Undo inneholder overlappende dRofus_RoomfunctionNo-snapshots.");
            }
        }
        foreach (DrofusQueuedRoute route in routes.Where(route =>
                     route.SelectionReason == DrofusRouteQueueStore.RegisterSelectionFasitMarkReason))
        {
            DrofusQueuedRoute[] originalRoutes = route.SupersededRouteSnapshots
                .Select(DrofusRouteQueueStore.RestoreSupersededRoute).ToArray();
            if (originalRoutes.Length < 2)
                throw new InvalidOperationException("Fasitundo mangler snapshot av de opprinnelige køgruppene.");
            string[] originalMemberIds = originalRoutes.SelectMany(original => original.Members)
                .Select(member => member.UniqueId).ToArray();
            if (originalMemberIds.Distinct(StringComparer.Ordinal).Count() != originalMemberIds.Length
                || !originalMemberIds.ToHashSet(StringComparer.Ordinal).SetEquals(
                    route.Members.Select(member => member.UniqueId)))
                throw new InvalidOperationException("Fasitundo-snapshottene dekker ikke nøyaktig det registrerte strekket.");
            foreach (DrofusQueuedMember oldMember in originalRoutes.SelectMany(original => original.Members))
            {
                Element element = doc.GetElement(oldMember.UniqueId)
                    ?? throw new InvalidOperationException("Mangler medlem for gjenoppretting av merkestreng: " + oldMember.ElementId);
                DrofusQueuedMember currentMember = route.Members.SingleOrDefault(member =>
                    member.UniqueId == oldMember.UniqueId)
                    ?? throw new InvalidOperationException("Fasitundo har ikke medlemssnapshot for " + oldMember.ElementId + ".");
                string currentMark = Text(element, "FOB_Merkestreng");
                if (!StringComparer.Ordinal.Equals(currentMark, currentMember.Mark))
                    throw new InvalidOperationException("FOB_Merkestreng er endret siden fasitoverføring; undo blokkert.");
                Parameter parameter = StringParameter(element, "FOB_Merkestreng");
                if (parameter.IsReadOnly && !StringComparer.Ordinal.Equals(currentMark, oldMember.Mark))
                    throw new InvalidOperationException("FOB_Merkestreng er skrivebeskyttet; undo blokkert for " + oldMember.ElementId + ".");
                if (markRestores.TryGetValue(element.UniqueId, out var existing)
                    && !StringComparer.Ordinal.Equals(existing.Mark, oldMember.Mark))
                    throw new InvalidOperationException("Undo har motstridende merkestrengsnapshots.");
                markRestores[element.UniqueId] = (element, oldMember.Mark);
            }
        }
        var restoreVisibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (DrofusQueuedRoute route in routes)
        {
            if (route.TransferVisibilitySnapshot.Count > 0)
            {
                foreach (var memberVisibility in route.TransferVisibilitySnapshot)
                    restoreVisibility.Add(memberVisibility.Key, memberVisibility.Value);
            }
            else
            {
                foreach (DrofusQueuedMember member in route.Members.Where(member =>
                    member.UniqueId != route.RepresentativeUniqueId))
                    restoreVisibility.Add(member.UniqueId, false);
            }
        }
        var visibilityChanges = restoreVisibility.Select(memberVisibility => (
                Element: doc.GetElement(memberVisibility.Key)
                    ?? throw new InvalidOperationException("Mangler medlem i undo-ruten: " + memberVisibility.Key),
                Hidden: memberVisibility.Value))
            .Where(change => change.Element.IsHidden(view) != change.Hidden).ToArray();
        var unhideElements = visibilityChanges.Where(change => !change.Hidden)
            .Select(change => change.Element).ToArray();
        var hideElements = visibilityChanges.Where(change => change.Hidden)
            .Select(change => change.Element).ToArray();
        if (hideElements.Any(element => !element.CanBeHidden(view)))
            throw new InvalidOperationException("Et eller flere segmenter kan ikke gjenopprettes som skjult i aktivt view.");
        var unhideIds = unhideElements.Select(element => element.Id).ToList();
        var allBefore = VerificationElements(doc, routes);
        var beforeState = allBefore.ToDictionary(element => element.UniqueId, element =>
        {
            var excluded = new List<string> { "drofus_occurrence_id" };
            if (markRestores.ContainsKey(element.UniqueId)) excluded.Add("FOB_Merkestreng");
            if (sequenceRestores.ContainsKey(element.UniqueId)) excluded.Add("FOB_Sekvensnummer");
            if (roomNameRestores.ContainsKey(element.UniqueId)) excluded.Add("Romnavn");
            if (roomFunctionNoRestores.ContainsKey(element.UniqueId)) excluded.Add("dRofus_RoomfunctionNo");
            return State(element, excluded.ToArray());
        }, StringComparer.Ordinal);
        var beforeHidden = allBefore.ToDictionary(element => element.UniqueId, element => element.IsHidden(view));
        var expectedOccurrences = allBefore.ToDictionary(element => element.UniqueId,
            element => OccurrenceId(element), StringComparer.Ordinal);
        var transfers = routes.Where(route => route.TransferredOccurrenceId.HasValue)
            .Select(route =>
            {
                Element source = doc.GetElement(route.OccurrenceTransferSourceUniqueId!)
                    ?? throw new InvalidOperationException("Mangler opprinnelig occurrence-kilde i " + route.Route + ".");
                string targetUniqueId = route.OccurrenceTransferTargetUniqueId ?? route.RepresentativeUniqueId;
                Element target = doc.GetElement(targetUniqueId)
                    ?? throw new InvalidOperationException("Mangler ny occurrence-representant i " + route.Route + ".");
                int occurrenceId = route.TransferredOccurrenceId!.Value;
                Element[] occurrenceMatches = allBefore.Where(element => OccurrenceId(element) == occurrenceId).ToArray();
                if (OccurrenceId(source) != 0 || OccurrenceId(target) != occurrenceId
                    || occurrenceMatches.Length != 1 || occurrenceMatches[0].UniqueId != target.UniqueId
                    || OccurrenceParameter(source).IsReadOnly || OccurrenceParameter(target).IsReadOnly)
                    throw new InvalidOperationException("Occurrence-overføringen er endret siden registrering; undo blokkert.");
                expectedOccurrences[source.UniqueId] = occurrenceId;
                expectedOccurrences[target.UniqueId] = 0;
                return (Source: source, Target: target, OccurrenceId: occurrenceId);
            }).ToArray();
        var occurrenceMerges = routes.Where(route => route.OccurrenceIdSnapshot.Count > 0).ToArray();
        foreach (DrofusQueuedRoute route in occurrenceMerges)
        {
            foreach (var beforeOccurrence in route.OccurrenceIdSnapshot)
            {
                Element element = doc.GetElement(beforeOccurrence.Key)
                    ?? throw new InvalidOperationException("Mangler medlem i occurrence-merge-ruten " + route.Route + ".");
                DrofusQueuedMember member = route.Members.Single(member => member.UniqueId == beforeOccurrence.Key);
                if (OccurrenceId(element) != member.OccurrenceId
                    || OccurrenceParameter(element).IsReadOnly && OccurrenceId(element) != beforeOccurrence.Value)
                    throw new InvalidOperationException("Occurrence-merge-verdien er endret siden registrering; undo blokkert.");
                expectedOccurrences[element.UniqueId] = beforeOccurrence.Value;
            }
        }
        string originalQueue = File.ReadAllText(queuePath);
        using var group = new TransactionGroup(doc, "Angre dRofus-registreringer");
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Undo-gruppe kunne ikke startes.");
        bool queueReplacementAttempted = false;
        bool completed = false;
        try
        {
            using (var transaction = new Transaction(doc, "Gjenopprett synlighet for dRofus-segmenter"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Undo-transaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                token.ThrowIfCancellationRequested();
                foreach (var transfer in transfers)
                {
                    if (!OccurrenceParameter(transfer.Target).Set(0)
                        || !OccurrenceParameter(transfer.Source).Set(transfer.OccurrenceId))
                        throw new InvalidOperationException("Occurrence-ID kunne ikke flyttes tilbake ved undo.");
                }
                foreach (DrofusQueuedRoute route in occurrenceMerges)
                {
                    foreach (var beforeOccurrence in route.OccurrenceIdSnapshot)
                    {
                        Element element = doc.GetElement(beforeOccurrence.Key)
                            ?? throw new InvalidOperationException("Mangler medlem i occurrence-merge-ruten " + route.Route + ".");
                        Parameter parameter = OccurrenceParameter(element);
                        if (parameter.AsInteger() != beforeOccurrence.Value
                            && (parameter.IsReadOnly || !parameter.Set(beforeOccurrence.Value)))
                            throw new InvalidOperationException("Occurrence-ID kunne ikke gjenopprettes ved undo.");
                    }
                }
                foreach (var markRestore in markRestores.Values)
                {
                    Parameter parameter = StringParameter(markRestore.Element, "FOB_Merkestreng");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", markRestore.Mark)
                        && (parameter.IsReadOnly || !parameter.Set(markRestore.Mark)))
                        throw new InvalidOperationException("FOB_Merkestreng kunne ikke gjenopprettes ved undo.");
                }
                foreach (var sequenceRestore in sequenceRestores.Values)
                {
                    token.ThrowIfCancellationRequested();
                    Parameter parameter = StringParameter(sequenceRestore.Element, "FOB_Sekvensnummer");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", sequenceRestore.Sequence)
                        && (parameter.IsReadOnly || !parameter.Set(sequenceRestore.Sequence)))
                        throw new InvalidOperationException("FOB_Sekvensnummer kunne ikke gjenopprettes ved undo.");
                }
                foreach (var roomNameRestore in roomNameRestores.Values)
                {
                    token.ThrowIfCancellationRequested();
                    Parameter parameter = StringParameter(roomNameRestore.Element, "Romnavn");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", roomNameRestore.RoomName)
                        && (parameter.IsReadOnly || !parameter.Set(roomNameRestore.RoomName)))
                        throw new InvalidOperationException("Romnavn kunne ikke gjenopprettes ved undo.");
                }
                foreach (var roomFunctionNoRestore in roomFunctionNoRestores.Values)
                {
                    token.ThrowIfCancellationRequested();
                    Parameter parameter = StringParameter(roomFunctionNoRestore.Element, "dRofus_RoomfunctionNo");
                    if (!StringComparer.Ordinal.Equals(parameter.AsString() ?? "", roomFunctionNoRestore.RoomFunctionNo)
                        && (parameter.IsReadOnly || !parameter.Set(roomFunctionNoRestore.RoomFunctionNo)))
                        throw new InvalidOperationException("dRofus_RoomfunctionNo kunne ikke gjenopprettes ved undo.");
                }
                if (unhideIds.Count > 0) view.UnhideElements(unhideIds);
                if (hideElements.Length > 0) view.HideElements(hideElements.Select(element => element.Id).ToList());
                TransactionStatus status = transaction.Commit();
                log.Add("Undo transaction=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Undo-transaksjonen ble ikke committed.");
            }

            token.ThrowIfCancellationRequested();
            var allAfter = VerificationElements(doc, routes);
            if (allAfter.Count != allBefore.Count || allAfter.Any(element =>
                {
                    bool restoresMark = markRestores.ContainsKey(element.UniqueId);
                    var excluded = new List<string> { "drofus_occurrence_id" };
                    if (restoresMark) excluded.Add("FOB_Merkestreng");
                    if (sequenceRestores.ContainsKey(element.UniqueId)) excluded.Add("FOB_Sekvensnummer");
                    if (roomNameRestores.ContainsKey(element.UniqueId)) excluded.Add("Romnavn");
                    if (roomFunctionNoRestores.ContainsKey(element.UniqueId)) excluded.Add("dRofus_RoomfunctionNo");
                    string currentState = State(element, excluded.ToArray());
                    bool stateMatches = beforeState.TryGetValue(element.UniqueId, out var state)
                        && (state == currentState || restoresMark
                            && DrofusRouteQueueStore.StateMatchesExceptParameter(state, currentState,
                                element.Id.Value, (long)BuiltInParameter.EDITED_BY));
                    return !stateMatches
                        || markRestores.TryGetValue(element.UniqueId, out var markRestore)
                            && !StringComparer.Ordinal.Equals(Text(element, "FOB_Merkestreng"), markRestore.Mark)
                        || sequenceRestores.TryGetValue(element.UniqueId, out var sequenceRestore)
                            && !StringComparer.Ordinal.Equals(Text(element, "FOB_Sekvensnummer"), sequenceRestore.Sequence)
                        || roomNameRestores.TryGetValue(element.UniqueId, out var roomNameRestore)
                            && !StringComparer.Ordinal.Equals(Text(element, "Romnavn"), roomNameRestore.RoomName)
                        || roomFunctionNoRestores.TryGetValue(element.UniqueId, out var roomFunctionNoRestore)
                            && !StringComparer.Ordinal.Equals(Text(element, "dRofus_RoomfunctionNo"),
                                roomFunctionNoRestore.RoomFunctionNo)
                        || OccurrenceId(element) != expectedOccurrences[element.UniqueId]
                        || element.IsHidden(view) != (restoreVisibility.TryGetValue(element.UniqueId, out bool hidden)
                            ? hidden : beforeHidden[element.UniqueId]);
                }))
                throw new InvalidOperationException("Uventet modellendring ved undo; tilbakefører transaksjonsgruppen.");

            if (markColorViews.Length > 0)
            {
                var confirmedMarks = DrofusRouteQueueStore.LoadConfirmedMarks(FbuFasitPath, doc.Title)
                    .Values.ToHashSet(StringComparer.Ordinal);
                foreach (var colorView in markColorViews)
                    UpdateFasitColors(ui, doc, confirmedMarks, token, log, colorView);
            }
            queue.Routes.RemoveAll(route => routeIds.Contains(route.Route));
            queue.Routes.AddRange(supersededRoutes);
            queueReplacementAttempted = true;
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            TransactionStatus groupStatus = group.Assimilate();
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Undo-gruppen ble ikke committed.");
            completed = true;
            foreach (DrofusQueuedRoute route in routes)
                log.Add(route.Route + ": fjernet fra aktiv kø; synlighet gjenopprettet for "
                    + route.Members.Count(member => member.UniqueId != route.RepresentativeUniqueId) + " medlem(mer).");
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Undo group rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("Revit-transaksjonsgruppen kunne ikke tilbakeføres.");
            }
            try
            {
                if (queueReplacementAttempted && !string.Equals(File.ReadAllText(queuePath), originalQueue, StringComparison.Ordinal))
                {
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                    log.Add("Køkeregisteret ble gjenopprettet etter mislykket Revit-undo.");
                }
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("Undo feilet, og køregisteret kunne ikke gjenopprettes automatisk.", exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("Undo feilet, og Revit-transaksjonsgruppen kunne ikke tilbakeføres.", exception, rollbackException);
            throw;
        }
    }

    private static void ReconcileMarkView(UIApplication ui, Document doc, DrofusRouteQueue queue,
        string queuePath, string reports, CancellationToken token, List<string> log)
    {
        View view = doc.ActiveView;
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("View eies av annen bruker.");

        var currentRoutes = queue.Routes.ToArray();
        var preservedRoutes = new List<DrofusQueuedRoute>();
        var sourceGroups = new List<(DrofusQueuedRoute Source, string Mark, List<DrofusQueuedMember> Members)>();
        var visible = Visible(doc);
        var expectedVisibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (DrofusQueuedRoute route in currentRoutes)
        {
            token.ThrowIfCancellationRequested();
            if (route.Members.Any(member => member.IsFitting) || route.SelectionMarkSnapshot.Count > 0)
            {
                preservedRoutes.Add(route);
                log.Add(route.Route + ": gruppe med fittings eller merkestrenghistorikk bevart; bruk ny registrering eller undo først.");
                continue;
            }
            if (route.TransferredOccurrenceId.HasValue)
            {
                string? transferIssue = ReadCurrentAppliedGroup(doc, route, out List<DrofusQueuedMember> transferMembers,
                    requireVisibleRepresentative: false);
                string targetUniqueId = route.OccurrenceTransferTargetUniqueId ?? route.RepresentativeUniqueId;
                if (transferIssue is null)
                {
                    DrofusQueuedMember source = transferMembers.Single(member =>
                        member.UniqueId == route.OccurrenceTransferSourceUniqueId);
                    DrofusQueuedMember target = transferMembers.Single(member => member.UniqueId == targetUniqueId);
                    if (source.OccurrenceId != 0 || target.OccurrenceId != route.TransferredOccurrenceId
                        || transferMembers.Count(member => member.OccurrenceId > 0) != 1)
                        transferIssue = "Occurrence-overføringens kilde/mål-ID avviker fra køsnapshotet.";
                    else
                    {
                        DrofusQueuedMember transferRepresentative = DrofusRouteQueueStore
                            .ChooseVisibleRepresentative(transferMembers).Member;
                        route.RepresentativeUniqueId = transferRepresentative.UniqueId;
                        foreach (DrofusQueuedMember member in transferMembers)
                            expectedVisibility[member.UniqueId] = member.UniqueId == transferRepresentative.UniqueId;
                        log.Add(route.Route + ": transfergruppe avstemt; synlig representant "
                            + transferRepresentative.ElementId + ", occurrence-ID " + transferRepresentative.OccurrenceId + ".");
                    }
                }
                if (transferIssue is not null)
                {
                    PlanHideMembersWithoutOccurrence(doc, route.Members, expectedVisibility);
                    route.Status = "Blocked";
                    route.LastUpdatedAt = DateTime.Now;
                    route.Detail = "Transferavstemming blokkert: " + transferIssue;
                    log.Add(route.Route + ": transferavstemming blokkert: " + transferIssue);
                }
                preservedRoutes.Add(route);
                continue;
            }
            if (route.Status != "Applied")
            {
                string? blockedIssue = ReadCurrentAppliedGroup(doc, route, out List<DrofusQueuedMember> blockedMembers,
                    requireVisibleRepresentative: false);
                PlanHideMembersWithoutOccurrence(doc,
                    blockedIssue is null ? blockedMembers : route.Members, expectedVisibility);
                preservedRoutes.Add(route);
                continue;
            }

            string? existingIssue = ReadCurrentAppliedGroup(doc, route, out List<DrofusQueuedMember> currentMembers);
            if (existingIssue is not null)
            {
                route.Status = "Blocked";
                route.LastUpdatedAt = DateTime.Now;
                route.Detail = "Merkestrengavstemming blokkert: " + existingIssue;
                PlanHideMembersWithoutOccurrence(doc, route.Members, expectedVisibility);
                preservedRoutes.Add(route);
                log.Add(route.Route + ": blokkert; synligheten ble beholdt bortsett fra medlemmer uten positiv occurrence-ID: " + existingIssue);
                continue;
            }
            IReadOnlyList<DrofusQueuedRoute> splitRoutes;
            try
            {
                splitRoutes = DrofusRouteQueueStore.SplitAppliedRouteByMark(route, currentMembers, DateTime.Now);
            }
            catch (InvalidDataException exception)
            {
                route.Status = "Blocked";
                route.LastUpdatedAt = DateTime.Now;
                route.Detail = "Merkestrengavstemming blokkert: " + exception.Message;
                PlanHideMembersWithoutOccurrence(doc, currentMembers, expectedVisibility);
                preservedRoutes.Add(route);
                log.Add(route.Route + ": blokkert; synligheten ble beholdt bortsett fra medlemmer uten positiv occurrence-ID: " + exception.Message);
                continue;
            }

            foreach (DrofusQueuedRoute splitRoute in splitRoutes)
            {
                DrofusQueuedMember first = splitRoute.Members[0];
                sourceGroups.Add((route, first.Mark, splitRoute.Members));
            }
        }

        var queuedUniqueIds = queue.Routes.SelectMany(route => route.Members)
            .Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        var modelMembers = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
            .WhereElementIsNotElementType().ToElements()
            .Where(element => Scope(doc, element) is null)
            .Select(ReadMember)
            .Where(member => !string.IsNullOrWhiteSpace(member.DeliveryPackage) && DrofusRouteQueueStore.Valid(member.Mark))
            .ToArray();
        var consolidatedSourceGroups = sourceGroups.GroupBy(group => group.Mark, StringComparer.Ordinal)
            .Select(markGroup =>
            {
                var groupMembers = markGroup.SelectMany(group => group.Members)
                    .Concat(modelMembers.Where(member => member.Mark == markGroup.Key
                        && !queuedUniqueIds.Contains(member.UniqueId)))
                    .GroupBy(member => member.UniqueId, StringComparer.Ordinal)
                    .Select(uniqueGroup => uniqueGroup.First()).ToList();
                return (Source: markGroup.OrderBy(group => group.Source.RegisteredAt).First().Source,
                    Mark: markGroup.Key, Members: groupMembers);
            }).ToArray();
        var visibleMarks = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (long elementId in visible)
        {
            Element? element = doc.GetElement(new ElementId(elementId));
            if (element is null) continue;
            var markParameters = element.GetParameters("FOB_Merkestreng");
            if (markParameters.Count != 1 || markParameters[0].StorageType != StorageType.String) continue;
            string mark = markParameters[0].AsString() ?? "";
            if (!DrofusRouteQueueStore.Valid(mark)) continue;
            if (!visibleMarks.TryGetValue(mark, out HashSet<string>? ids))
                visibleMarks[mark] = ids = new HashSet<string>(StringComparer.Ordinal);
            ids.Add(element.UniqueId);
        }

        var plannedRoutes = new List<DrofusQueuedRoute>();
        DateTime reconciledAt = DateTime.Now;
        int blockedMarkGroups = 0;
        foreach (var sourceGroup in consolidatedSourceGroups)
        {
            token.ThrowIfCancellationRequested();
            string? blockedReason = null;
            bool noPositiveOccurrence = sourceGroup.Members.All(member => member.OccurrenceId <= 0);
            if (visibleMarks.TryGetValue(sourceGroup.Mark, out HashSet<string>? existingVisible)
                && existingVisible.Any(uniqueId => sourceGroup.Members.All(member => member.UniqueId != uniqueId)))
                blockedReason = "Merkestrengen har allerede en synlig representant utenfor denne køgruppen.";
            else if (sourceGroup.Members.Count(member => member.OccurrenceId > 0) > 1)
                blockedReason = "Flere segmenter med samme merkestreng har positiv occurrence-ID.";
            else if (sourceGroup.Members.Count > 1 && !DrofusRouteQueueStore.CanRegisterAsOneRoute(sourceGroup.Members))
                blockedReason = "Samme merkestreng har inkompatibel familie eller dimensjoner.";
            else if (sourceGroup.Members.Count > 1 && !AreMembersConnectorConnected(doc, sourceGroup.Members, token))
                blockedReason = "Kømedlemmer med samme merkestreng er ikke alle fysisk connector-tilkoblet; tilhørighet må avklares.";

            bool hideGroupWithoutOccurrence = noPositiveOccurrence;
            DrofusQueuedMember representative = noPositiveOccurrence
                ? DrofusRouteQueueStore.ChooseLongest(sourceGroup.Members).Member
                : DrofusRouteQueueStore.ChooseVisibleRepresentative(sourceGroup.Members).Member;
            if (hideGroupWithoutOccurrence)
                blockedReason = blockedReason is null
                    ? "Ingen medlem har positiv occurrence-ID; alle gruppemedlemmer skjules i aktivt view."
                    : blockedReason + " Gruppen mangler positiv occurrence-ID; alle gruppemedlemmer skjules.";

            if (blockedReason is not null)
            {
                if (hideGroupWithoutOccurrence)
                    foreach (DrofusQueuedMember member in sourceGroup.Members)
                        expectedVisibility[member.UniqueId] = false;
                blockedMarkGroups++;
                plannedRoutes.Add(new DrofusQueuedRoute {
                    Route = "FBU-" + representative.ElementId,
                    RepresentativeUniqueId = representative.UniqueId,
                    SelectionReason = noPositiveOccurrence
                        ? "Ingen occurrence-kandidat; ingen synlig representant."
                        : "Beholdt representant ved blokkert merkestrengavstemming.",
                    Status = "Blocked",
                    Detail = blockedReason,
                    RegisteredAt = sourceGroup.Source.RegisteredAt,
                    LastUpdatedAt = reconciledAt,
                    Members = sourceGroup.Members
                });
                log.Add("Merkestreng " + sourceGroup.Mark + ": blokkert" + (hideGroupWithoutOccurrence
                    ? "; alle gruppemedlemmer skjules." : " uten viewendring.") + " " + blockedReason);
                continue;
            }

            if (!visible.Contains(representative.ElementId)
                && !doc.GetElement(new ElementId(representative.ElementId))!.IsHidden(view))
            {
                blockedMarkGroups++;
                plannedRoutes.Add(new DrofusQueuedRoute {
                    Route = "FBU-" + representative.ElementId,
                    RepresentativeUniqueId = representative.UniqueId,
                    SelectionReason = "Beholdt representant ved blokkert merkestrengavstemming.",
                    Status = "Blocked",
                    Detail = "Kandidat er ikke synlig, men heller ikke eksplisitt skjult; viewfilter eller avgrensning må avklares.",
                    RegisteredAt = sourceGroup.Source.RegisteredAt,
                    LastUpdatedAt = reconciledAt,
                    Members = sourceGroup.Members
                });
                log.Add("Merkestreng " + sourceGroup.Mark + ": blokkert; kandidat faller utenfor viewets synlige område.");
                continue;
            }

            plannedRoutes.Add(new DrofusQueuedRoute {
                Route = "FBU-" + representative.ElementId,
                RepresentativeUniqueId = representative.UniqueId,
                SelectionReason = sourceGroup.Members.Count == 1
                    ? "Enkeltsegment for merkestrengen."
                    : visible.Contains(representative.ElementId) ? "Beholdt synlig, connector-tilkoblet representant."
                    : DrofusRouteQueueStore.Choose(sourceGroup.Members).Reason,
                Status = "Applied",
                Detail = "View avstemt per merkestreng på tvers av leveransepakker; dRofus-parametere er uendret.",
                RegisteredAt = sourceGroup.Source.RegisteredAt,
                LastUpdatedAt = reconciledAt,
                Members = sourceGroup.Members
            });
            foreach (DrofusQueuedMember member in sourceGroup.Members)
                expectedVisibility[member.UniqueId] = member.UniqueId == representative.UniqueId;
        }

        var missingModelGroups = modelMembers.GroupBy(member => member.Mark, StringComparer.Ordinal)
            .Where(group => group.All(member => !queuedUniqueIds.Contains(member.UniqueId))
                && !visibleMarks.ContainsKey(group.Key))
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var modelGroup in missingModelGroups)
        {
            token.ThrowIfCancellationRequested();
            List<DrofusQueuedMember> members = modelGroup.ToList();
            bool noPositiveOccurrence = members.All(member => member.OccurrenceId <= 0);
            DrofusQueuedMember representative = noPositiveOccurrence
                ? DrofusRouteQueueStore.ChooseLongest(members).Member
                : DrofusRouteQueueStore.ChooseVisibleRepresentative(members).Member;
            string? blockedReason = null;
            if (members.Any(member => !visible.Contains(member.ElementId)
                && !doc.GetElement(new ElementId(member.ElementId))!.IsHidden(view)))
                blockedReason = "Segment faller utenfor viewets synlige område eller treffes av et viewfilter.";
            else if (members.Any(member => member.OccurrenceId > 0) && members.Count(member => member.OccurrenceId > 0) > 1)
                blockedReason = "Flere segmenter har positiv occurrence-ID for samme merkestreng.";
            else if (members.Count > 1 && !DrofusRouteQueueStore.CanRegisterAsOneRoute(members))
                blockedReason = "Samme merkestreng har inkompatibel familie eller dimensjoner.";
            else if (members.Count > 1 && !AreMembersConnectorConnected(doc, members, token))
                blockedReason = "Segmentene med samme merkestreng er ikke alle fysisk connector-tilkoblet.";
            else if (noPositiveOccurrence)
                blockedReason = "Ingen medlem har positiv occurrence-ID; alle gruppemedlemmer skjules i aktivt view.";

            string routeId = "FBU-" + representative.ElementId;
            if (queue.Routes.Any(route => route.Route == routeId)
                || plannedRoutes.Any(route => route.Route == routeId))
            {
                log.Add(modelGroup.Key + ": ikke lagt i kø; RouteId " + routeId + " er allerede i bruk.");
                continue;
            }
            var route = new DrofusQueuedRoute {
                Route = routeId,
                RepresentativeUniqueId = representative.UniqueId,
                SelectionReason = members.Count == 1
                    ? "Enkeltstående kabelbro med gyldig merkestreng."
                    : blockedReason is null ? DrofusRouteQueueStore.Choose(members).Reason
                    : "Kandidat beholdt ved blokkert merkestrengavstemming.",
                Status = blockedReason is null ? "Applied" : "Blocked",
                Detail = blockedReason ?? "Ny køgruppe opprettet fra hele modellen per merkestreng.",
                RegisteredAt = reconciledAt,
                LastUpdatedAt = reconciledAt,
                Members = members
            };
            plannedRoutes.Add(route);
            if (blockedReason is not null)
            {
                blockedMarkGroups++;
                if (noPositiveOccurrence)
                    foreach (DrofusQueuedMember member in members)
                        expectedVisibility[member.UniqueId] = false;
                log.Add(modelGroup.Key + ": registrert som Blocked"
                    + (noPositiveOccurrence ? "; medlemmer uten positiv occurrence-ID skjules: " : " uten viewendring: ")
                    + blockedReason);
                continue;
            }
            foreach (DrofusQueuedMember member in members)
                expectedVisibility[member.UniqueId] = member.UniqueId == representative.UniqueId;
            log.Add(modelGroup.Key + ": ny køgruppe registrert; valgt ElementId " + representative.ElementId
                + " som synlig representant.");
        }

        var nextRoutes = preservedRoutes.Concat(plannedRoutes).ToList();
        if (nextRoutes.Select(route => route.Route).Distinct(StringComparer.Ordinal).Count() != nextRoutes.Count)
            throw new InvalidOperationException("Avstemming gir kolliderende RouteId-er; view og kø er uendret.");
        queue.Routes = nextRoutes;
        DrofusRouteQueueStore.Validate(queue);

        var allBefore = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
            .WhereElementIsNotElementType().ToElements();
        var beforeState = allBefore.ToDictionary(element => element.UniqueId, element => State(element), StringComparer.Ordinal);
        var beforeHidden = allBefore.ToDictionary(element => element.UniqueId, element => element.IsHidden(view), StringComparer.Ordinal);
        var hideElements = expectedVisibility.Where(item => !item.Value)
            .Select(item => doc.GetElement(item.Key) ?? throw new InvalidOperationException("Mangler køsegment " + item.Key))
            .Where(element => !element.IsHidden(view)).ToArray();
        var unhideElements = expectedVisibility.Where(item => item.Value)
            .Select(item => doc.GetElement(item.Key) ?? throw new InvalidOperationException("Mangler kørepresentant " + item.Key))
            .Where(element => element.IsHidden(view)).ToArray();
        if (hideElements.Any(element => !element.CanBeHidden(view)))
            throw new InvalidOperationException("Et eller flere ekstrasegmenter kan ikke skjules i aktivt view.");

        string originalQueue = File.ReadAllText(queuePath, Encoding.UTF8);
        using var group = new TransactionGroup(doc, "Avstem KS dRofus kabelbroer per merkestreng");
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Viewavstemmingsgruppen kunne ikke startes.");
        bool queueSaveAttempted = false;
        bool completed = false;
        EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
        {
            if (args is not TaskDialogShowingEventArgs task) return;
            string normal = new string(task.Message.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (normal.Contains("tryingtocheckoutalargenumberofelements"))
                log.Add("Checkout: " + task.Message.Substring(0, Math.Min(500, task.Message.Length))
                    + " | accepted=" + task.OverrideResult((int)TaskDialogResult.CommandLink1));
            else if (normal.Contains("checkout") && normal.Contains("workset")) log.Add("Uavklart checkout: " + task.Message);
        };
        ui.DialogBoxShowing += dialog;
        try
        {
            using (var transaction = new Transaction(doc, "Vis én kabelbrorepresentant per merkestreng"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Viewavstemmingstransaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(new Reject(log)));
                token.ThrowIfCancellationRequested();
                if (unhideElements.Length > 0) view.UnhideElements(unhideElements.Select(element => element.Id).ToList());
                if (hideElements.Length > 0) view.HideElements(hideElements.Select(element => element.Id).ToList());
                TransactionStatus status = transaction.Commit();
                log.Add("Reconcile transaction=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Viewavstemmingstransaksjonen ble ikke committed.");
            }

            token.ThrowIfCancellationRequested();
            var allAfter = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray)
                .WhereElementIsNotElementType().ToElements();
            var visibleAfter = Visible(doc);
            if (allAfter.Count != allBefore.Count || allAfter.Any(element =>
                    !beforeState.TryGetValue(element.UniqueId, out string? state) || state != State(element)
                    || element.IsHidden(view) != (expectedVisibility.TryGetValue(element.UniqueId, out bool expected)
                        ? !expected : beforeHidden[element.UniqueId])
                    || expectedVisibility.TryGetValue(element.UniqueId, out bool shouldBeVisible) && shouldBeVisible
                        && !visibleAfter.Contains(element.Id.Value)))
                throw new InvalidOperationException("Uventet modelldata eller view-synlighet etter merkestrengavstemming; tilbakefører gruppen.");

            queueSaveAttempted = true;
            DrofusRouteQueueStore.Save(queuePath, queue, reports);
            TransactionStatus groupStatus = group.Assimilate();
            if (groupStatus != TransactionStatus.Committed)
                throw new InvalidOperationException("Viewavstemmingsgruppen ble ikke committed.");
            completed = true;
            int reconciledMarks = plannedRoutes.Count(route => route.Status == "Applied");
            int blockedMarks = plannedRoutes.Count(route => route.Status == "Blocked");
            log.Add("Merkestrenggrupper avstemt=" + reconciledMarks + "; blokkert=" + blockedMarks
                + "; eksisterende grupper utenfor avstemmingsomfang bevart=" + preservedRoutes.Count + ".");
        }
        catch (Exception exception)
        {
            if (completed) throw;
            Exception? rollbackException = null;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Reconcile group rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    rollbackException = new InvalidOperationException("Viewavstemmingsgruppen kunne ikke tilbakeføres.");
            }
            try
            {
                if (queueSaveAttempted && !string.Equals(File.ReadAllText(queuePath, Encoding.UTF8), originalQueue, StringComparison.Ordinal))
                {
                    DrofusRouteQueueStore.SaveText(queuePath, originalQueue, reports);
                    log.Add("Køkeregisteret ble gjenopprettet etter mislykket viewavstemming.");
                }
            }
            catch (Exception restoreException)
            {
                throw new AggregateException("Viewavstemming feilet, og køregisteret kunne ikke gjenopprettes automatisk.", exception, restoreException);
            }
            if (rollbackException is not null)
                throw new AggregateException("Viewavstemming feilet, og Revit ikke kunne tilbakeføres.", exception, rollbackException);
            throw;
        }
        finally
        {
            ui.DialogBoxShowing -= dialog;
            if (group.GetStatus() == TransactionStatus.Started)
            {
                TransactionStatus rollback = group.RollBack();
                log.Add("Reconcile cleanup rollback=" + rollback);
                if (rollback != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Ufullført viewavstemmingsgruppe kunne ikke rulles tilbake.");
            }
        }
    }

    private static string? ReadCurrentAppliedGroup(Document doc, DrofusQueuedRoute route,
        out List<DrofusQueuedMember> currentMembers, bool requireVisibleRepresentative = true)
    {
        currentMembers = new List<DrofusQueuedMember>();
        var visible = Visible(doc);
        foreach (DrofusQueuedMember snapshot in route.Members)
        {
            Element? element = doc.GetElement(snapshot.UniqueId);
            if (element is null || element.Id.Value != snapshot.ElementId)
                return snapshot.ElementId + ": element/UniqueId mangler eller er endret.";
            string? scope = Scope(doc, element);
            if (scope is not null) return scope;

            DrofusQueuedMember current = ReadMember(element);
            if (!string.IsNullOrWhiteSpace(snapshot.DeliveryPackage)
                && current.DeliveryPackage != snapshot.DeliveryPackage)
                return snapshot.ElementId + ": leveransepakke er endret siden køregistreringen.";
            if (current.TypeName != snapshot.TypeName || current.FamilyName != snapshot.FamilyName
                || current.IsC4 != snapshot.IsC4 || Math.Abs(current.WidthMm - snapshot.WidthMm) > 0.01
                || Math.Abs(current.HeightMm - snapshot.HeightMm) > 0.01
                || Math.Abs(current.LengthFeet - snapshot.LengthFeet) > 1e-6)
                return snapshot.ElementId + ": type eller dimensjoner er endret siden køregistreringen.";
            if (requireVisibleRepresentative && snapshot.UniqueId == route.RepresentativeUniqueId
                && !visible.Contains(current.ElementId))
                return snapshot.ElementId + ": eksisterende Applied-representant er ikke synlig; mulig manuell skjuling bevares.";
            currentMembers.Add(current);
        }
        return null;
    }

    private static void PlanHideMembersWithoutOccurrence(Document doc, IEnumerable<DrofusQueuedMember> members,
        IDictionary<string, bool> expectedVisibility)
    {
        foreach (DrofusQueuedMember member in members)
        {
            Element? element = doc.GetElement(member.UniqueId);
            if (element is null || element.Id.Value != member.ElementId || Scope(doc, element) is not null
                || OccurrenceId(element) > 0)
                continue;
            expectedVisibility[member.UniqueId] = false;
        }
    }

    private static bool AreMembersConnectorConnected(Document doc, IReadOnlyList<DrofusQueuedMember> members,
        CancellationToken token)
    {
        if (members.Count < 2) return true;
        var targets = members.Select(member => member.ElementId).ToHashSet();
        var visited = new HashSet<long>();
        var pending = new Queue<long>();
        pending.Enqueue(members[0].ElementId);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            long currentId = pending.Dequeue();
            if (!visited.Add(currentId)) continue;
            Element? current = doc.GetElement(new ElementId(currentId));
            if (current is null) continue;
            ConnectorManager? manager = current is MEPCurve curve ? curve.ConnectorManager
                : current is FamilyInstance familyInstance ? familyInstance.MEPModel?.ConnectorManager : null;
            if (manager is null) continue;
            foreach (Connector connector in manager.Connectors)
            {
                if (connector.ConnectorType != ConnectorType.End) continue;
                foreach (Connector reference in connector.AllRefs)
                {
                    Element owner = reference.Owner;
                    if (owner.Id.Value == currentId || reference.ConnectorType != ConnectorType.End
                        || !connector.IsConnectedTo(reference) || !reference.IsConnectedTo(connector)) continue;
                    bool supported = owner.Category?.Id.Value == (long)BuiltInCategory.OST_CableTray
                        ? Scope(doc, owner) is null
                        : owner.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting
                            && FittingScope(doc, owner) is null;
                    if (supported && !visited.Contains(owner.Id.Value)) pending.Enqueue(owner.Id.Value);
                }
            }
        }
        return targets.All(visited.Contains);
    }

    private static IReadOnlyDictionary<string, string> BuildQueueConnectionTypes(Document doc, DrofusRouteQueue queue,
        CancellationToken token)
    {
        var connectionTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DrofusQueuedRoute route in queue.Routes)
        {
            token.ThrowIfCancellationRequested();
            if (route.Members.Count == 0)
            {
                connectionTypes.Add(route.Route, "Uavklart");
                continue;
            }

            bool membersResolved = route.Members.All(member =>
            {
                Element? element = doc.GetElement(member.UniqueId);
                return element is not null && element.Id.Value == member.ElementId
                    && member.IsFitting == (element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)
                    && QueueMemberScope(doc, element) is null;
            });
            if (!membersResolved)
            {
                connectionTypes.Add(route.Route, "Uavklart");
                continue;
            }

            if (route.Members.Count == 1)
            {
                connectionTypes.Add(route.Route, "Enkeltmedlem");
                continue;
            }

            connectionTypes.Add(route.Route, AreMembersConnectorConnected(doc, route.Members, token)
                ? "Fysisk connector" : "Manuelt definert i kø");
        }
        return connectionTypes;
    }

    private static void RefreshSharedQueueReport(Document doc, string queuePath, string reports,
        CancellationToken token, List<string> log)
    {
        try
        {
            Directory.CreateDirectory(reports);
            using var queueLock = new FileStream(queuePath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            DrofusRouteQueue queue = DrofusRouteQueueStore.Load(queuePath, doc.PathName,
                DrofusRouteQueueStore.FbuViewUid);
            WriteSharedQueueReport(doc, queue, queuePath, reports, token, log);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("Felles Excel-liste kunne ikke leses fra køen eller oppdateres: "
                + queuePath, exception);
        }
    }

    private static void WriteSharedQueueReport(Document doc, DrofusRouteQueue queue, string queuePath,
        string reports, CancellationToken token, List<string> log)
    {
        string sharedReport = Path.Combine(reports, "FBU BAS strekk ko.xlsx");
        var reportTimer = Stopwatch.StartNew();
        try
        {
            IReadOnlyDictionary<string, string> connectionTypes = BuildQueueConnectionTypes(doc, queue, token);
            DrofusRouteQueueReport.Write(queue, queuePath, sharedReport, connectionTypes, overwriteExisting: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("Felles Excel-liste kunne ikke oppdateres: " + sharedReport
                + ". Modell-/køendringer fra handlingen kan allerede være committed.", exception);
        }

        int memberRows = queue.Routes.Sum(route => route.Members.Count);
        int fittingRows = queue.Routes.Sum(route => route.Members.Count(member => member.IsFitting));
        log.Add("Excel (felles, oppdatert køliste): " + sharedReport + "; grupper=" + queue.Routes.Count
            + ", medlemsrader=" + memberRows + ", fittings=" + fittingRows
            + " (" + reportTimer.ElapsedMilliseconds + " ms).");
        try
        {
            int deletedReports = DrofusRouteQueueReport.DeleteTimestampedQueueReports(reports, sharedReport).Count;
            log.Add("Eldre tidsstemplede STA Excel-lister slettet: " + deletedReports);
        }
        catch (Exception exception)
        {
            log.Add("ADVARSEL: enkelte eldre tidsstemplede STA Excel-lister kunne ikke slettes: " + exception.Message);
        }
    }

    private static string? Scope(Document doc, Element e, Dictionary<long, bool>? busbarTypeCache = null)
    {
        if (e.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray || e is ElementType || e.Location is not LocationCurve)
            return "Bare rette kabelbrosegmenter med kurve stottes.";
        if (Text(e, "FOB_Entreprise") != "K5B") return "Elementet er utenfor K5B.";
        var exclusions = e.GetParameters("MC Exclude From IFC View");
        if (exclusions.Count == 1 && exclusions[0].StorageType == StorageType.Integer && exclusions[0].AsInteger() != 0)
            return "Elementet er ekskludert fra IFC og utenfor FBU-registreringen.";
        if (IsBusbarType(doc, e, busbarTypeCache)) return "Stromskinne er utenfor omfang.";
        return null;
    }
    private static string? FittingScope(Document doc, Element fitting, Dictionary<long, bool>? busbarTypeCache = null)
    {
        if (fitting.Category?.Id.Value != (long)BuiltInCategory.OST_CableTrayFitting || fitting is not FamilyInstance)
            return "Bare kabelbrofittings kan brukes som connector-kontekst.";
        if (Text(fitting, "FOB_Entreprise") != "K5B") return "Fittinget er utenfor K5B.";
        var exclusions = fitting.GetParameters("MC Exclude From IFC View");
        if (exclusions.Count == 1 && exclusions[0].StorageType == StorageType.Integer && exclusions[0].AsInteger() != 0)
            return "Fittinget er ekskludert fra IFC og utenfor FBU-overføringen.";
        if (IsBusbarType(doc, fitting, busbarTypeCache))
            return "Strømskinnefitting er utenfor omfang.";
        return null;
    }
    private static bool IsBusbarType(Document doc, Element element, Dictionary<long, bool>? cache)
    {
        long typeId = element.GetTypeId().Value;
        if (cache is not null && cache.TryGetValue(typeId, out bool isBusbar)) return isBusbar;
        Element type = doc.GetElement(new ElementId(typeId));
        isBusbar = (type.Name + " "
            + type.get_Parameter(BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM)?.AsString())
            .IndexOf("Strømskinne", StringComparison.OrdinalIgnoreCase) >= 0;
        if (cache is not null) cache[typeId] = isBusbar;
        return isBusbar;
    }
    private static HashSet<string> ConnectedCableTrayUniqueIds(Element fitting)
    {
        if (fitting is not FamilyInstance instance || instance.MEPModel?.ConnectorManager is not ConnectorManager manager)
            throw new InvalidOperationException("Fitting mangler MEP ConnectorManager: " + fitting.Id.Value);
        var connectedUniqueIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Connector connector in manager.Connectors)
        {
            if (connector.ConnectorType != ConnectorType.End) continue;
            foreach (Connector connected in connector.AllRefs)
            {
                Element owner = connected.Owner;
                if (owner.Id.Value == fitting.Id.Value || connected.ConnectorType != ConnectorType.End
                    || owner.Category?.Id.Value != (long)BuiltInCategory.OST_CableTray
                    || !connector.IsConnectedTo(connected) || !connected.IsConnectedTo(connector))
                    continue;
                connectedUniqueIds.Add(owner.UniqueId);
            }
        }
        return connectedUniqueIds;
    }
    private static string? QueueMemberScope(Document doc, Element element) =>
        element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting
            ? FittingScope(doc, element) : Scope(doc, element);

    private static IList<Element> VerificationElements(Document doc, IEnumerable<DrofusQueuedRoute> routes)
    {
        var fittingIds = routes.SelectMany(route => route.Members).Where(member => member.IsFitting)
            .Select(member => member.UniqueId).ToHashSet(StringComparer.Ordinal);
        return new FilteredElementCollector(doc)
            .WherePasses(new ElementMulticategoryFilter(new[] {
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting
            }))
            .WhereElementIsNotElementType().ToElements()
            .Where(element => element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTray
                || fittingIds.Contains(element.UniqueId)).ToList();
    }

    private static HashSet<long> Visible(Document doc, View? view = null, bool includeFittings = false) =>
        new FilteredElementCollector(doc, (view ?? doc.ActiveView).Id)
        .WherePasses(new ElementMulticategoryFilter(includeFittings
            ? new[] { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting }
            : new[] { BuiltInCategory.OST_CableTray }))
        .WhereElementIsNotElementType().ToElementIds().Select(id => id.Value).ToHashSet();
    private static Parameter StringParameter(Element element, string name)
    {
        var parameters = element.GetParameters(name);
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.String)
            throw new InvalidOperationException("Ugyldig " + name + " på ElementId " + element.Id.Value + ".");
        return parameters[0];
    }
    private static string Text(Element e, string name)
    {
        return StringParameter(e, name).AsString() ?? "";
    }
    private static Parameter OccurrenceParameter(Element e)
    {
        var parameters = e.GetParameters("drofus_occurrence_id");
        if (parameters.Count != 1 || parameters[0].StorageType != StorageType.Integer)
            throw new InvalidOperationException("Ugyldig drofus_occurrence_id på ElementId " + e.Id.Value + ".");
        return parameters[0];
    }
    private static int OccurrenceId(Element e) => OccurrenceParameter(e).AsInteger();
    private static int RoomId(Element e)
    {
        var parameters = e.GetParameters("dRofus_RoomID");
        if (parameters.Count != 1) return 0;
        Parameter parameter = parameters[0];
        return parameter.StorageType switch
        {
            StorageType.Integer => Math.Max(0, parameter.AsInteger()),
            StorageType.String => DrofusRouteQueueStore.ParsePositiveRoomId(parameter.AsString()),
            _ => 0
        };
    }
    private static DrofusQueuedMember ReadMember(Element e)
    {
        Element type = e.Document.GetElement(e.GetTypeId());
        bool isFitting = e.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting;
        return new DrofusQueuedMember {
        ElementId = e.Id.Value, UniqueId = e.UniqueId, OccurrenceId = OccurrenceId(e),
        TypeName = type.Name, FamilyName = type.get_Parameter(BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM)?.AsString() ?? "",
        DeliveryPackage = Text(e, "FOB_Leveransepakke"),
        IsC4 = type.Name.Contains("C4", StringComparison.OrdinalIgnoreCase),
        IsFitting = isFitting,
        WidthMm = ReadQueueDimension(e, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, "Tray Width"),
        HeightMm = ReadQueueDimension(e, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, "Tray Height"),
        LengthFeet = isFitting ? 0 : ((LocationCurve)e.Location).Curve.Length, Mark = Text(e, "FOB_Merkestreng"),
        Sequence = Text(e, "FOB_Sekvensnummer"), RoomId = RoomId(e),
        RoomNumber = Text(e, "dRofus_RoomfunctionNo"), RoomName = Text(e, "Romnavn"), State = State(e) };
    }
    private static double ReadQueueDimension(Element element, BuiltInParameter builtIn, string fittingParameterName)
    {
        Parameter? parameter = element.get_Parameter(builtIn);
        if (parameter is null && element.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)
        {
            var parameters = element.GetParameters(fittingParameterName);
            if (parameters.Count == 1) parameter = parameters[0];
        }
        if (parameter is null || parameter.StorageType != StorageType.Double
            || !double.IsFinite(parameter.AsDouble()) || parameter.AsDouble() <= 0)
            throw new InvalidOperationException("Mangler entydig positiv " + fittingParameterName
                + " på ElementId " + element.Id.Value + ".");
        return parameter.AsDouble() * 304.8;
    }
    private static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string DescribeStateDifference(string before, string after)
    {
        string[] beforeValues = Encoding.UTF8.GetString(Convert.FromBase64String(before)).Split('\n');
        string[] afterValues = Encoding.UTF8.GetString(Convert.FromBase64String(after)).Split('\n');
        int count = Math.Max(beforeValues.Length, afterValues.Length);
        return string.Join(" | ", Enumerable.Range(0, count)
            .Where(index => !string.Equals(index < beforeValues.Length ? beforeValues[index] : "<missing>",
                index < afterValues.Length ? afterValues[index] : "<missing>", StringComparison.Ordinal))
            .Select(index => (index < beforeValues.Length ? beforeValues[index] : "<missing>") + " => "
                + (index < afterValues.Length ? afterValues[index] : "<missing>"))
            .Take(6));
    }
    private static string State(Element e, params string[] excludedParameterNames)
    {
        var excluded = excludedParameterNames.ToHashSet(StringComparer.Ordinal);
        var values = new List<string> { e.Id.Value.ToString(), e.UniqueId, e.GetTypeId().Value.ToString(), e.Pinned.ToString() };
        foreach (Element subject in new[] { e, e.Document.GetElement(e.GetTypeId()) })
            foreach (Parameter p in subject.Parameters.Cast<Parameter>().OrderBy(p => p.Id.Value))
            {
                if (excluded.Contains(p.Definition.Name)) continue;
                values.Add(subject.Id.Value + "|" + p.Id.Value + "=" + (p.StorageType switch {
                    StorageType.String => p.AsString() ?? "", StorageType.Integer => p.AsInteger().ToString(CultureInfo.InvariantCulture),
                    StorageType.Double => F(p.AsDouble()), StorageType.ElementId => p.AsElementId().Value.ToString(), _ => "" }));
            }
        if (e.Location is LocationCurve lc)
        {
            foreach (XYZ p in lc.Curve.Tessellate()) values.Add(string.Join(",", F(p.X), F(p.Y), F(p.Z)));
            values.Add(F(lc.Curve.Length));
        }
        if (e is FamilyInstance fitting
            && e.Category?.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)
        {
            Transform transform = fitting.GetTransform();
            foreach (XYZ point in new[] { transform.Origin, transform.BasisX, transform.BasisY, transform.BasisZ })
                values.Add(string.Join(",", F(point.X), F(point.Y), F(point.Z)));
        }
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", values)));
    }
    private static bool StateMatchesExceptTransferValues(string expectedState, string currentState, Element element)
    {
        var markParameters = element.GetParameters("FOB_Merkestreng");
        var sequenceParameters = element.GetParameters("FOB_Sekvensnummer");
        if (markParameters.Count != 1 || markParameters[0].StorageType != StorageType.String
            || sequenceParameters.Count != 1 || sequenceParameters[0].StorageType != StorageType.String)
            return false;
        string[] prefixes = {
            element.Id.Value + "|" + markParameters[0].Id.Value + "=",
            element.Id.Value + "|" + sequenceParameters[0].Id.Value + "="
        };
        string[] expectedValues = Encoding.UTF8.GetString(Convert.FromBase64String(expectedState)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        string[] currentValues = Encoding.UTF8.GetString(Convert.FromBase64String(currentState)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        return expectedValues.SequenceEqual(currentValues, StringComparer.Ordinal);
    }
    private static bool StateMatchesForBlockedMarkTransfer(string expectedState, string currentState, Element element)
    {
        string[] expected = Encoding.UTF8.GetString(Convert.FromBase64String(expectedState)).Split('\n');
        string[] current = Encoding.UTF8.GetString(Convert.FromBase64String(currentState)).Split('\n');
        if (expected.Length < 4 || current.Length < 4
            || !expected.Take(4).SequenceEqual(current.Take(4), StringComparer.Ordinal))
            return false;
        string[] expectedGeometry = expected.Skip(4).Where(value => !value.Contains('=')).ToArray();
        string[] currentGeometry = current.Skip(4).Where(value => !value.Contains('=')).ToArray();
        return expectedGeometry.SequenceEqual(currentGeometry, StringComparer.Ordinal);
    }
    private static bool StateMatchesForRegisterMerge(string expectedState, string currentState, Element element)
    {
        var markParameters = element.GetParameters("FOB_Merkestreng");
        var sequenceParameters = element.GetParameters("FOB_Sekvensnummer");
        if (markParameters.Count != 1 || markParameters[0].StorageType != StorageType.String
            || sequenceParameters.Count != 1 || sequenceParameters[0].StorageType != StorageType.String)
            return false;
        var prefixes = new List<string> {
            element.Id.Value + "|" + markParameters[0].Id.Value + "=",
            element.Id.Value + "|" + sequenceParameters[0].Id.Value + "="
        };
        Parameter? editedBy = element.GetParameters("Edited by").FirstOrDefault();
        if (editedBy is not null) prefixes.Add(element.Id.Value + "|" + editedBy.Id.Value + "=");
        string[] expectedValues = Encoding.UTF8.GetString(Convert.FromBase64String(expectedState)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        string[] currentValues = Encoding.UTF8.GetString(Convert.FromBase64String(currentState)).Split('\n')
            .Where(value => !prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        return expectedValues.SequenceEqual(currentValues, StringComparer.Ordinal);
    }
    private sealed class Reject(List<string> log) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var messages = accessor.GetFailureMessages();
            foreach (var m in messages) log.Add("REVIT: " + m.GetDescriptionText());
            return messages.Count == 0 ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
        }
    }
}

