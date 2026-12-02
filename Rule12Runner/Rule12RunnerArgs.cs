namespace Rule12Runner;

public class Rule12RunnerArgs
{
    [TextField(Label = "Handling", ToolTip = "RegisterSelection, RegisterAndColor, RegisterSelectionFromFasit, AppendSelection, SyncAppliedMarksFromFasit, SyncFasitOccurrenceAndMark, SyncSequencesFromMarks, FillRoomInformation, FillRoomInformationInActiveView, TransferOccurrence, TransferOccurrenceSelection, DetachMember, ReapplyBlockedRoutes, UndoRoutes, RefreshFasitColors, ReconcileMarkView, PreviewBatch eller ApplyBatch.")]
    [Required]
    public string Action { get; set; } = "RegisterSelection";

    [TextField(Label = "3D-view", ToolTip = "KS Kablebro dRofus: ett synlig segment per dokumentert strekk.")]
    [Required(ErrorMessage = "Viewnavn er påkrevd.")]
    [StringLength(100, MinimumLength = 1, ErrorMessage = "Viewnavnet må være mellom 1 og 100 tegn.")]
    public string ViewName { get; set; } = "KS Kablebro dRofus";

    [BooleanField(Label = "Bare forhåndsvisning")]
    public bool PreviewOnly { get; set; } = true;

    [TextField(Label = "Mål-Element-ID", ToolTip = "Valgfri: Element-ID for TransferOccurrence, AppendSelection, DetachMember.")]
    public long TargetRepresentativeElementId { get; set; } = 0;

    [TextField(Label = "Rutenavn", ToolTip = "Valgfri: Rute-ID-er skilt med komma for DetachMember, ReapplyBlockedRoutes, UndoRoutes.")]
    public string RouteIds { get; set; } = "";

    [TextField(Label = "Rom-avvik Element-ID-er", ToolTip = "Valgfri: Bare RefreshFasitColors - ElementId-er skilt med komma for rom-avvik-markering.")]
    public string RoomIssueElementIds { get; set; } = "";

    [TextField(Label = "Mål-UniqueId-er", ToolTip = "Valgfri: UniqueId-er skilt med komma, semikolon eller linjeskift.")]
    public string TargetUniqueIds { get; set; } = "";
}