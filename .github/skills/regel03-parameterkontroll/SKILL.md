---
name: regel03-parameterkontroll
description: Use when planning, running, troubleshooting, or changing the RIE Revit Rule 3 parameter control. Loads the authoritative rule and related references; does not replace them.
---

# Regel 3 parameterkontroll

Bruk denne skillen når oppgaven gjelder Regel 3s parameterutfylling, parameterkompletthet eller tilhørende rapportering. Skillen er en arbeidsflyt, ikke en ny faglig fasit.

## Les kildene før arbeidet

1. Les [den kanoniske BIM-instruksjonen](../../../rie-bim-agent/rie-bim-kontroll.instructions.md), inkludert obligatorisk preflight, utføringsregler og kjørerekkefølge.
2. Les [Regel 3](../../../rie-bim-agent/rules/regel03-parameterkontroll.md) og [generelle parameterregler](../../../rie-bim-agent/parameter-rules/parameter-list.md).
3. Les [revisjonsreglene](../../../rie-bim-agent/parameter-rules/revision-rules.md) og andre lenkede parameterregler eller standarder som er relevante for den konkrete oppgaven.
4. Bruk `config/Parameterliste.xlsx`, fanen `Parameterliste`, som autoritativ kilde for parameternavn og redigerbare forutsetninger. C#-regelen bestemmer kjørbar oppførsel; ikke tolk Excel-fritekst som implementert logikk.

Ikke kopier fagregler inn i denne skillen. Hvis kilder er uenige, mangler eller er uklare, følg kanonisk instruksjon og rapporter blokkeringen fremfor å gjette.

## Avklar oppgaven og omfanget

- Skill mellom kodearbeid, lesende kontroll og modellskriving. En forespørsel om kode eller bygg alene gir ikke tillatelse til generell modellretting.
- Før Revit-host-kall: bruk den obligatoriske Revit-instanskontrollen, bekreft riktig aktivt dokument og fastslå entreprise-, kategori-, workset- og elementomfang. Ikke bytt modell eller utvid omfang ved antakelse.
- Bekreft at Regel 3s runner støtter det aktive dokumentet. Hvis modellen ikke er en godkjent målmodell, stopp før kjøring og rapporter hvorfor.
- Ved full kontroll følger Regel 3 den kanoniske rekkefølgen. Ikke kjør en isolert Regel 3 hvis oppgaven krever forutsetninger eller andre regler i den sekvensen.

## Utfør og kontroller

- Bruk vedlikeholdt C#-implementasjon via godkjent Revit-host/runner. Ikke kjør Python-, IronPython- eller `.py`-referanser som reserve.
- Følg Regel 3s egne utvalgs-, filter-, parameter-, kilde- og skrivebeskyttelsesregler. Bevar gyldige verdier og ikke gjett ved manglende eller motstridende data.
- Stopp før skriving dersom en dokumentert referanse eller annen obligatorisk forutsetning blokkerer kjøringen. Ikke omgå identitets- eller transaksjonsvern.
- Ved endring av regelens kode/logikk: byggkontroller med `dotnet build` før eventuell modellkjøring. En byggkontroll er ikke en modelltest.
- Etter kjøring, kontroller faktisk resultat og rapporter separat hva som ble utført, blokkert, uavklart og fortsatt mangler. Bevar historikklogger append-only og tidligere rapporter.

## Rapportering

Oppgi aktivt dokument og omfang, runner/regel som faktisk ble brukt, viktige tellinger, blokkeringer og eventuelle endringer som er verifisert. Ta med den nye rapportens og loggens faktiske baner; ikke utled suksess bare av at runneren startet.
