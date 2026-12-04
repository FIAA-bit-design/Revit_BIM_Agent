# Rule17Runner

Separat C#-runner for Revit 2026. Regel 17 har uavhengige handlinger for romutfylling på K5B-trekkerørsfittings, nullstilling av occurrence-ID på K5B-trekkerør, registrering og synkronisering av K5B-trekkerørsstrekk, og fargelegging av aktivt view. De inngår ikke i standard BIM-sekvens.

Se [den kanoniske Regel 17-beskrivelsen](../rie-bim-agent/rules/regel17-rominformasjon-trekkerorsfittings.md) for handlingenes modellomfang, datakilder, parameterregler og rollback.

## Bygg og kjøring

Før ethvert Revit-host-kall, også lesende prober og runner-kjøringer, bruk Scriptbox sin lesende `integrations.listInstances({ integration: "Revit" })` for å finne kjørende Revit-modeller. Velg bare en entydig instans med modellnavnet `U_F_BAS_FBU_RIE_XXX` og full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`. Hvis riktig instans ikke er tilkoblet, bruk Scriptbox `integrations.connect({ instanceId })` med instans-ID-en fra listen.

Etter tilkobling skal aktivt Revit-dokument leses på nytt og tittel, full sti og view kontrolleres før kjøring. Hvis modellen ikke er åpen, ingen eller flere instanser matcher, eller Scriptbox-kontrollen feiler, stopp og rapporter kandidatene; ikke bruk en annen tilkoblet modell som reserve og ikke åpne en modell automatisk. Runneren avviser også alle andre modeller enn BAS FBU med full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`.

### Sammenligning av fasitmerkestrenger

Ved kontroll av om fasitmerkestrenger finnes i modellen skal omfanget være bare synlige K5B-rør og fittings i det aktive viewet `KS Trekkerør alle K5B`, ikke hele modellen. Bruk `OST_Conduit` og `OST_ConduitFitting` med nøyaktig én String-instansparameter `FOB_Entreprise=K5B`. Fasitmerkestrengen leses fra kolonnen `FOB_Merkestreng (Forekomst)` på arket `Ark`, filtrert på eksakt modellnavn `U_F_BAS_FBU_RIE_XXX`; utelat rader der `dRofus <-> Omega: Kode` er `F6`. Sammenlign tekstverdiene eksakt. Ikke bruk elementer utenfor aktivt view som bevis på at en fasitmerkestreng finnes i viewet.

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
| `RegisterAndColor` | Registrering og fargevarsling for ett markert K5B-trekkerørsstrekk (rør og fittings) i aktivt view `KS Trekkerør alle K5B`. |
| `ColorActiveView` | Legger bare på avviksfarger (rødt/grått) for synlige K5B-rør og fittings i aktivt view, uten markering og uten parameterendring. Brukes bl.a. når fargene er tapt etter en Revit-krasj. |
| `SyncRegisteredRoutes` | Avstemmer synlige, registrerte K5B-medlemmer mot autoritative registerverdier for merkestreng og rominformasjon, og beregner fargene for hele aktivt view på nytt. Endrer ikke occurrence-ID, fysisk merke, connectorer eller gruppemedlemskap. |

`PreviewOnly` er `true` som standard; sett den til `false` bare når den valgte handlingen uttrykkelig er bestilt utført. Forekomst-ID- og strekkregistreringshandlingene avviser feil aktivt view og Temporary Hide/Isolate.

Occurrence-ID-handlingen bruker `Modelnavn`, `ID` og `FOB_Merkestreng (Forekomst)` fra samme rad i arket `Ark` i `config\BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx`, filtrert på eksakt modellnavn `U_F_BAS_FBU_RIE_XXX`. For K5B `OST_Conduit` bevares ID-en bare når både ID og merkestreng er et eksakt fasitpar; sammenligningen endrer ikke whitespace eller store/små bokstaver. Andre ikke-null ID-er settes til `0`. Fasit-ID-er må være positive heltall, og motstridende merkestrenger for én ID blokkerer kjøringen. Manglende/dupliserte eller feiltypede occurrence-parametere blokkeres, og andre entrepriser endres ikke.

Strekkregistrering krever at `KS Trekkerør alle K5B` er aktivt og at brukerens markering utgjør ett strekk. Behandle bare synlige `OST_Conduit`-elementer med `FOB_Entreprise=K5B` og instansparameteren `Size` på minst 50 mm. Velg én markert positiv occurrence-ID som representant; både ID og `FOB_Merkestreng` må samsvare med samme fasitrad i arbeidsboken nevnt ovenfor. Andre positive occurrence-ID-er i markeringen må bekrefte samme fasitmerkestreng. Verdier for `FOB_Merkestreng`, `Romnavn` og `dRofus_RoomfunctionNo` fylles bare når de mangler; konflikter stopper registreringen. For å utvide et registrert strekk må den eksisterende representanten være markert som anker. Ingen occurrence-ID, sekvensnummer, geometri eller forbindelse endres, og modellen lagres/synkroniseres ikke automatisk.

Markeringen kan også inneholde `OST_ConduitFitting` (K5B). Representanten må være et rør (`OST_Conduit`) med fasitbekreftet positiv occurrence-ID. Representantens merkestreng og rominformasjon overskriver medlemmenes verdier, også tomme og avvikende.

Rødt avviksvarsel (projeksjonslinje og solid flatefyll, RGB 255,0,0) gjelder synlige K5B-rør og fittings på minst 50 mm i det aktive viewet når merkestrengen ikke finnes i fasitlisten eller rominformasjon mangler/er ugyldig. Et markert medlem uten avvik, og et element som tidligere var rødt og nå er OK, settes til grått (RGB 128,128,128, linje og solid fyll). Fargekontrollen følger Rule12s merkestrengbaserte bekreftelse; manglende occurrence-ID alene gir ikke rødt varsel. Regel 17 lagrer forrige linje- og flatefyllsoverstyring i registeret (`ColorOverrides`) og gjenoppretter den når det ikke lenger er behov for varselet. En linje som ikke matcher Regel 17s varselsignatur (rød/grå) overskrives ikke ved opprydding.

`RegisterAndColor` skriver også instansparameteren `FOB_FysiskMerke` (String) lik `FOB_Merkestreng` på alle markerte medlemmer, og etterkontrollerer den. Handlingen `SyncPhysicalMark` setter `FOB_FysiskMerke` lik `FOB_Merkestreng` for synlige K5B-rør og fittings (Size ≥ 50 mm) i aktivt view når merkestrengen finnes i fasiten; blokkerer ved manglende, duplisert, feiltypet eller skrivebeskyttet parameter, skriver i batcher på 25 under én transaksjonsgruppe, etterkontrollerer fingeravtrykk og element-ID-utvalg, og logger til `logs\history\Rule17_ConduitRunRegistration.log`. Standard er forhåndsvisning.

`ColorActiveView` bruker samme fargeplan uten markering. Handlingen endrer bare view-overstyringer og registerets farge-/aktiv-view-snapshots, kontrollerer element-fingeravtrykk og element-ID-utvalg etter commit, oppdaterer `config\Rule17ConduitRoutes.xlsx` med fanene `Godkjente strekk`, `Medlemmer`, `Avstemming` og `Sammendrag`, og skriver til `logs\history\Rule17_ConduitRunRegistration.log`. Snapshot-mismatch på et eksisterende medlem stopper ikke lenger kjøringen: medlemskapet bevares, aktuelle viewverdier lagres separat, og alle uavklarte/røde medlemmer vises i `Avstemming`. Bare strekk der alle medlemmer er synlige og oppfyller rute-/fasit- og romkrav kommer med i `Godkjente strekk`. `RegisterAndColor` gjør samme avstemming etter vellykket registrering.

`SyncRegisteredRoutes` bruker eksisterende registermedlemskap som målgrunnlag, ikke den aktive markeringen. For synlige registrerte medlemmer settes `FOB_Merkestreng`, `Romnavn` og `dRofus_RoomfunctionNo` fra rute-/medlemssnapshotet når verdiene avviker; uregistrerte elementer endres ikke. Den leser fysiske connectorforbindelser begge veier og rapporterer forbindelsene, men oppretter eller endrer ingen connectorer. Fargeplanen beregnes deretter for alle synlige K5B-rør/fittings på minst 50 mm. Occurrence-ID, `FOB_FysiskMerke`, geometri og rutegrupper endres ikke. Medlemmer som ikke er synlige, har ugyldige register-/parameterdata, er låst eller eies av en annen bruker, rapporteres som hoppet over; utførte parameter- og fargeendringer omfattes av én transaksjonsgruppe og etterkontrolleres. |

Fasitkolonnen `dRofus <-> Omega: Kode` (kolonne F; ikke `Status: Kode` i kolonne E) må finnes nøyaktig én gang. Rader med verdien `F6` utelates fra fasitparene; F6-rør med positiv occurrence-ID regnes dermed som ikke i fasit og nullstilles av `ResetUnlistedOccurrenceIds`.

Uventede følgeendringer under kjøring stopper og rulles tilbake, men kjente, godkjente følgeendringer (Project Browser/System Browser-visninger, senterlinjer og kategorilause Project Info-lagringselementer) aksepteres.

Medlemskap lagres i det autoritative `config\Rule17ConduitRoutes.json`; før en eksisterende fil erstattes lages en tidsstemplet backup i `config\backup`. `config\Rule17ConduitRoutes.xlsx` er den samlede, genererte visningen av registeret. Strekkrapport og skriveplan er tidsstemplet under `logs\reports`, og `logs\history\Rule17_ConduitRunRegistration.log` er append-only UTF-8. Forhåndsvisning lager rapport/skriveplan, men oppdaterer ikke registeret eller modellen.

Romrapporten skrives til `logs\reports\Regel 17 rominfo trekkerørsfittings <tid>.xlsx`; occurrence-ID-rapporten til `logs\reports\Regel 17 aktivt view forekomst-ID <tid>.xlsx`. Begge handlingene oppretter en TSV-skriveplan før mulig transaksjon. Append-only UTF-8-historikk skrives separat til `logs\history\Rule17_RoomInformationFromConduit.log` og `logs\history\Rule17_DrofusOccurrenceIdReset.log`. Tidligere rapporter og logginnhold overskrives ikke.

Modellfrie, fokuserte policytester ligger i `Rule17Runner.Tests`.
