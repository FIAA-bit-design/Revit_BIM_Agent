# Regel 17: Trekkerørsfittings, occurrence-ID og strekkregistrering

Regel 17 har tre uavhengige, separat valgte handlinger: romutfylling på trekkerørsfittings, fasitbasert nullstilling av occurrence-ID-er og registrering av K5B-trekkerørsstrekk med røde avviksvarsler. De er ikke del av standard BIM-sekvens, Regel 14 eller Rule12Runner-køen.

## Avgrensning

- Bare BAS FBU-modellen `U_F_BAS_FBU_RIE_XXX` med full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`.
- Mål: `OST_ConduitFitting` med nøyaktig én String-instansparameter `FOB_Entreprise` lik `K5B` og minst én gyldig dimensjon på minst 50 mm i én String-instansparameter `Size`.
- Kilder: `OST_Conduit` med samme eksakte K5B-filter og `Size` på minst 50 mm.
- Størrelsen leses fra instansparameteren `Size`. Bare positive, gyldige millimeterdimensjoner godtas; nøyaktig 50 mm omfattes. For fittings med flere dimensjoner er fittinget innenfor når minst én dimensjon er minst 50 mm. Ukjent, manglende, duplisert eller feiltypet størrelse autoriserer ikke utfylling.
- Omfanget er hele modellen, også skjulte elementer. Senterlinjekategorier er ikke mål eller kilder.

## Kildevalg og utfylling

Bruk bare trekkerør som er fysisk koblet direkte til fittinget med `ConnectorType.End`-connectorer og gjensidig bekreftet `IsConnectedTo`. Kilden må være `OST_Conduit`, ha nøyaktig samme K5B-filter og størrelse på minst 50 mm som beskrevet over, og ha `LocationCurve` med `Line`. Ikke bruk avstand, geometrisk nærhet eller frakoblede elementer som reserve.

Hvis fittinget har flere tilkoblede, kvalifiserte rettstrekk, må alle ha gyldige og samsvarende verdier for `Romnavn` og `dRofus_RoomfunctionNo`. Manglende/blank tekst og `--` regnes som manglende. Manglende kilde, ufullstendige kildeverdier eller konflikt blokkerer utfyllingen uten gjetting. En åpen fittingende er ikke i seg selv feilmodellering.

Bare manglende målverdier fylles. Eksisterende målverdier bevares, også når de avviker fra kilden. Mål og kilde bruker kun instansparametere; ingen typeparameterfallback brukes. `dRofus_RoomID`, occurrence-ID-er, leveransepakke, merkedata, geometri, connectorer og øvrige parametere endres ikke.

Regel 17s fittingutfylling bygger på Rule12-romutfyllingens bevaring av eksisterende verdier og bruk av romnavn/romnummer, men bruker den direkte connector-tilkoblingen til trekkerøret som kilde. Den leser ikke Rule12-køen, dRofus-fasit, bekreftede kabelbrostrekk eller RoomID.

## Separat handling: nullstill ulistede dRofus-forekomst-ID-er

Rule17Runner har også den uavhengige handlingen `ResetUnlistedOccurrenceIds`. Den endrer ikke romutfyllingen og skal bare kjøres når denne handlingen er uttrykkelig valgt.

- Omfanget er `OST_Conduit` synlig i det aktive viewet `KS Trekkerør alle K5B`, med nøyaktig én String-instansparameter `FOB_Entreprise` lik `K5B`. Andre entrepriser og kategorier endres ikke. Elementer med manglende, duplisert eller feiltypet entrepriseparameter rapporteres som blokkerte; midlertidig Hide/Isolate blokkerer kjøringen.
- Den eneste fasitkilden er arket `Ark` i `config/BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx`. Bruk rader der `Modelnavn` er eksakt `U_F_BAS_FBU_RIE_XXX`, og les `ID` sammen med `FOB_Merkestreng (Forekomst)` fra samme rad. Fasit-ID må være et positivt heltall, og merkestrengen må være utfylt. Motstridende merkestrenger for samme ID blokkerer kjøringen.
- Et fasitpar bevares bare når både `drofus_occurrence_id` og `FOB_Merkestreng` på trekkerøret samsvarer eksakt med samme fasitrad. Merkestrengen sammenlignes ordinalt uten trimming eller case-normalisering. Riktig ID med feil merkestreng, eller riktig merkestreng med feil ID, er ikke et treff; ID-en tildeles aldri fra Excel-listen.
- For ethvert annet ikke-null `drofus_occurrence_id` settes en gyldig, skrivbar `Integer`-instansparameter til `0`. En manglende, duplisert eller feiltypet merkestreng betyr at paret ikke kan bekreftes og ID-en nullstilles. Allerede nullverdier bevares. Manglende/dupliserte/feiltypede occurrence-parametere, skrivebeskyttede mål og elementer eid av andre brukere blokkeres eksplisitt.
- Standard er forhåndsvisning. Ved utføring kontrolleres verdiene på nytt i transaksjonen, og etter commit verifiseres at kun planlagte occurrence-ID-er ble endret. Rapport og skriveplan er tidsstemplet; `logs/history/Rule17_DrofusOccurrenceIdReset.log` er append-only UTF-8.

## Separat handling: registrer K5B-trekkerørsstrekk

Handling `RegisterConduitRun` registrerer ett bruker-markert strekk av gangen. Den er separat fra Rule12s kabelbrokø og endrer ikke standard kjørerekkefølge.

- Krev BAS FBU-modellen, aktivt view `KS Trekkerør alle K5B` og ingen aktiv Temporary Hide/Isolate. Markeringen utgjør ett strekk. Behandle bare synlige `OST_Conduit` med eksakt `FOB_Entreprise=K5B` og gyldig instans-`Size` på minst 50 mm; nøyaktig 50 mm omfattes.
- Strekkets representant må være med i markeringen og ha en positiv `drofus_occurrence_id` med `FOB_Merkestreng`, der begge samsvarer eksakt med samme fasitrad i arket `Ark` i `config/BAS_FBU_DrofusConfirmedRoutes trekkeør.xlsx`, filtrert på modellnavn `U_F_BAS_FBU_RIE_XXX`. Andre positive occurrence-ID-er i markeringen må bekrefte samme fasitmerkestreng. Ikke bruk bare ID eller bare merkestreng som representanttreff.
- En ny registrering får en intern RouteId. For å utvide en eksisterende gruppe må dens registrerte representant være med som anker; overlapp med flere grupper eller bare markering av et ikke-representativt medlem blokkeres. Bevar alle eksisterende gruppetilknytninger.
- Kopier representantens merkestreng og romverdier til valgte medlemmer bare når målverdiene mangler. For `FOB_Merkestreng` brukes blank tekst/`--` som manglende; for romfeltene brukes Regel 17s romtekstregel. Motstridende eksisterende verdier, manglende kildeverdier, ugyldige/dupliserte parametere eller ugyldige gruppedata blokkerer uten gjetting eller overskriving.
- Rød varsling settes på synlige K5B-trekkerør på minst 50 mm når merkestrengen ikke finnes i fasitlisten eller rominformasjon mangler/er ugyldig. Denne visuelle kontrollen følger Rule12s confirmed-mark-logikk; manglende occurrence-ID alene er ikke rødt avvik. Regel 17 lagrer og gjenoppretter den projeksjonslinjefargen den erstatter. Allerede røde linjer eller linjer som ikke lenger matcher Regel 17s varselsignatur ryddes ikke.
- Endre ikke occurrence-ID-er, `FOB_Sekvensnummer`, geometri, connectorer eller forbindelser. Ikke skjul elementer, lagre modellen eller synkroniser automatisk.
- Det autoritative medlemsregisteret er `config/Rule17ConduitRoutes.json`. Opprett tidsstemplet backup i `config/backup` før eksisterende register erstattes. `config/Rule17ConduitRoutes.xlsx` er generert fullstendig oversikt, ikke medlemskilde. Tidsstemplet rapport og skriveplan skrives til `logs/reports`; `logs/history/Rule17_ConduitRunRegistration.log` er append-only UTF-8.
- Standard er forhåndsvisning. Den skriver rapport og plan, men endrer ikke modell eller register. Ved utføring låses grunnlaget på nytt, medlemsregisteret oppdateres atomisk etter modellkontroll, og modellendringer/verifisering omfattes av en tilbakeførbar `TransactionGroup`. Ikke betrakt `Pending` som bekreftet rollback.

## Utføring og rapport

Før kjøring følges obligatorisk Revit-preflight. Kjør den vedlikeholdte C#-runneren `Rule17Runner/Rule17Runner.csproj` med riktig BAS-modell; standard er forhåndsvisning. Sett `PreviewOnly=false` bare ved uttrykkelig bestilling om skriving.

Ved utføring låses kildevalget på nytt inne i transaksjonen. Regel 17 skriver kun manglende romtekst, kontrollerer verdiene separat etter commit og ruller tilbake transaksjonsgruppen ved feil eller utilsiktede følgeendringer. Kildenes verdier og geometri/connectorer samt modellens element-ID-utvalg kontrolleres for utilsiktede endringer. Bare den spesifikke store-checkout-TaskDialog-en kan overstyres for worksharing.

Hver kjøring lager en tidsstemplet XLSX-rapport under `logs/reports`, med alle K5B-trekkerørsfittings og kilder, status, ElementId, tilkoblede kilde-ID-er, kildeverdier og årsak. Den lager også en TSV-skriveplan før eventuell skriving og legger en tidsstemplet seksjon til append-only UTF-8-loggen `logs/history/Rule17_RoomInformationFromConduit.log`. Tidligere rapporter og logginnhold bevares.
