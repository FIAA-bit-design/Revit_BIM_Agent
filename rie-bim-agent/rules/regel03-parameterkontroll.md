# Regel 3: Parameterkontroll

## Rominformasjon

`Romnavn` og `dRofus_RoomfunctionNo` fylles eller kontrolleres ikke av Regel 3. De er fortsatt utelatt fra Regel 3s generiske autofylling og parameterkompletthet. Den separate, lesende [Regel 14](regel14-rominformasjon.md) lager listen over elementer med manglende eller ugyldig rominformasjon; den skriver ikke romverdier og slår ikke opp Space.

## Øvrige parameterkrav

For instansparameteren `PGF_RIE_Elkraftsystemer` fyller Regel 3 tom verdi med `--` etter den generelle parameterregelen. I en semicolon-separated list, only entries ending in `:<number>` from 190 through 199 inclusive are removed; all other mark strings are preserved. For example, `FBU0-423-TAV-002:198 ; FBU0-423-TAV-002:016 ; FBU0-440-NSF-008:605` becomes `FBU0-423-TAV-002:016 ; FBU0-440-NSF-008:605`. If all entries are removed, the parameter remains empty for that run and is filled with `--` on a later run.

Innenfor Regel 3s utvalg settes `FOB_ENTstatus` alltid til `1` for instanser i kategoriene `OST_ElectricalFixtures` og `OST_CommunicationDevices` der familienavnet starter med `Koblingspunkt` (uavhengig av store/små bokstaver). Dette overstyrer eksisterende verdier; manglende, dupliserte, ugyldig typede eller skrivebeskyttede parametere rapporteres etter de generelle parameterreglene.

For `PGF_Statussign` fyller Regel 3 tom tekst og `--` (etter trimming) med dagens dato som tekst på formatet `FIAA dd.MM.yyyy` (for eksempel `FIAA 15.10.2026`). Eksisterende andre verdier bevares.

Den autoritative beskrivelsen av formål, dokumenter og kjøringsrekkefølge står under [Regel 3 i hovedinstruksjonen](../rie-bim-kontroll.instructions.md#regel-3-parameterkontroll).

Parameternavnene og de redigerbare fagregeltekstene hentes fra den autoritative arbeidsboken `../../config/Parameterliste.xlsx`, fanen `Parameterliste`. C#-regelen finner kolonnene via overskriftene og leser navnene fra `Parameternavn`. Oppdater forutsetningene i arbeidsboken; faktisk kjørbar oppførsel må fortsatt implementeres i C#-regelen. Regel 3 rapporterer også generell parameterkompletthet, inkludert de tre revisjonsfeltene `FOB_Revisjonsdato`, `PGF_Revisjonsign` og `PGF_Revisjonsindeks`. Disse inngår alltid i kontrollen, også hvis de mangler som rader i arbeidsboken.

Regel 3 endrer ikke `dRofus_Rombetegnelse` eller `dRofus_RoomID`. Etter-synk-utfylling av `dRofus_RoomID` for bestemte kabelbrofittings følger den separate [occurrence-standarden](../standards/drofus-occurrence-reference.md#drofus-occurrence-referanse-og-identitetsvern).

Revisjonsfeltene kontrolleres kun lesende etter eventuell utfylling av øvrige parametere. Tom tekst, bare whitespace og `--` etter trimming er ugyldig. Manglende, dupliserte eller feiltypede tekst-instansparametere rapporteres som revisjonsavvik; ingen typeparameterfallback brukes. Utfylte, skrivebeskyttede revisjonsparametere er gyldige. Ikke fyll, kopier eller korriger revisjonsverdier, og ikke bruk Excel-revisjonslister eller connector-kilder. Ingen bestemt dato, signatur, indeks eller format valideres. Kontrollen gjelder hele Regel 3-utvalget uavhengig av leveransepakke og følger [revisjonsreglene](../parameter-rules/revision-rules.md). Regel 12 er utgått.

Regel 3 kontrollerer bare elementer med eksakt `FOB_Entreprise = K5B` samt elementer med en entydig, skrivbar, blank instansparameter `FOB_Entreprise`, som fylles med `K5B` i samme kjøring. Elementer med andre entrepriseverdier eller manglende, duplisert eller feiltypet `FOB_Entreprise` utelates fra øvrige Regel 3-kontroller og rapportering. Eksisterende entrepriseverdier bevares.

I BAS-modellen `U_F_BAS_FBU_RIE_XXX` utelates elementer som allerede ligger på workset `RIE Temp Varelevering` fra hele Regel 3-utvalget før entreprise- og parameterbehandling. De skal ikke endres, brukes som datakilder eller rapporteres som kompletthets- eller revisjonsavvik. Unntaket gjelder også kabelbroforløperens mål og kilder og kontrollen av nye, uregistrerte dRofus-segmenter; identitetsvernet for allerede registrerte dRofus-koblinger beholdes. Delte typeparametere skal ikke endres når dette kan påvirke unntatte instanser. ElementId og antall utelatte elementer logges separat. Modell- og worksetnavn matches eksakt uten hensyn til store/små bokstaver. Unntaket gjelder Regel 3 og Regel 11 i BAS, ikke andre modeller eller regler.

Kontrollen gjelder RIE-elektrofaglige familiekategorier fra workset-mappingen. `OST_MEPSpaces` og `OST_SpecialityEquipment` skal filtreres bort før instans- og typeparametere leses. Dette utelater blant annet InfoNode-familiene fra Regel 3.

Elementer med nøyaktig én instansparameter `MC Exclude From IFC View`, med lagringstype Integer og verdi ulik null, utelates fra Regel 3 før entreprise- og parameterbehandling, inkludert revisjonskontrollen. De skal verken være mål, kilde/kandidat eller kompletthetsfunn. Ikke bruk typeparameterfallback; manglende, duplisert eller feiltypet parameter er ikke bevis på IFC-ekskludering. Antallet utelatte elementer logges separat.

Hele `PGF_RIE_Master.rvt`-lenken utelates fra Regel 3. Elektriske kategori/familie/type-signaturer leses fra lenkens plasserte instanser, og aktivelementer som matcher en slik signatur utelates før mål- og kildeutvalg, typeparameterkontroller og kabelbroforløper. Ubrukte typekatalogoppføringer filtreres ikke. Lenken må finnes nøyaktig én gang, være lastet og inneholde identifiserbare elektriske instanser; ellers stoppes Regel 3 før elementbehandling.

Før generell parameterutfylling kontrollerer Regel 3 `OST_CableTray` og `OST_CableTrayFitting` for manglende `FOB_Sekvensnummer`, `FOB_Merkestreng` eller `FOB_Omraade`. Ved treff kjøres C#-motoren [CableTrayMarkingEngine.cs](../../CSharpRules/CableTrayMarkingEngine.cs) som en planlagt forløper i samme Regel 3-transaksjon. Den grupperer via connectors, bruker 1–250 mm nærhetsfallback, tildeler ett firesifret sekvensnummer per gruppe og bygger merkestreng fra område, system, funksjonskode og sekvens. Manglende område hentes fra inneholdende Space eller, for fittings, entydig fysisk tilkoblet rett kabelbro. Uavklarte kildeverdier forblir uendret og rapporteres; de fylles ikke med `--`.

Forløperen behandler bare kabelbroer og fittings i Regel 3s K5B-scope, inkludert elementer med blank, skrivbar `FOB_Entreprise` som Regel 3 fyller til K5B. Andre entrepriser brukes verken som mål eller connector-kilder. Strømskinner, typefunksjonskode `STS` og `FOB_Status = S5` utelates/beskyttes. Eksisterende sekvensgrupper kan omnummereres for å løse duplikater og lukke sekvensgap bare når dette ikke bryter [dRofus-identitetsvernet](../standards/drofus-occurrence-reference.md). I BAS valideres ikke lenger dRofus-occurrence-referansen i Regel 3; referansens status (for eksempel `Pending`) og identitetsvernet mot overskriving av merkestreng, sekvens, område eller occurrence-ID gjelder ikke for Regel 3. Dette er en muterende del av Regel 3-kjøringen og skal synliggjøres i rapporten.

For `FOB_Mengde` og `FOB_Mengdeenhet` regnes både blank tekst og `--` som manglende. Regel 3 fyller `FOB_Mengdeenhet` etter kategori (`m` for rette føringsveier, ellers `stk`). For rette føringsveier finner ikke Regel 3 på en `FOB_Mengde`; Regel 7 beregner den for sitt K5B-omfang. Andre elementer får standardmengden `1`.

Når `FOB_Omraade` utenfor kabelbro-/trekkerørselementenes særregel eller `PGF_PNS` er blank, `--` eller `..`, bruker Regel 3 nærmeste gyldige instansverdi blant elektriske instanser med samme `FOB_Entreprise` og `FOB_Leveransepakke`. `..` regnes også som ugyldig kildeverdi. Søket følger 50–1500 mm primærradius og 1500–3000 mm fallback bare uten primærtreff. For K5B fortsetter søket uten øvre avstandsgrense hvis ingen kandidat finnes innen 3000 mm; samme familie utelates fortsatt. Ulike verdier fra kilder innen 1 mm, manglende entreprise/pakke eller ingen gyldig kilde noe sted gir ingen skriving og logges som uavklart. Eksisterende gyldige verdier bevares.

`PGF_RIE_Talevarslingsystemer` kontrolleres bare i den eksakte modellen `U_F_STA_FBU_RIE_XXX.rvt`. Parameteren utelates fra Regel 3-utvalget i alle andre modeller, siden den ikke finnes i BAS-modellen.

På `OST_FireAlarmDevices` synkroniseres `PGF_RIE_Alarmsystemer` av Regel 9 fra `FOB_FysiskMerke`. For andre kategorier følger parameteren Regel 3s generelle utfylling, slik at blanke verdier fylles med `--`.

For alle instanser i Regel 3-utvalget der `PGF_RIE_Bygg_VVSsystemer` finnes, skal verdien være nøyaktig `--`. Regel 3 overskriver blanke verdier og alle andre verdier; instanser uten parameteren inngår i den vanlige tellingen av manglende parametere.

`PGF_RIE_Fra` og `PGF_RIE_Til` gjelder alle elektrofamiliekategorier i Regel 3-utvalget når parameteren finnes som instansparameter. Blank tekst fylles med `--`; eksisterende verdier bevares. Ikke bruk typeparameterfallback eller opprett manglende parametere.

For `FOB_Omraade` utenfor kabelbro-/trekkerørselementenes særregel og for `PGF_PNS` kopierer Regel 3 ved blank verdi, `--` eller `..` fra nærmeste elektriske instanselement med gyldig instansverdi, samme `FOB_Entreprise` og samme `FOB_Leveransepakke`. `..` er ugyldig både som målverdi og kildeverdi. Søk etter nærmeste kilde innen 50–1500 mm; bruk 1500–3000 mm bare når primærsøket ikke gir treff. For K5B fortsetter søket uten øvre avstandsgrense hvis ingen kandidat finnes innen 3000 mm. Samme familie utelates. Ved motstridende verdier blant kilder innen 1 mm, manglende identitetsparametere eller ingen gyldig kilde noe sted står målet uendret og logges som uavklart. Eksisterende gyldige målverdier overskrives ikke.

For elementer med eksakt instansverdi `FOB_Entreprise = K5B` håndheves `FOB_Status = S4` også når eksisterende status er blank, `--` eller en annen verdi. `FOB_Status = S5` bevares som lås og skal ikke endres. Andre entrepriseverdier berøres ikke av denne statusregelen.

Etter eventuell utfylling lager Regel 3 en kompletthetskontroll for K5B-elementene i Regel 3-scope. Den kontrollerer parameterne fra arbeidsboken på forventet instans-/typenivå, inkludert de tre revisjonsparameterne, og rapporterer ufullstendige verdier, ugyldige parametere og aggregerte manglende parametere. Revisjonsavvik inngår i tellingen av ufullstendige verdier og rapporteres individuelt med faktisk verdi, leveransepakke som kontekst og årsak. Hver kjøring lager `../../logs/reports/Rule03_ParameterFill <tid>.xlsx` som en filtrerbar liste med type, ElementId, familienavn, `FOB_Merkestreng`, parameter, verdi og detalj. Append-only historikklogg bevares separat.
