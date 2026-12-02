# Rule14Runner v0.0.12

Separat, lesende C#-kontroll for Revit 2026. Den lager en tidsstemplet Excel-liste over elementer med manglende eller ugyldig `Romnavn` eller `dRofus_RoomfunctionNo`. Regel 14 inngår ikke i standard BIM-sekvens og gjør ingen modellendringer.

## Bygg og kjøring

Før Regel 14-utvidelsen eller andre Revit-verktøy kjøres, utfør Revit-preflight via MCP. List Revit-instansene og bekreft at én responsiv Revit 2026-instans er tilkoblet, og at aktiv modell har nøyaktig navn `U_F_BAS_FBU_RIE_XXX` og full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`. Hvis riktig, entydig instans kjører, men ikke er tilkoblet, koble til den etter den globale Revit-instansregelen og les aktivt dokument på nytt. Hvis tilkobling feiler, ingen instans matcher, flere instanser matcher, eller aktiv modell ikke stemmer, stopp uten å bygge eller starte Regel 14. Ved et midlertidig tomt instanssvar gjentas den lesende kontrollen etter den globale preflight-regelen; hvis den fortsatt feiler, stopp. Ikke bytt modell eller fall tilbake til en annen kjørevei.

Bygg fra prosjektroten:

```powershell
dotnet build Rule14Runner/Rule14Runner.csproj
```

Kjør den vedlikeholdte C#-runneren som Assistant/Revit-utvidelse med `assistant-extensions-run-project`. Prosjektet bygger inn regelkoden og `Rule14RunnerCommand`; ikke kopier, minifiser eller send C#-kilden manuelt til inline Revit-hosten.

Bruk prosjektfilen `Rule14Runner/Rule14Runner.csproj` og oppgi `WorkspaceRoot` eksplisitt:

```json
{"WorkspaceRoot":"D:\\Revit\\Python\\Revit_BIM_Agent"}
```

Utvidelsen henter aktivt dokument fra Revit-konteksten og avviser andre modeller enn eksakt STA FBU-modellnavn og full sti. Aktivt view avgrenser ikke skanningen. Kjøringen bruker samme vedlikeholdte implementasjonsfiler som prosjektet bygger.

Rapporten skrives til `logs/reports/Mangler_rominformasjon <tid>.xlsx`. Før en ny rapport opprettes, slettes den nyeste tidligere rapporten med dette eksakte tidsstempelmønsteret. Eldre rapporter og andre filer i mappen bevares. Ved en midlertidig I/O-feil under rapportskriving prøver C#-runneren opptil tre ganger, skriver først til en midlertidig fil og publiserer den først når skrivingen lykkes. Ved vedvarende feil stopper kjøringen tydelig uten å etterlate en delvis rapport.

En prosjektbygg- eller utvidelsesfeil før `Rule14RunnerCommand.Run` starter betyr at regelen ikke kjørte; rett prosjektfeilen før et nytt forsøk. Ved feil etter at kommandoen startet, kontroller rapportmappen før retry fordi rapportbehandling kan allerede ha startet. Ikke fall tilbake til inline C#-kilde eller separat Python-kjøring.

## Utvalg og avvik

For hvert av romfeltene `Romnavn` og `dRofus_RoomfunctionNo` godtas flere instansparametere med samme navn når minst én tekstverdi er gyldig etter feltets gjeldende rom-/plassholderregel. Duplikatnavn eller ulike utfylte verdier gir ikke avvik i seg selv. Hvis ingen verdi er gyldig, rapporteres årsakene; manglende parametere flagges fortsatt. Feltene vurderes hver for seg, og rapporten viser fortsatt alle eksisterende verdier atskilt med ` | `. Ingen parameter slettes eller endres.

Begge rapportfanene har `PGF_RIE_Kommentar` i egen kolonne rett etter `FOB_Merkestreng`. Verdien leses fra instansparameteren uten typeparameter-fallback. Manglende eller duplisert parameter gir tom rapportcelle etter samme regel som øvrige identifikasjonsfelt. Kommentaren er kun rapportkontekst og påvirker ikke romkontroll eller utvalg.

Se [Regel 14-beskrivelsen](../rie-bim-agent/rules/regel14-rominformasjon.md) for fullstendige kriterier. Kort sagt vurderes Regel 3s elektrofaglige kategorier, eksakt `FOB_Entreprise=K5B` og entydige, skrivbare blanke entrepriseverdier. IFC-ekskluderte elementer og senterlinjer utelates. Regel 14 leser ikke lenkemodeller eller Space-geometri.

Regel 14 forblir en lesende rapport og endrer ikke visningsgrafikk. For å vise rapportens K5B-kabelbroer med romavvik rødt i et støttet aktivt view, kjør `RefreshFasitColors` i [Rule12Runner](../Rule12Runner/README.md). Oppgi eventuelt rapportens ElementId-er i `RoomIssueElementIds` for å avgrense romvarsler til hovedfanens kabelbroer; fasitmerkevarsler følger fortsatt vanlig omfang. Handlingen endrer ikke parametere, kø eller synlighet.

Romutfylling er en separat muterende Rule12Runner-handling. `FillRoomInformationInActiveView` begrenser målelementene til relevante K5B-kabelbroer og fittings som er synlige i aktivt støttet view; verifiserte kilder kan fortsatt ligge utenfor viewet. `FillRoomInformation` beholder helmodellomfanget, også skjulte elementer.

Elementer med opprettelsesfase nøyaktig `PERMANENT` utelates helt, som i Regel 3. Det samme gjelder `OST_Conduit` og `OST_ConduitFitting` når alle positive millimeterdimensjoner i den entydige tekst-instansparameteren `Size` er strengt under 50 mm. Dette gjelder rette trekkerør, bend og andre trekkerørsfittings, uavhengig av om romfeltene er blanke, `--` eller utfylte. Filtrene brukes før romparametere leses; elementene vises verken i hovedfanen eller i `Unntak`. Flere dimensjoner kan skilles med `x`, `×` eller `/`, og alle må være under grensen; 25 × 50 mm utelates ikke. Ukjent, manglende eller ugyldig størrelse gir ikke dette unntaket. Ingen typeparameter-/typenavnfallback brukes.

Unntaksreglene leses fra `config/Mangler_rominformasjon.xlsx`, arket `Unntak`. Manglende arbeidsbok, manglende ark eller ugyldige regler stopper rapporten tydelig før elementkontrollen. Kildearbeidsboken overskrives ikke. Hovedfanen viser avvik; fanen `Unntak` viser ellers avvikende elementer som matcher en godkjent familie-/typenavnprefiksregel.

For K5B `OST_Conduit` og `OST_ConduitFitting` med entydig gyldig instansparameter `Size` på minst 50 mm kreves gyldig romtekst i begge parameterne; blanke verdier og `--` flagges. En fitting med flere dimensjoner omfattes når minst én er 50 mm eller større. Under 50 mm utelates både rør og fittings helt fra romkontrollen. Ukjent størrelse gir ikke størrelsesunntaket. Ingen romverdier fylles, tømmes eller korrigeres av Regel 14. [Rule15Runner](../Rule15Runner/README.md) arver merke og romdata fra strekkets entydige occurrence-fasit; for fittings fra 50 mm overskrives også motstridende romdata.

Arbeidsbokens unntaksark inkluderer `Alle familier som begynner med 3D Detaljpil RIE`. Dette er et skiftleifritt familienavnprefiks, uavhengig av typenavn. Matchende elementer med romavvik vises i rapportens `Unntak`-fane i stedet for hovedfanen; det eksisterende typenavnunntaket for nummererte detaljpiler beholdes.

## Validering

Modellfrie tester finnes i `Rule14Runner/Tests`. De validerer parameterverdier, unntaksregler og rapportformat, ikke Revit-modellresultater. Valider XLSX-filen og teståpne den skrivebeskyttet i Excel etter [rapporteringsreglene](../rie-bim-agent/core/reporting.md).
