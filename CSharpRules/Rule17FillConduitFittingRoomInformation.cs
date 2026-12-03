#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace CW.Assistant.Generated;

public sealed class Rule17FillConduitFittingRoomInformation
{
    private const string ModelTitle = "U_F_BAS_FBU_RIE_XXX";
    private const string ModelPath = "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt";
    private const string Enterprise = "K5B";
    private const string RoomNameParameter = "Romnavn";
    private const string RoomNumberParameter = "dRofus_RoomfunctionNo";
    private const string ReportDirectoryName = "logs";

    private sealed record Source(Element Element, string Size);

    private sealed record Plan(
        Element Target,
        string Size,
        string BeforeName,
        string BeforeNumber,
        string AfterName,
        string AfterNumber,
        Source[] Sources,
        string Status,
        string Reason);

    private static readonly string[] Headers =
    {
        "Status", "ElementId", "UniqueId", "Leveransepakke", "Familie", "Type", "Size",
        "Romnavn før", "Romnavn etter", "dRofus_RoomfunctionNo før", "dRofus_RoomfunctionNo etter",
        "Tilkoblede kilde-ElementId-er", "Kildeverdier", "Årsak"
    };
    private static readonly string[] SourceHeaders =
    {
        "Status", "ElementId", "UniqueId", "Size", "Romnavn", "dRofus_RoomfunctionNo", "Årsak"
    };

    public string Run(UIApplication ui, Document? document, CancellationToken token, bool apply, string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (document is null || ui.ActiveUIDocument?.Document.PathName != ModelPath
            || !string.Equals(document.Title, ModelTitle, StringComparison.Ordinal)
            || !string.Equals(document.PathName, ModelPath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Regel 17 støtter bare den bekreftede BAS FBU-modellen.");
        }

        token.ThrowIfCancellationRequested();
        string root = ResolveWorkspaceRoot(workspaceRoot);
        string reportDirectory = Path.Combine(root, ReportDirectoryName, "reports");
        string historyPath = Path.Combine(root, ReportDirectoryName, "history", "Rule17_RoomInformationFromConduit.log");
        Directory.CreateDirectory(reportDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);

        var targets = new FilteredElementCollector(document)
            .OfCategory(BuiltInCategory.OST_ConduitFitting)
            .WhereElementIsNotElementType()
            .Where(element => HasEnterprise(element, Enterprise))
            .OrderBy(element => element.Id.Value)
            .ToArray();
        var sourceElements = new FilteredElementCollector(document)
            .OfCategory(BuiltInCategory.OST_Conduit)
            .WhereElementIsNotElementType()
            .Where(element => HasEnterprise(element, Enterprise))
            .OrderBy(element => element.Id.Value)
            .ToArray();

        var sourceCandidates = new List<Source>();
        var sourceRows = new List<string[]>();
        int sourceSizeUnresolved = 0;
        int sourceSizeOutOfScope = 0;
        int sourceGeometryUnresolved = 0;
        foreach (Element source in sourceElements)
        {
            token.ThrowIfCancellationRequested();
            if (!TryGetInstanceText(source, "Size", out string size, out _))
            {
                sourceSizeUnresolved++;
                sourceRows.Add(ToSourceRow(source, "BLOCKED_SIZE", string.Empty,
                    "Size mangler, er duplisert eller er ikke String-instansparameter."));
                continue;
            }
            if (!Rule14RoomValueValidator.HasValidMillimeterSizes(size))
            {
                sourceSizeUnresolved++;
                sourceRows.Add(ToSourceRow(source, "BLOCKED_SIZE", size,
                    "Size er ikke en entydig gyldig millimeterdimensjon."));
                continue;
            }
            if (!Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
            {
                sourceSizeOutOfScope++;
                sourceRows.Add(ToSourceRow(source, "EXCLUDED_SIZE", size, "Size er under 50 mm."));
                continue;
            }

            if (source.Location is not LocationCurve location || location.Curve is not Line)
            {
                sourceGeometryUnresolved++;
                sourceRows.Add(ToSourceRow(source, "BLOCKED_LOCATION", size, "Mangler rett LocationCurve (Line)."));
                continue;
            }
            sourceCandidates.Add(new Source(source, size));
            sourceRows.Add(ToSourceRow(source,
                Rule17RoomFillPolicy.IsMissingRoomText(ReadTextOrEmpty(source, RoomNameParameter))
                    || Rule17RoomFillPolicy.IsMissingRoomText(ReadTextOrEmpty(source, RoomNumberParameter))
                    ? "ROOM_TEXT_INCOMPLETE" : "AVAILABLE",
                size,
                "K5B-trekkerør på minst 50 mm med rett kurvegeometri; brukes bare ved fysisk fitting-tilkobling.",
                includeRoomValues: true));
        }

        var plans = new List<Plan>();
        foreach (Element target in targets)
        {
            token.ThrowIfCancellationRequested();
            plans.Add(CreatePlan(document, target, sourceCandidates));
        }

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string reportPath = Path.Combine(reportDirectory, "Regel 17 rominfo trekkerørsfittings " + timestamp + ".xlsx");
        string planPath = Path.Combine(reportDirectory, "Regel 17 rominfo skriveplan " + timestamp + ".tsv");
        if (File.Exists(reportPath) || File.Exists(planPath))
            throw new IOException("Regel 17-rapporten finnes allerede for tidsstempelet " + timestamp + ".");

        var log = new List<string>
        {
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            "Modell=" + ModelPath,
            "Omfang=K5B OST_ConduitFitting med Size >= 50 mm; kilder=K5B OST_Conduit med Size >= 50 mm.",
            "Kildevalg=kun fysisk gjensidig connector-tilkoblet K5B-trekkerør med rett LocationCurve (Line); ingen nærhetsfallback.",
            "Mål=" + targets.Length.ToString(CultureInfo.InvariantCulture)
                + "; kvalifiserte kilder=" + sourceCandidates.Count.ToString(CultureInfo.InvariantCulture)
                + "; kilder med manglende/feiltypet Size=" + sourceSizeUnresolved.ToString(CultureInfo.InvariantCulture)
                + "; kilder under 50 mm=" + sourceSizeOutOfScope.ToString(CultureInfo.InvariantCulture)
                + "; kilder uten rett kurveplassering=" + sourceGeometryUnresolved.ToString(CultureInfo.InvariantCulture),
            "Modus=" + (apply ? "utføring" : "forhåndsvisning")
        };

        File.WriteAllLines(planPath, new[] { string.Join("\t", Headers) }
            .Concat(plans.Select(plan => string.Join("\t", ToRow(plan, false).Select(Clean)))), new UTF8Encoding(false));

        Plan[] writes = plans.Where(plan => plan.Status == "ELIGIBLE").ToArray();
        bool committed = false;
        if (apply && writes.Length > 0)
        {
            try
            {
                ExecuteWrites(ui, document, token, plans, sourceCandidates, writes, log);
            }
            catch (Exception exception)
            {
                log.Add("FEIL FØR BEKREFTET COMMIT: " + exception);
                try
                {
                    AppendHistory(historyPath, log);
                }
                catch (Exception logException)
                {
                    throw new AggregateException("Regel 17 feilet og historikkloggen kunne heller ikke skrives.",
                        exception, logException);
                }
                throw new InvalidOperationException("Regel 17 feilet; skriveplanen er bevart på " + planPath + ".",
                    exception);
            }
            committed = true;
        }

        try
        {
            foreach (Plan plan in plans)
            {
                string expectedName = apply && committed && plan.Status == "ELIGIBLE" ? plan.AfterName : plan.BeforeName;
                string expectedNumber = apply && committed && plan.Status == "ELIGIBLE" ? plan.AfterNumber : plan.BeforeNumber;
                if (ReadTextOrEmpty(plan.Target, RoomNameParameter) != expectedName
                    || ReadTextOrEmpty(plan.Target, RoomNumberParameter) != expectedNumber)
                {
                    throw new InvalidOperationException("Etterkontroll feilet på fitting ElementId " + plan.Target.Id.Value + ".");
                }
            }

            List<string[]> rows = plans.Select(plan => ToRow(plan, apply && committed)).ToList();
            ExcelListReportWriter.Write(reportPath, new[]
            {
                new ExcelListReportWriter.WorksheetData("K5B fittings", Headers, rows),
                new ExcelListReportWriter.WorksheetData("K5B kilder", SourceHeaders, sourceRows)
            });
            log.Add("Fittings=" + plans.Count.ToString(CultureInfo.InvariantCulture)
                + "; skrevet og verifisert=" + (apply && committed ? writes.Length : 0).ToString(CultureInfo.InvariantCulture)
                + "; planlagt=" + (!apply ? writes.Length : 0).ToString(CultureInfo.InvariantCulture)
                + "; blokkerte=" + plans.Count(plan => plan.Status.StartsWith("BLOCKED", StringComparison.Ordinal))
                    .ToString(CultureInfo.InvariantCulture)
                + "; allerede komplette=" + plans.Count(plan => plan.Status == "COMPLETE").ToString(CultureInfo.InvariantCulture));
            log.Add("Skriveplan=" + planPath);
            log.Add("Excelrapport=" + reportPath);
            AppendHistory(historyPath, log);
            return "Regel 17: " + string.Join(Environment.NewLine, log);
        }
        catch (Exception exception) when (committed)
        {
            log.Add("FEIL ETTER COMMIT: Modellendringen er committed og ikke tilbakeført. " + exception);
            try
            {
                AppendHistory(historyPath, log);
            }
            catch (Exception logException)
            {
                return "Regel 17 FEIL ETTER COMMIT: rominformasjonen er skrevet, men rapportering og historikk feilet. "
                    + exception.Message + "; historikkfeil=" + logException.Message;
            }
            return "Regel 17 FEIL ETTER COMMIT: rominformasjonen er skrevet, men etterkontroll/rapportering feilet. "
                + exception.Message + Environment.NewLine + string.Join(Environment.NewLine, log);
        }
    }

    private static string[] ToSourceRow(
        Element source,
        string status,
        string size,
        string reason,
        bool includeRoomValues = false) =>
        new[]
        {
            status,
            source.Id.Value.ToString(CultureInfo.InvariantCulture),
            source.UniqueId,
            size,
            includeRoomValues ? ReadTextOrEmpty(source, RoomNameParameter) : string.Empty,
            includeRoomValues ? ReadTextOrEmpty(source, RoomNumberParameter) : string.Empty,
            reason
        };

    private static void ExecuteWrites(
        UIApplication ui,
        Document document,
        CancellationToken token,
        IReadOnlyList<Plan> plans,
        IReadOnlyList<Source> sources,
        IReadOnlyList<Plan> writes,
        List<string> log)
    {
        var allowedParameters = writes.ToDictionary(plan => plan.Target.Id.Value,
            _ => new HashSet<string>(new[] { RoomNameParameter, RoomNumberParameter }, StringComparer.Ordinal));
        Element[] observed = plans.Select(plan => plan.Target)
            .Concat(sources.Select(source => source.Element))
            .DistinctBy(element => element.Id.Value)
            .ToArray();
        var fingerprints = observed.ToDictionary(element => element.Id.Value,
            element => Fingerprint(element, allowedParameters.GetValueOrDefault(element.Id.Value)));
        HashSet<long> elementIds = new FilteredElementCollector(document)
            .WhereElementIsNotElementType()
            .ToElementIds()
            .Select(id => id.Value)
            .ToHashSet();
        var unexpectedChanges = new HashSet<long>();

        void Changed(object? sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args)
        {
            if (!args.GetDocument().Equals(document)) return;
            foreach (ElementId id in args.GetModifiedElementIds())
                if (!fingerprints.ContainsKey(id.Value)) unexpectedChanges.Add(id.Value);
            foreach (ElementId id in args.GetAddedElementIds().Concat(args.GetDeletedElementIds()))
                unexpectedChanges.Add(id.Value);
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

        using var group = new TransactionGroup(document, "Fyll rominformasjon på K5B trekkerørsfittings");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Transaksjonsgruppen kunne ikke startes.");
        ui.DialogBoxShowing += Dialog;
        ui.Application.DocumentChanged += Changed;
        try
        {
            foreach (Plan[] batch in writes.Chunk(100))
            {
                token.ThrowIfCancellationRequested();
                using var transaction = new Transaction(document, "Fyll manglende rominformasjon på trekkerørsfittings");
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Transaksjonen kunne ikke startes.");
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetForcedModalHandling(true)
                    .SetClearAfterRollback(true)
                    .SetFailuresPreprocessor(new RejectFailures(log)));

                foreach (Plan plan in batch)
                {
                    token.ThrowIfCancellationRequested();
                    Plan fresh = CreatePlan(document, plan.Target, sources);
                    if (fresh.Status != "ELIGIBLE"
                        || fresh.BeforeName != plan.BeforeName
                        || fresh.BeforeNumber != plan.BeforeNumber
                        || fresh.AfterName != plan.AfterName
                        || fresh.AfterNumber != plan.AfterNumber
                        || !fresh.Sources.Select(source => source.Element.Id.Value)
                            .SequenceEqual(plan.Sources.Select(source => source.Element.Id.Value)))
                    {
                        throw new InvalidOperationException("Skrivegrunnlaget endret siden planlegging for ElementId "
                            + plan.Target.Id.Value + ".");
                    }

                    Parameter? name = GetSingleStringParameter(plan.Target, RoomNameParameter);
                    Parameter? number = GetSingleStringParameter(plan.Target, RoomNumberParameter);
                    if (name is null || number is null)
                        throw new InvalidOperationException("Romtekstparameterne ble endret siden planlegging for ElementId "
                            + plan.Target.Id.Value + ".");
                    if (plan.BeforeName != plan.AfterName && !name.Set(plan.AfterName))
                        throw new InvalidOperationException("Romnavn kunne ikke skrives på ElementId " + plan.Target.Id.Value + ".");
                    if (plan.BeforeNumber != plan.AfterNumber && !number.Set(plan.AfterNumber))
                        throw new InvalidOperationException("Romnummer kunne ikke skrives på ElementId " + plan.Target.Id.Value + ".");
                }

                TransactionStatus status = transaction.Commit();
                log.Add("Batch=" + batch.Length.ToString(CultureInfo.InvariantCulture) + "; status=" + status);
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException("Batch-commit ikke bekreftet: " + status + ".");
            }

            token.ThrowIfCancellationRequested();
            foreach (Plan plan in plans)
            {
                bool written = plan.Status == "ELIGIBLE";
                string expectedName = written ? plan.AfterName : plan.BeforeName;
                string expectedNumber = written ? plan.AfterNumber : plan.BeforeNumber;
                if (ReadTextOrEmpty(plan.Target, RoomNameParameter) != expectedName
                    || ReadTextOrEmpty(plan.Target, RoomNumberParameter) != expectedNumber)
                {
                    throw new InvalidOperationException("Etterkontroll feilet på ElementId " + plan.Target.Id.Value + ".");
                }
            }

            foreach (Element element in observed)
                if (fingerprints[element.Id.Value] != Fingerprint(element, allowedParameters.GetValueOrDefault(element.Id.Value)))
                    throw new InvalidOperationException("Utilsiktet parameter-, geometri- eller connectorendring på ElementId "
                        + element.Id.Value + ".");
            HashSet<long> afterIds = new FilteredElementCollector(document)
                .WhereElementIsNotElementType()
                .ToElementIds()
                .Select(id => id.Value)
                .ToHashSet();
            if (!elementIds.SetEquals(afterIds))
                throw new InvalidOperationException("Elementutvalget ble endret under Regel 17.");
            if (unexpectedChanges.Count > 0)
                throw new InvalidOperationException("Utilsiktede følgeendringer utenfor mål/kilder: "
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

    private static Plan CreatePlan(Document document, Element target, IReadOnlyList<Source> sources)
    {
        string size = ReadTextOrEmpty(target, "Size");
        string beforeName = ReadTextOrEmpty(target, RoomNameParameter);
        string beforeNumber = ReadTextOrEmpty(target, RoomNumberParameter);
        Plan Block(string status, string reason) => new(target, size, beforeName, beforeNumber,
            beforeName, beforeNumber, Array.Empty<Source>(), status, reason);

        if (!TryGetInstanceText(target, "Size", out size, out string sizeIssue))
            return Block("BLOCKED_SIZE", "Size på fittinget " + sizeIssue + ".");
        if (!Rule14RoomValueValidator.HasValidMillimeterSizes(size))
            return Block("BLOCKED_SIZE", "Size på fittinget er ikke en entydig gyldig millimeterdimensjon.");
        if (!Rule14RoomValueValidator.HasSizeAtLeast50Mm(size))
            return Block("EXCLUDED_SIZE", "Fittingets Size er under 50 mm; ikke i regelomfanget.");

        Parameter? nameParameter = GetSingleStringParameter(target, RoomNameParameter);
        Parameter? numberParameter = GetSingleStringParameter(target, RoomNumberParameter);
        if (nameParameter is null || numberParameter is null)
            return Block("BLOCKED_PARAMETER", "Romnavn eller romnummer mangler, er duplisert eller er ikke String-instansparameter.");

        bool missingName = Rule17RoomFillPolicy.IsMissingRoomText(beforeName);
        bool missingNumber = Rule17RoomFillPolicy.IsMissingRoomText(beforeNumber);
        if (!missingName && !missingNumber)
            return new Plan(target, size, beforeName, beforeNumber, beforeName, beforeNumber,
                Array.Empty<Source>(), "COMPLETE", "Begge romfeltene har eksisterende verdier; de bevares.");

        if (document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(document, target.Id) == CheckoutStatus.OwnedByOtherUser)
        {
            return Block("BLOCKED_OWNERSHIP", "Fittinget eies av en annen bruker.");
        }

        Source[] connectedSources = GetConnectedStraightSources(target, sources);
        if (connectedSources.Length == 0)
            return Block("BLOCKED_SOURCE",
                "Fant ikke et fysisk tilkoblet, rett K5B-trekkerør på minst 50 mm med gyldig rominformasjon.");

        var sourceValues = connectedSources.Select(source => (
            RoomName: ReadTextOrEmpty(source.Element, RoomNameParameter),
            RoomNumber: ReadTextOrEmpty(source.Element, RoomNumberParameter))).ToArray();
        if (Rule17RoomFillPolicy.HasMissingSourceValues(sourceValues))
        {
            return new Plan(target, size, beforeName, beforeNumber, beforeName, beforeNumber,
                connectedSources, "BLOCKED_SOURCE_VALUE",
                "Minst ett fysisk tilkoblet rettstrekk mangler gyldig Romnavn eller dRofus_RoomfunctionNo.");
        }
        if (Rule17RoomFillPolicy.HasConflictingSourceValues(sourceValues))
        {
            return new Plan(target, size, beforeName, beforeNumber, beforeName, beforeNumber,
                connectedSources, "BLOCKED_CONFLICT",
                "Fysisk tilkoblede rettstrekk har ulike romverdier; fittinget endres ikke.");
        }

        (string sourceName, string sourceNumber) = sourceValues[0];
        (string afterName, string afterNumber) = Rule17RoomFillPolicy.FillMissingValues(
            beforeName, beforeNumber, sourceName, sourceNumber);
        if ((missingName && nameParameter.IsReadOnly) || (missingNumber && numberParameter.IsReadOnly))
            return new Plan(target, size, beforeName, beforeNumber, beforeName, beforeNumber,
                connectedSources, "BLOCKED_READONLY",
                "Minst ett manglende romfelt er skrivebeskyttet.");

        return new Plan(target, size, beforeName, beforeNumber, afterName, afterNumber, connectedSources,
            "ELIGIBLE", "Bare manglende romfelt fylles fra fysisk tilkoblet rettstrekk.");
    }

    private static string[] ToRow(Plan plan, bool verified)
    {
        string status = verified && plan.Status == "ELIGIBLE" ? "VERIFIED" : plan.Status;
        return new[]
        {
            status,
            plan.Target.Id.Value.ToString(CultureInfo.InvariantCulture),
            plan.Target.UniqueId,
            ReadTextOrEmpty(plan.Target, "FOB_Leveransepakke"),
            GetFamilyName(plan.Target),
            plan.Target.Document.GetElement(plan.Target.GetTypeId())?.Name ?? string.Empty,
            plan.Size,
            plan.BeforeName,
            verified && plan.Status == "ELIGIBLE" ? ReadTextOrEmpty(plan.Target, RoomNameParameter) : plan.AfterName,
            plan.BeforeNumber,
            verified && plan.Status == "ELIGIBLE" ? ReadTextOrEmpty(plan.Target, RoomNumberParameter) : plan.AfterNumber,
            string.Join(",", plan.Sources.Select(source => source.Element.Id.Value.ToString(CultureInfo.InvariantCulture))),
            string.Join(" | ", plan.Sources.Select(source => source.Element.Id.Value.ToString(CultureInfo.InvariantCulture)
                + ": Size=" + source.Size + "; Romnavn=" + ReadTextOrEmpty(source.Element, RoomNameParameter)
                + "; dRofus_RoomfunctionNo=" + ReadTextOrEmpty(source.Element, RoomNumberParameter))),
            plan.Reason
        };
    }

    private static Source[] GetConnectedStraightSources(Element target, IReadOnlyList<Source> sources)
    {
        if (target is not FamilyInstance instance
            || instance.MEPModel?.ConnectorManager is not ConnectorManager manager)
            return Array.Empty<Source>();

        var connectedIds = new HashSet<long>();
        foreach (Connector connector in manager.Connectors)
        {
            if (connector.ConnectorType != ConnectorType.End) continue;
            foreach (Connector connected in connector.AllRefs)
            {
                if (connected.Owner.Id.Value == target.Id.Value
                    || connected.ConnectorType != ConnectorType.End
                    || !connector.IsConnectedTo(connected)
                    || !connected.IsConnectedTo(connector))
                    continue;
                connectedIds.Add(connected.Owner.Id.Value);
            }
        }

        return Rule17RoomFillPolicy.SelectConnected(
            sources, source => source.Element.Id.Value, connectedIds);
    }

    private static bool TryGetInstanceText(Element element, string name, out string value, out string issue)
    {
        value = string.Empty;
        IList<Parameter> parameters = element.GetParameters(name);
        if (parameters.Count != 1)
        {
            issue = parameters.Count == 0 ? "mangler" : "er duplisert";
            return false;
        }
        if (parameters[0].StorageType != StorageType.String)
        {
            issue = "er ikke String";
            return false;
        }
        value = parameters[0].AsString() ?? string.Empty;
        issue = string.Empty;
        return true;
    }

    private static Parameter? GetSingleStringParameter(Element element, string name)
    {
        IList<Parameter> parameters = element.GetParameters(name);
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
            ? parameters[0]
            : null;
    }

    private static string ReadTextOrEmpty(Element element, string name) =>
        TryGetInstanceText(element, name, out string value, out _) ? value : string.Empty;

    private static bool HasEnterprise(Element element, string expected)
    {
        IList<Parameter> parameters = element.GetParameters("FOB_Entreprise");
        return parameters.Count == 1 && parameters[0].StorageType == StorageType.String
            && string.Equals(parameters[0].AsString(), expected, StringComparison.Ordinal);
    }

    private static string GetFamilyName(Element element) =>
        element is FamilyInstance instance ? instance.Symbol.Family?.Name ?? string.Empty
            : element.Document.GetElement(element.GetTypeId()) is ElementType type ? type.FamilyName : string.Empty;

    internal static string Fingerprint(Element element, HashSet<string>? allowedParameters)
    {
        var values = new List<string> { element.UniqueId, element.GetTypeId().Value.ToString(CultureInfo.InvariantCulture) };
        foreach (Parameter parameter in element.Parameters.Cast<Parameter>().OrderBy(parameter => parameter.Id.Value))
        {
            if (parameter.Id.Value == (long)BuiltInParameter.EDITED_BY
                || allowedParameters?.Contains(parameter.Definition.Name) == true)
                continue;
            string value = parameter.StorageType switch
            {
                StorageType.String => parameter.AsString() ?? string.Empty,
                StorageType.Integer => parameter.AsInteger().ToString(CultureInfo.InvariantCulture),
                StorageType.Double => parameter.AsDouble().ToString("R", CultureInfo.InvariantCulture),
                StorageType.ElementId => parameter.AsElementId().Value.ToString(CultureInfo.InvariantCulture),
                _ => string.Empty
            };
            values.Add(parameter.Id.Value.ToString(CultureInfo.InvariantCulture) + "=" + value);
        }
        if (element.Location is LocationPoint point)
            values.Add(FormatPoint(point.Point) + ";" + point.Rotation.ToString("R", CultureInfo.InvariantCulture));
        if (element.Location is LocationCurve curve)
            values.Add(string.Join(";", curve.Curve.Tessellate().Select(FormatPoint)));

        ConnectorManager? manager = (element as FamilyInstance)?.MEPModel?.ConnectorManager
            ?? (element as Conduit)?.ConnectorManager;
        if (manager is not null)
        {
            foreach (Connector connector in manager.Connectors.Cast<Connector>().OrderBy(connector => connector.Id))
            {
                if (connector.ConnectorType != ConnectorType.End) continue;
                string connected = string.Join(",", connector.AllRefs.Cast<Connector>()
                    .Where(other => other.Owner.Id.Value != element.Id.Value
                        && connector.IsConnectedTo(other) && other.IsConnectedTo(connector))
                    .Select(other => other.Owner.Id.Value.ToString(CultureInfo.InvariantCulture) + "/" + other.Id)
                    .OrderBy(value => value, StringComparer.Ordinal));
                values.Add(connector.Id.ToString(CultureInfo.InvariantCulture) + ":"
                    + FormatPoint(connector.Origin) + ":" + FormatPoint(connector.CoordinateSystem.BasisZ) + ":" + connected);
            }
        }

        return string.Join("\n", values.Select(value => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value));
    }

    private static string FormatPoint(XYZ point) => string.Join(",", new[] { point.X, point.Y, point.Z }
        .Select(value => value.ToString("R", CultureInfo.InvariantCulture)));

    private static string Clean(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private static string ResolveWorkspaceRoot(string workspaceRoot)
    {
        if (workspaceRoot is null) throw new ArgumentNullException(nameof(workspaceRoot));
        if (workspaceRoot.Length > 1024) throw new ArgumentException("Arbeidsområderoten er for lang.");
        string root;
        if (workspaceRoot.Length == 0)
        {
            root = Path.GetDirectoryName(typeof(Rule17FillConduitFittingRoomInformation).Assembly.Location)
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
