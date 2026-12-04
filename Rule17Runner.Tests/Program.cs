using CW.Assistant.Generated;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

Check(Rule14RoomValueValidator.HasSizeAtLeast50Mm("Ø=50 mm"),
    "Nøyaktig 50 mm omfattes av Regel 17-grensen.");
Check(!Rule14RoomValueValidator.HasSizeAtLeast50Mm("Ø=49,9 mm"),
    "Størrelser under 50 mm er utenfor Regel 17.");
Check(Rule14RoomValueValidator.HasSizeAtLeast50Mm("Ø=50,1 mm"),
    "Størrelser over 50 mm godtas med desimalkomma.");
Check(Rule14RoomValueValidator.HasSizeAtLeast50Mm("Ø=25 mm x Ø=50 mm"),
    "Fitting med minst én dimensjon på 50 mm eller større omfattes.");
Check(!Rule14RoomValueValidator.HasSizeAtLeast50Mm("Ø=25 mm x Ø=49 mm"),
    "Fitting uten dimensjon på minst 50 mm er utenfor Regel 17.");
Check(!Rule14RoomValueValidator.HasSizeAtLeast50Mm("50 mm / 25 in"),
    "Blandede eller uavklarte enheter autoriserer ikke størrelsesfilteret.");
Check(Rule17RoomFillPolicy.IsMissingRoomText(null)
    && Rule17RoomFillPolicy.IsMissingRoomText("  ")
    && Rule17RoomFillPolicy.IsMissingRoomText(" -- "),
    "Blank tekst og -- regnes som manglende romtekst.");
Check(!Rule17RoomFillPolicy.IsMissingRoomText("Room 12"),
    "Utfylt romtekst bevares.");
var preserved = Rule17RoomFillPolicy.FillMissingValues("Existing", "--", "Source", "02");
Check(preserved.RoomName == "Existing" && preserved.RoomNumber == "02",
    "Eksisterende romnavn bevares mens bare manglende romnummer fylles.");

var sources = new[]
{
    (Id: 3L, RoomName: "A", RoomNumber: "01"),
    (Id: 2L, RoomName: "A", RoomNumber: "01"),
    (Id: 1L, RoomName: "B", RoomNumber: "02")
};
var connected = Rule17RoomFillPolicy.SelectConnected(sources, source => source.Id, new[] { 2L, 3L });
Check(connected.Length == 2 && connected.Select(source => source.Id).SequenceEqual(new[] { 2L, 3L }),
    "Bare fysisk tilkoblede kilder inngår, sortert deterministisk på ElementId.");
Check(Rule17RoomFillPolicy.SelectConnected(sources, source => source.Id, Array.Empty<long>()).Length == 0,
    "Uten en tilkoblet rettkilde finnes det ingen kilde å bruke.");
Check(!Rule17RoomFillPolicy.HasConflictingSourceValues(
        connected.Select(source => (source.RoomName, source.RoomNumber))),
    "Tilkoblede kilder med samsvarende romverdier er entydige.");
Check(Rule17RoomFillPolicy.HasConflictingSourceValues(new[]
    {
        (RoomName: "A", RoomNumber: "01"),
        (RoomName: "B", RoomNumber: "01")
    }),
    "Ulike romverdier blant tilkoblede kilder blokkerer kopiering.");
Check(Rule17RoomFillPolicy.HasMissingSourceValues(new[]
    {
        (RoomName: "A", RoomNumber: "01"),
        (RoomName: "--", RoomNumber: "01")
    }),
    "Manglende romverdi på en tilkoblet kilde blokkerer gjetting.");

var confirmedOccurrences = new Dictionary<int, string>
{
    [810431] = "BYG201-460-TRR-091",
    [810432] = "BYG201-460-TRR-092"
};
Check(Rule17OccurrenceResetPolicy.IsConfirmedPair(810431, "BYG201-460-TRR-091", confirmedOccurrences),
    "Eksakt ID og merkestreng fra samme fasitrad bevares.");
Check(!Rule17OccurrenceResetPolicy.IsConfirmedPair(810432, "BYG201-460-TRR-091", confirmedOccurrences)
    && !Rule17OccurrenceResetPolicy.IsConfirmedPair(810431, "BYG201-460-TRR-092", confirmedOccurrences),
    "Riktig ID med feil merkestreng og feil ID med riktig merkestreng nullstilles.");
Check(!Rule17OccurrenceResetPolicy.IsConfirmedPair(810431, "byg201-460-trr-091", confirmedOccurrences)
    && !Rule17OccurrenceResetPolicy.IsConfirmedPair(810431, "BYG201-460-TRR-091 ", confirmedOccurrences),
    "Merkestrengsammenligningen normaliserer ikke case eller whitespace.");
Check(Rule17OccurrenceResetPolicy.ShouldResetToZero(810431, "BYG201-460-TRR-091", true, confirmedOccurrences) == false
    && Rule17OccurrenceResetPolicy.ShouldResetToZero(810432, "BYG201-460-TRR-091", true, confirmedOccurrences)
    && Rule17OccurrenceResetPolicy.ShouldResetToZero(810431, string.Empty, false, confirmedOccurrences),
    "Bare eksakt par bevares; feil ID–merkestreng-par eller uleselig merkestreng nullstilles.");
Check(!Rule17OccurrenceResetPolicy.ShouldResetToZero(810431, "BYG201-460-TRR-091", true, confirmedOccurrences)
    && !Rule17OccurrenceResetPolicy.ShouldResetToZero(0, "UNLISTED", true, confirmedOccurrences)
    && !Rule17OccurrenceResetPolicy.ShouldResetToZero(null, "UNLISTED", true, confirmedOccurrences),
    "Eksakt fasitpar bevares, og null/manglende occurrence-ID trenger ingen endring.");
Check(Rule17ConduitRunPolicy.IsConfirmedOccurrencePair(810431, "BYG201-460-TRR-091", confirmedOccurrences)
    && !Rule17ConduitRunPolicy.IsConfirmedOccurrencePair(810432, "BYG201-460-TRR-091", confirmedOccurrences),
    "Trekkerørsstrekk bruker ID og merkestreng fra samme fasitrad.");
var confirmedMarks = new HashSet<string>(confirmedOccurrences.Values, StringComparer.Ordinal);
Check(Rule17ConduitRunPolicy.IsFasitConfirmedMark("BYG201-460-TRR-091", confirmedMarks)
    && !Rule17ConduitRunPolicy.IsFasitConfirmedMark("byg201-460-trr-091", confirmedMarks)
    && !Rule17ConduitRunPolicy.IsFasitConfirmedMark("--", confirmedMarks),
    "Rødvarsling følger Rule12: bekreftet merkestreng godtas uavhengig av occurrence-ID.");
Check(Rule17ConduitRunPolicy.GetActiveViewRouteStatus(true, true, false) == "Godkjent"
    && Rule17ConduitRunPolicy.GetActiveViewRouteStatus(false, true, false)
        == "Avklaring: merkestreng avviker fra registrert strekk"
    && Rule17ConduitRunPolicy.GetActiveViewRouteStatus(true, true, true)
        == "Ikke godkjent: rominformasjon mangler eller er ugyldig"
    && Rule17ConduitRunPolicy.GetActiveViewRouteStatus(true, false, true)
        == "Ikke godkjent: merkestreng og rominformasjon avviker",
    "Aktiv view-avstemming godkjenner bare samsvarende merkestreng og gyldig fasit/rominformasjon.");
Check(Rule17ConduitRunPolicy.ShouldRestoreColorOverride(true, true)
    && !Rule17ConduitRunPolicy.ShouldRestoreColorOverride(false, true)
    && !Rule17ConduitRunPolicy.ShouldRestoreColorOverride(true, false),
    "Farger gjenopprettes bare når Regel 17 eier og fortsatt kjenner igjen avviks-overstyringen.");
var conduitRunPlan = Rule17ConduitRunPolicy.PlanMember(
    "--", "Teknisk rom", "", "BYG201-460-TRR-091", "Teknisk rom", "01");
Check(conduitRunPlan.Mark == "BYG201-460-TRR-091"
    && conduitRunPlan.RoomName == "Teknisk rom"
    && conduitRunPlan.RoomNumber == "01"
    && conduitRunPlan.WriteMark && !conduitRunPlan.WriteRoomName && conduitRunPlan.WriteRoomNumber,
    "Registrering skriver bare verdier som avviker fra representanten.");
var overwritePlan = Rule17ConduitRunPolicy.PlanMember(
    "BYG201-460-TRR-092", "Annet rom", "02",
    "BYG201-460-TRR-091", "Teknisk rom", "01");
Check(overwritePlan.Mark == "BYG201-460-TRR-091" && overwritePlan.RoomName == "Teknisk rom"
    && overwritePlan.RoomNumber == "01"
    && overwritePlan.WriteMark && overwritePlan.WriteRoomName && overwritePlan.WriteRoomNumber,
    "Fasitrepresentanten overskriver avvikende merkestreng og rominformasjon.");

Console.WriteLine("Rule17Runner: " + checks + " fokuserte kontroller bestått.");
