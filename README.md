# Revit BIM Agent

## Formål
- Kontroll av RIE-modeller
- Parameterkontroll
- Revisjonskontroll
- Modellretting

## Regler
- Rule01 ...
- Rule02 ...
- Rule03 ...

## Oppstart
- Start `BIM-agent.py`

## Fast oppfølgingsrekkefølge: rominformasjon på føringsveifittings

Dette er et separat, muterende oppfølgingstrinn etter Regel 14. Regel 14 forblir lesende og utenfor standard BIM-rekkefølge.

1. Velg nyeste `Mangler_rominformasjon*.xlsx` i `logs/reports` etter tidsstempel. Les både `Mangler rominfo` og `Unntak`; fittings omfattes av dette oppfølgingstrinnet selv når Regel 14 plasserte dem i `Unntak`.
2. Bruk bare en positiv `drofus_occurrence_id` som finnes i `Config/Kabelbromerkestreng dRofus.xlsx` som dRofus-kilde. Et segment med occurrence-ID utenfor listen kan bare være mål når `config/DrofusConfirmedRoutes.tsv` dokumenterer dets `UniqueId` og representant; ikke kopier occurrence-ID.
3. Finn romkilden fra rette kabelbroer med fysisk gjensidig connector-forbindelse. For T-stykke og kryss velges kilden med størst bredde; likestilte bredder må ha entydige romverdier. Hvis fysisk kilde mangler, kan nøyaktig 3D-avstand mellom rette segmenter brukes til å finne kandidater innen `PROXIMITY_FALLBACK_MAX_MM`, men nærhet alene godkjenner ikke kilden. Krev listet dRofus-occurrence og dokumentert rutetilhørighet eller eksplisitt brukerbekreftelse.
4. Bruk gyldige, entydige instansverdier for `Romnavn` og `dRofus_RoomfunctionNo`. Bevar gyldige målverdier, `dRofus_RoomID`, occurrence-ID, romlås, merkestreng og geometri. Skriv bare manglende/ugyldige romtekstverdier i en tilbakeførbar transaksjon.
5. Les mål og kilder på nytt etter commit. Ved manglende kilde, konflikt, låst/ekskludert element eller uverifiserbar tilhørighet: ikke skriv; rapporter ElementId, kilde-occurrence og årsak.
