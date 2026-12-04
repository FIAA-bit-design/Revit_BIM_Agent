using System.ComponentModel.DataAnnotations;
using CW.Assistant.Extensions.Contracts.Fields;

namespace Rule17Runner;

public class Rule17RunnerArgs
{
    [TextField(Label = "Handling", ToolTip = "Velg romutfylling, fasitbasert registrering eller avstemming av K5B-trekkerørsstrekk, fargelegging, eller nullstilling av forekomst-ID.")]
    [RegularExpression("^(FillMissingRoomInformation|ResetUnlistedOccurrenceIds|RegisterAndColor|ColorActiveView|SyncRegisteredRoutes|SyncPhysicalMark)$")]
    public string Action { get; set; } = "FillMissingRoomInformation";

    [BooleanField(Label = "Bare forhåndsvisning", ToolTip = "La stå på for skriveplan; sett av bare når den valgte Regel 17-handlingen skal endre modellen.")]
    public bool PreviewOnly { get; set; } = true;

    [TextField(Label = "Arbeidsområderot", ToolTip = "Absolutt prosjektrot for logs/reports og logs/history.")]
    [StringLength(1024)]
    public string WorkspaceRoot { get; set; } = "";
}
