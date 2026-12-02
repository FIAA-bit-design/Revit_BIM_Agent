using System.Globalization;

namespace Rule12Runner;

public class Rule12RunnerCommand : IRevitExtension<Rule12RunnerArgs>
{
    public IExtensionResult Run(IRevitExtensionContext context, Rule12RunnerArgs args, CancellationToken cancellationToken)
    {
        Document? document = context.UIApplication.ActiveUIDocument?.Document;
        if (document is null) return Result.Text.Failed("Ingen aktiv Revit-modell; Rule12Runner ble ikke kjørt.");

        bool isBasModel = string.Equals(document.Title, "U_F_BAS_FBU_RIE_XXX", StringComparison.Ordinal)
            && string.Equals(document.PathName, "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt", StringComparison.Ordinal);
        if (!isBasModel)
        {
            string activeView = document.ActiveView?.Name ?? "<none>";
            return Result.Text.Failed(
                $"Aktiv Revit-instans (PID {Environment.ProcessId}) viser ikke støttet BAS FBU-modell. " +
                $"Aktiv modell: '{document.Title}', sti: '{document.PathName}', view: '{activeView}'. " +
                "Koble Assistant til riktig Revit-instans med integrations/list-instances og integrations/connect; Rule12Runner ble ikke kjørt.");
        }
        
        if (string.IsNullOrWhiteSpace(args.ViewName))
            return Result.Text.Failed("ViewName må angis.");
        
        if (args.Action is not ("RegisterSelection" or "RegisterAndColor" or "RefreshFasitColors" or "SyncSequencesFromMarks" or "FillRoomInformation" or "FillRoomInformationInActiveView" or "RegisterSelectionFromFasit" or "SyncAppliedMarksFromFasit" or "SyncFasitOccurrenceAndMark" or "AppendSelection"
            or "TransferOccurrence" or "TransferOccurrenceSelection" or "ReconcileMarkView"
            or "ReapplyBlockedRoutes" or "DetachMember" or "PreviewBatch" or "ApplyBatch" or "UndoRoutes"))
            return Result.Text.Failed("BAS FBU støtter RegisterSelection, RegisterSelectionFromFasit, AppendSelection, " +
                "SyncAppliedMarksFromFasit, SyncFasitOccurrenceAndMark, FillRoomInformation, FillRoomInformationInActiveView, TransferOccurrence, ReconcileMarkView, " +
                "ReapplyBlockedRoutes, DetachMember, PreviewBatch, ApplyBatch og UndoRoutes.");
        
        if (args.Action != "RefreshFasitColors" && !string.IsNullOrWhiteSpace(args.RoomIssueElementIds))
            return Result.Text.Failed("RoomIssueElementIds kan bare brukes sammen med RefreshFasitColors.");
        
        IReadOnlySet<long>? roomIssueElementIds = null;
        if (!string.IsNullOrWhiteSpace(args.RoomIssueElementIds))
        {
            var parsedIds = new HashSet<long>();
            foreach (string value in args.RoomIssueElementIds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long elementId)
                    || elementId <= 0 || !parsedIds.Add(elementId))
                    return Result.Text.Failed("RoomIssueElementIds må være unike, positive Revit-ElementId-er separert med komma.");
            }
            if (parsedIds.Count == 0)
                return Result.Text.Failed("RoomIssueElementIds inneholder ingen gyldige ElementId-er.");
            roomIssueElementIds = parsedIds;
        }
        
        if (args.Action == "RegisterSelectionFromFasit" && args.PreviewOnly)
            return Result.Text.Failed("Sett PreviewOnly=false uttrykkelig for RegisterSelectionFromFasit.");
        
        if (args.Action == "DetachMember" && (string.IsNullOrWhiteSpace(args.RouteIds) || args.TargetRepresentativeElementId <= 0 || args.PreviewOnly))
            return Result.Text.Failed("DetachMember krever én RouteId, TargetRepresentativeElementId (elementet som fjernes) og PreviewOnly=false.");
        
        if (args.Action == "ReapplyBlockedRoutes" && string.IsNullOrWhiteSpace(args.RouteIds))
            return Result.Text.Failed("ReapplyBlockedRoutes krever eksplisitte RouteId-er.");
        
        if (args.Action == "ReapplyBlockedRoutes" && args.PreviewOnly)
            return Result.Text.Failed("Sett PreviewOnly=false uttrykkelig for ReapplyBlockedRoutes.");
        
        if (args.Action == "AppendSelection" && args.TargetRepresentativeElementId <= 0)
            return Result.Text.Failed("AppendSelection krever ElementId for eksisterende representant.");
        
        if (args.Action == "UndoRoutes" && string.IsNullOrWhiteSpace(args.RouteIds))
            return Result.Text.Failed("UndoRoutes krever eksplisitte RouteId-er.");
        
        if (args.Action == "UndoRoutes" && args.PreviewOnly)
            return Result.Text.Failed("Sett PreviewOnly=false uttrykkelig for UndoRoutes.");
        
        if (args.Action == "TransferOccurrenceSelection" && args.PreviewOnly)
            return Result.Text.Failed("Sett PreviewOnly=false uttrykkelig for TransferOccurrence.");
        
        if (cancellationToken.IsCancellationRequested) 
            return Result.Text.Failed("Rule12Runner ble avbrutt før kjøring.");

        try
        {
            string result;
            bool registerSelection = args.Action is "RegisterSelection" or "RegisterAndColor";
            bool refreshFasitColors = args.Action == "RefreshFasitColors";
            bool syncSequences = args.Action == "SyncSequencesFromMarks";
            bool fillRooms = args.Action == "FillRoomInformation";
            bool fillRoomsInActiveView = args.Action == "FillRoomInformationInActiveView";
            bool syncAppliedFasitMarks = args.Action == "SyncAppliedMarksFromFasit";
            bool syncFasitOccurrenceMark = args.Action == "SyncFasitOccurrenceAndMark";
            bool requiresActiveSelectionView = registerSelection || refreshFasitColors || syncSequences
                || fillRoomsInActiveView;
            
            string requiredView = args.Action == "RegisterSelectionFromFasit"
                ? CW.Assistant.Generated.DrofusRouteQueueStore.BasSelectionViewName
                : CW.Assistant.Generated.DrofusRouteQueueStore.BasViewName;
            
            bool viewMatches = fillRooms || syncAppliedFasitMarks || syncFasitOccurrenceMark
                ? args.ViewName == requiredView
                : requiresActiveSelectionView
                    ? args.ViewName == document.ActiveView.Name
                        && CW.Assistant.Generated.DrofusRouteQueueStore.IsRegisterSelectionSourceView(document.ActiveView.UniqueId)
                    : args.ViewName == requiredView;
            
            if (!viewMatches)
            {
                string activeView = document.ActiveView?.Name ?? "<none>";
                return Result.Text.Failed(
                    $"Rule12Runner krever viewet '{(syncAppliedFasitMarks || syncFasitOccurrenceMark ? requiredView : requiresActiveSelectionView ? "KS Kablebro dRofus (det aktive viewet må angis)" : requiredView)}'. Tilkoblet Revit PID {Environment.ProcessId} " +
                    $"viser modellsti '{document.PathName}' og view '{activeView}'; runneren ble ikke kjørt.");
            }
            
            if (args.Action == "ApplyBatch" && args.PreviewOnly)
                return Result.Text.Failed("Sett PreviewOnly=false uttrykkelig for samlet utføring.");
            
            var runner = new CW.Assistant.Generated.DrofusRouteQueueRunner();
            result = fillRoomsInActiveView
                ? runner.FillRoomInformationInActiveView(context.UIApplication, document, cancellationToken, args.PreviewOnly)
                : fillRooms
                ? runner.FillRoomInformation(context.UIApplication, document, cancellationToken, args.PreviewOnly)
                : syncSequences
                ? runner.SyncSequencesFromMarks(context.UIApplication, document, cancellationToken, args.PreviewOnly)
                : refreshFasitColors
                ? runner.RefreshFasitColors(context.UIApplication, document, cancellationToken, roomIssueElementIds)
                : runner.Execute(context.UIApplication, document, args.Action, cancellationToken,
                    (int)args.TargetRepresentativeElementId, args.RouteIds, args.PreviewOnly);
            
            return result.StartsWith("Rule12Runner:", StringComparison.Ordinal)
                ? Result.Text.Succeeded(result)
                : Result.Text.Failed(result);
        }
        catch (Exception exception)
        {
            return Result.Text.Failed("Rule12Runner feilet: " + exception);
        }
    }
}