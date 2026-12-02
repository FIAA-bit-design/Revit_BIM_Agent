# Rule15Runner v0.0.2

Separat, lesende C#-kontroll for Revit 2026. Den lager en Excel-liste over familienavn for elementer med `FOB_Entreprise` eksakt `K5B`. Regelen gjør ingen modellendringer og inngår ikke i standard BIM-sekvens.

## Kolonner

| Kolonne | Innhold |
|---|---|
| `Familienavn` | Familienavn for K5B-elementet |
| `Familietype` | Navn på elementets type (familietype) |
| `PGF_Spesialbeskrivelse` | Verdi i instansparameteren. Er verdien identisk med elementets `FOB_Merkestreng` (merkestrengen er brukt som beskrivelse), vises `Brukt merkestreng` i stedet, slik at elementer med ulike merkestrenger samles på én rad |
| `FOB_ENTstatus` | Verdi i instansparameteren |
| `FOB_Leverandorprosjektering` | Ja/Nei-parameter: `Ja` når aktiv, `Nei` når inaktiv eller uten verdi; tom celle bare hvis parameteren mangler (modellens parameternavn skrives uten `ø`) |
| `FOB_Mengdelistepost` | Verdi i instansparameteren |
| `Antall` | Antall K5B-elementer med akkurat denne kombinasjonen |

Listen har én rad per unik kombinasjon av `Familienavn`, `Familietype`, `PGF_Spesialbeskrivelse`, `FOB_ENTstatus` og `FOB_Leverandorprosjektering`; de to første er grunnlaget og de to neste er det listen skal vise. `FOB_Mengdelistepost` viser alle ulike verdier for raden, atskilt med ` | `. Sortert på familienavn. Manglende parameter eller blank verdi vises som tom celle; flere parametere med samme navn vises atskilt med ` | `. Parameterverdier leses bare fra instansparametere, uten typeparameter-fallback.

## Utvalg

Samme utvalg og unntak som [Regel 3](../rie-bim-agent/rules/regel03-parameterkontroll.md), begrenset til eksakt `FOB_Entreprise=K5B` (ordinal sammenligning, uten trimming):

- Bare Regel 3s elektriske kategorier.
- Senterlinjekategorier (`BuiltInCategory`-navn som slutter på `CenterLine`) utelates etter kategori-ID.
- Elementer på workset `RIE Temp Varelevering` i BAS utelates.
- Elementer med `MC Exclude From IFC View` (Integer, ulik null) utelates fra hovedfanen og vises i stedet som egne rader i fanen `Unntaksliste`.
- Familier som begynner med `3D Detaljpil RIE` utelates (skiftleifritt prefiks, som i Regel 14s unntaksliste).
- Kategoriene Cable Tray Fittings og Conduit Fittings utelates.
- Familier med navn som inneholder `gass` utelates (skiftleifritt).
- Familier som begynner med `Slokkeanlegg` utelates (skiftleifritt).
- Familier med navn som inneholder `veggboks` eller `takboks` utelates (skiftleifritt).

Arbeidsboken har to faner: `K5B familier` (listen) og `Unntaksliste` (alle unntak med antall utelatte elementer i kjøringen).
- Spesialbeskrivelse som har merkestrengformat (f.eks. `BYG203-733-SLK-003`) vises også som `Brukt merkestreng`.
- Lenker kontrolleres ikke: `PGF_RIE_Master`-lenken og andre Revit-lenker brukes ikke til utelatelse, og lenkede modeller leses ikke.

Antall utelatte elementer per årsak står i kjøreresultatet.

## Bygg og kjøring

Utfør Revit-preflight via MCP som for [Rule14Runner](../Rule14Runner/README.md): aktiv modell skal ha navn `U_F_BAS_FBU_RIE_XXX` og full sti `Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt`.

```powershell
dotnet build Rule15Runner/Rule15Runner.csproj
```

Kjør med `assistant-extensions-run-project` mot `Rule15Runner/Rule15Runner.csproj`:

```json
{"WorkspaceRoot":"D:\\Revit\\Python\\Revit_BIM_Agent"}
```

Rapporten skrives til `logs/reports/BAS FBU K5B Parametere entreprenør avklaring .xlsx` (med mellomrom før `.xlsx`) og overskrives ved hver kjøring. Skriving skjer til en midlertidig fil som erstatter den gamle først når den er ferdig; er filen åpen i Excel, feiler kjøringen uten å endre den eksisterende filen.
