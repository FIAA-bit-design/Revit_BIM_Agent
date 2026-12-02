# Regel 12 Portering: STA → BAS

## Oversikt
- **Kilde**: D:\Revit\Python\Revit_BIM_Agent_FBU\CSharpRules\DrofusRouteQueueRunner.cs (4205 linjer, 48 metoder)
- **Mål**: D:\Revit\Python\Revit_BIM_Agent\CSharpRules\DrofusRouteQueueRunner.cs (306 linjer, 15 metoder)
- **Status**: Fase 1 starter
- **Strategi**: Tilpasse/forenkle for BAS-bruk (ikke nøyaktig kopi)

---

## ✅ FASE 0: GRUNNLAG (FERDIG)
- [x] RegisterSelection - eksisterer
- [x] RegisterAndColor - implementert
- [x] PreviewBatch - eksisterer
- [x] ApplyBatch - eksisterer

---

## 🔄 FASE 1: REGISTRERING (IGANG)

### 1.1 RegisterSelectionFromFasit
**Hva gjør den?**
- Registrer fra en fasit-liste (en kilde med occurrence-ID)
- Validerer at kilde finnes i fasit
- Validerer at hele kildegruppen + blokkerte singletoner dekkes
- Skriver merkestreng fra fasit til alle medlemmer
- Venter på ApplyBatch for skjuling

**STA linje-område**: 1880-1962

**BAS-tilpasninger**:
- Forenklet logikk (STA har kompleks overlap-validering)
- Bruk DrofusConfirmedRoutes.xlsx som fasit
- Enkle regler: samme dimensjon, samme leveransepakke

**Input**:
- Markering i aktivt view (kilde + målsegmenter)
- Kilde må ha occurrence-ID > 0
- Alle segmenter må være i K5B

**Output**:
- Gruppe lagret i DrofusRouteQueueFBU_BAS.json
- Excel-rapport oppdatert
- Merkestreng fra fasit satt på alle medlemmer

---

### 1.2 AppendSelection
**Hva gjør den?**
- Legg til nye segmenter til eksisterende Applied-gruppe
- Valider at gruppen er ferdig (Applied status)
- Velg representant på nytt fra hele samlingen
- Status tilbakestilles til "Pending" for ny skjuling

**STA linje-område**: 2504-2560

**BAS-tilpasninger**:
- Forenklet validering
- Enkelt representant-valg
- Kun for Applied-grupper

**Input**:
- TargetRepresentativeElementId (eksisterende representant)
- Markering med representant + nye segmenter

**Output**:
- Gruppe oppdatert med nye medlemmer
- Status = "Pending"
- Representant evt. endret

---

## 📋 FASE 2: SYNKRONISERING (PLANLAGT)

### 2.1 SyncAppliedMarksFromFasit
- Synk merkestreng fra fasit til alle Applied-grupper
- Bare grupper med confirmed occurrence-ID

### 2.2 SyncFasitOccurrenceAndMark
- Synk både occurrence-ID og merkestreng fra fasit
- Validerer at alle medlemmer finnes i fasit

### 2.3 SyncSequencesFromMarks
- Fyll sekvensparameter fra merkestreng
- Parsing-logikk for sekvens-ekstraksjon

---

## 🏢 FASE 3: ROMINFO (PLANLAGT)

### 3.1 FillRoomInformation
- Fyll rominfo hele modellen
- Bruk dRofus-data eller manual oppslag

### 3.2 FillRoomInformationInActiveView
- Samme, men bare aktivt view

---

## ✏️ FASE 4: REDIGERING (PLANLAGT)

### 4.1 TransferOccurrence
### 4.2 TransferOccurrenceSelection
### 4.3 DetachMember
### 4.4 ReapplyBlockedRoutes
### 4.5 UndoRoutes

---

## 🔧 FASE 5: SPESIELL (PLANLAGT)

### 5.1 RefreshFasitColors
- Debug-funksjon for å oppdatere farger i fasit-view

### 5.2 ReconcileMarkView
- Validering av merkestreng-konsistens

---

## 📝 KRITISKE ENDRINGER I Rule12RunnerCommand.cs

### Før (nåværende):
```csharp
if (args.Action is not ("RegisterSelection" or "RegisterAndColor" or "PreviewBatch" or "ApplyBatch"))
    throw new ArgumentException("Velg RegisterSelection, RegisterAndColor, PreviewBatch eller ApplyBatch.");
```

### Etter (Fase 1 ferdig):
```csharp
if (args.Action is not (
    "RegisterSelection" or "RegisterAndColor" or "RegisterSelectionFromFasit" or "AppendSelection" or
    "SyncAppliedMarksFromFasit" or "SyncFasitOccurrenceAndMark" or "SyncSequencesFromMarks" or
    "FillRoomInformation" or "FillRoomInformationInActiveView" or
    "TransferOccurrence" or "TransferOccurrenceSelection" or "DetachMember" or "ReapplyBlockedRoutes" or "UndoRoutes" or
    "RefreshFasitColors" or "ReconcileMarkView" or
    "PreviewBatch" or "ApplyBatch"))
    throw new ArgumentException("...");
```

---

## 🔀 BAS vs STA KRITISKE FORSKJELLER

| Aspekt | STA | BAS | Notat |
|--------|-----|-----|-------|
| Views | 2 (dRofus + Alle K5B) | 1 (KS Kablebro dRofus) | BAS: enklere, trenger ikke utvalgs-view |
| Fittings | Støttes | Ikke prioritert fase 1 | Legg til senere hvis trengs |
| Fasit | Excel + TSV | Excel + TSV | Samme format |
| Fasitlookup | Kompleks (occurrence-ID) | Enkel (dimensjon) | BAS: dimensjon-matching |
| Merkestreng | Snapshots + historikk | Enkel snapshot | BAS: mindre kompleks |
| Leveransepakke | Valgfritt | Obligatorisk | BAS: K5B alltid |

---

## 📌 IMPLEMENTASJONS-REKKEFØLGE

1. **Register-metode utvidelse**: Håndter "RegisterSelectionFromFasit" og "AppendSelection" i Execute()
2. **RegisterSelectionFromFasit-metode**: Implementer med forenklet BAS-logikk
3. **AppendSelection-metode**: Implementer med forenklet BAS-logikk
4. **Rule12RunnerCommand.cs**: Legger til nye actions til validering
5. **Build og test**: Verifiser at alt kompilerer
6. **Neste fase**: Synkroniserings-actions

---

## 🔗 RELATERTE FILER

- `DrofusRouteQueueStore.cs` - Hjelpe-funksjoner (må evt. tilpasse)
- `DrofusRouteQueueReport.cs` - Rapportgenerering
- `Rule12RunnerArgs.cs` - Command-line argumenter (må evt. tilpasse)
- `Rule12RunnerCommand.cs` - Gateway (må oppdatere)
- `config/BAS_FBU_DrofusConfirmedRoutes.xlsx` - Fasit-register
- `config/DrofusRouteQueueFBU_BAS.json` - Køkonfigurasjon

---

## 🎯 Neste steg

> **VENTER PÅ**: Godkjenning for å starte implementasjon av Fase 1 actions
>
> Når godkjent, vil jeg:
> 1. Implementere RegisterSelectionFromFasit i BAS DrofusRouteQueueRunner.cs
> 2. Implementere AppendSelection i BAS DrofusRouteQueueRunner.cs
> 3. Oppdatere Rule12RunnerCommand.cs med nye actions
> 4. Bygge og verifisere 0 feil

Trykk "Start Fase 1" for å fortsette!
