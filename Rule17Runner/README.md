# Rule17Runner

Separat C#-runner for Revit 2026. Regel 17 har tre uavhengige handlinger: romutfylling på K5B-trekkerørsfittings, nullstilling av occurrence-ID på K5B-trekkerør og registrering av K5B-trekkerørsstrekk. De inngår ikke i standard BIM-sekvens.

Se [den kanoniske Regel 17-beskrivelsen](../rie-bim-agent/rules/regel17-rominformasjon-trekkerorsfittings.md) for handlingenes modellomfang, datakilder, parameterregler og rollback.

## Bygg og kjøring

Før Revit-kjøring skal Revit-instans og aktivt dokument bekreftes etter den globale Revit-preflighten. Runneren avviser alle andre modeller enn BAS FBU med full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`.

Bygg fra prosjektroten:

```powershell
dotnet build Rule17Runner\Rule17Runner.csproj
dotnet run --project Rule17Runner.Tests\Rule17Runner.Tests.csproj
```

Kjør som Assistant/Revit-utvidelse med `assistant-extensions-run-project` på `Rule17Runner\Rule17Runner.csproj`. Oppgi arbeidsområderoten:

```json
{"Action":"FillMissingRoomInformation","WorkspaceRoot":"D:\\Revit\\Python\\Revit_BIM_Agent","PreviewOnly":true}
```

`Action` velger én av handlingene:

| Action | Omfang |
| --- | --- |
| `FillMissingRoomInformation` (standard) | Romutfylling av K5B-trekkerørsfittings i hele modellen. |
| `ResetUnlistedOccurrenceIds` | Fasitbasert nullstilling av occurrence-ID på K5B-trekkerør synlig i aktivt view `KS Trekkerør alle K5B`. |
| `RegisterConduitRun` | Registrering og fargevarsling for ett markert K5B-trekkerørsstrekk i aktivt view `KS Trekkerør alle K5B`. |

`PreviewOnly` er `true` som standard; sett den til `false` bare når den valgte handlingen uttrykkelig er bestilt utført. Forekomst-ID- og strekkregistreringshandlingene avviser feil aktivt view og Temporary Hide/Isolate.

Occurrence-ID-handlingen bruker `Modelnavn`, `ID` og `FOB_Merkestreng (Forekomst)` fra samme rad i arket `Ark` i `config\BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx`, filtrert på eksakt modellnavn `U_F_BAS_FBU_RIE_XXX`. For K5B `OST_Conduit` bevares ID-en bare når både ID og merkestreng er et eksakt fasitpar; sammenligningen endrer ikke whitespace eller store/små bokstaver. Andre ikke-null ID-er settes til `0`. Fasit-ID-er må være positive heltall, og motstridende merkestrenger for én ID blokkerer kjøringen. Manglende/dupliserte eller feiltypede occurrence-parametere blokkeres, og andre entrepriser endres ikke.

Strekkregistrering krever at `KS Trekkerør alle K5B` er aktivt og at brukerens markering utgjør ett strekk. Behandle bare synlige `OST_Conduit`-elementer med `FOB_Entreprise=K5B` og instansparameteren `Size` på minst 50 mm. Velg én markert positiv occurrence-ID som representant; både ID og `FOB_Merkestreng` må samsvare med samme fasitrad i arbeidsboken nevnt ovenfor. Andre positive occurrence-ID-er i markeringen må bekrefte samme fasitmerkestreng. Verdier for `FOB_Merkestreng`, `Romnavn` og `dRofus_RoomfunctionNo` fylles bare når de mangler; konflikter stopper registreringen. For å utvide et registrert strekk må den eksisterende representanten være markert som anker. Ingen occurrence-ID, sekvensnummer, geometri eller forbindelse endres, og modellen lagres/synkroniseres ikke automatisk.

Rødt avviksvarsel gjelder synlige K5B-trekkerør på minst 50 mm i det aktive viewet når merkestrengen ikke finnes i fasitlisten eller rominformasjon mangler/er ugyldig. Fargekontrollen følger Rule12s merkestrengbaserte bekreftelse; manglende occurrence-ID alene gir ikke rødt varsel. Regel 17 lagrer forrige projeksjonslinjefarge og gjenoppretter den når et avvik er borte. En allerede rød linje eller en linje som ikke lenger matcher Regel 17s varselsignatur overskrives ikke ved opprydding.

Medlemskap lagres i det autoritative `config\Rule17ConduitRoutes.json`; før en eksisterende fil erstattes lages en tidsstemplet backup i `config\backup`. `config\Rule17ConduitRoutes.xlsx` er den samlede, genererte visningen av registeret. Strekkrapport og skriveplan er tidsstemplet under `logs\reports`, og `logs\history\Rule17_ConduitRunRegistration.log` er append-only UTF-8. Forhåndsvisning lager rapport/skriveplan, men oppdaterer ikke registeret eller modellen.

Romrapporten skrives til `logs\reports\Regel 17 rominfo trekkerørsfittings <tid>.xlsx`; occurrence-ID-rapporten til `logs\reports\Regel 17 aktivt view forekomst-ID <tid>.xlsx`. Begge handlingene oppretter en TSV-skriveplan før mulig transaksjon. Append-only UTF-8-historikk skrives separat til `logs\history\Rule17_RoomInformationFromConduit.log` og `logs\history\Rule17_DrofusOccurrenceIdReset.log`. Tidligere rapporter og logginnhold overskrives ikke.

Modellfrie, fokuserte policytester ligger i `Rule17Runner.Tests`.
