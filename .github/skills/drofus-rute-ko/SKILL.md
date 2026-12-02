---
name: drofus-rute-ko
description: Use for the BAS Rule12Runner workflow (historically called Regel 12), including dRofus cable-tray route registration, preview, view changes, reports, and explicitly requested related follow-up actions.
---

# dRofus-rute-kø for BAS

Rule12Runner er et valgfritt, separat Revit-verktøy for BAS-arbeidsflyten. Navnet «Regel 12» er historisk; dette er ikke en del av den ordinære regelrekken for BIM-kontroll. Skillen velger og følger arbeidsflyten, men erstatter ikke fagreglene eller implementasjonen.

## Les gjeldende kilder

Før en oppgave:

1. Les [den kanoniske BIM-instruksjonen](../../../rie-bim-agent/rie-bim-kontroll.instructions.md) og de relevante [utføringsreglene](../../../rie-bim-agent/core/execution-rules.md), [rapporteringsreglene](../../../rie-bim-agent/core/reporting.md) og [dRofus-viewfilteret](../../../rie-bim-agent/standards/drofus-view-filter.md).
2. Les [Rule12Runner README](../../../Rule12Runner/README.md) for gjeldende arbeidsflyt. Ved berikelse etter synk eller rominformasjon, les også [occurrence-standarden](../../../rie-bim-agent/standards/drofus-occurrence-reference.md) og den tilhørende README-delen.
3. Kontroller de faktiske handlingene og argumentvalideringen i `Rule12Runner/Rule12RunnerCommand.cs`, `Rule12Runner/Rule12RunnerArgs.cs` og implementasjonen før kjøring. README, argumenter og implementasjon kan være ute av synk. Hvis de er uenige om tilgjengelig handling eller virkning, ikke gjett eller kjør; rapporter uoverensstemmelsen.

Ikke kopier medlemskap, ID-er, parameterverdier eller operative kødata inn i skillen. Bruk gjeldende register og rapporter fra arbeidsflyten.

## Avklar modell, handling og omfang

- Skill mellom køregistrering, forhåndsvisning, modellendring, rapportoppdatering og etter-synk-berikelse. Ikke utled at en av disse handlingene innebærer de andre.
- Før ethvert Revit-host-kall, også lesende: følg den globale Revit-instansvelgeren. Bekreft den eksakte BAS-modellen, full sti, aktivt view og det uttrykkelig bestilte elementutvalget. Ikke åpne eller bytt modell automatisk.
- Rule12Runner er avgrenset til BAS-modellen `U_F_BAS_FBU_RIE_XXX.rvt`, viewet `KS Kablebro dRofus` og dokumentert K5B-omfang. Stopp hvis runneren, modellen eller viewet ikke samsvarer.
- Følg kategori- og strømskinnefiltrene i standarden. Lik merkestreng, nærhet eller retning alene beviser ikke at elementer tilhører samme strekk. Ikke legg til elementer i en gruppe uten dokumentert tilhørighet eller uttrykkelig bekreftet utvalg.

## Velg riktig arbeidsflyt

- For registrering: behandle bare den aktuelle, brukerbekreftede markeringen. Registrering lagrer kødata og lager rapport; den skal ikke i seg selv skjule elementer eller endre parameterverdier.
- For forhåndsvisning: kontroller køen mot ferske modelldata og rapporter blokkerte grupper og årsaker. En forhåndsvisning er ikke en godkjenning til å utføre endringer.
- For viewendring eller annen muterende handling: krev en uttrykkelig bestilling for den konkrete handlingen. Bruk bare den støttede actionen med dokumenterte argumenter; ikke kjør `ApplyBatch` som del av registrering eller forhåndsvisning.
- For rom- eller parameterberikelse: behandle det som en separat oppgave. Les den konkrete handlingens fagregler og kilder først; bevar gyldige verdier og occurrence-ID-er, og ikke fyll med gjetning.
- Ikke start Rule12Runner automatisk som del av full BIM-regelsekvens.

## Kontroller og rapporter resultatet

Ved modellendring skal du følge C#-, transaksjons- og etterkontrollkravene i de kanoniske utføringsreglene. Kontroller resultatet separat i modellen; bekreft faktisk synlighet eller parameterverdi, og at øvrige data, geometri, forbindelser og avtalte avgrensninger er bevart. Ikke lagre eller synkroniser modellen automatisk.

Bevar køregister, bekreftede strekkkoblinger, historiske rapporter og brukernotater. Ikke slett eller regenerer kødata som feilsøkingsgrep. Skill mellom kørapport og avledet Excel-liste, og oppdater/valider en liste bare etter den dokumenterte arbeidsflyten og fra et ferskt snapshot.

Rapporter modell og omfang, handlingen som faktisk ble kjørt, hva som ble endret og separat etterkontrollert, blokkeringer, gjenstående avvik og de faktiske rapport-/loggbanene. Ikke rapporter en handling som fullført bare fordi runneren startet.
