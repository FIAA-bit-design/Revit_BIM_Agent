using CW.Assistant.Generated;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

int checks = 0;
void Check(string? actual, string? expected, string message)
{
    checks++;
    if (!string.Equals(actual, expected, StringComparison.Ordinal))
        throw new InvalidOperationException(message + "; fikk '" + actual + "'.");
}
void CheckCondition(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

Check(Rule14RoomValueValidator.FindParameterIssue([], false),
    "parameter mangler", "Manglende romparameter rapporteres.");
CheckCondition(Rule14RoomValueValidator.HasRoomInformationIssue([("String", "--")], [("String", "AP.02")], false),
    "Romavvik i ett av feltene utløser rominformasjonsvarsel.");
CheckCondition(!Rule14RoomValueValidator.HasRoomInformationIssue([("String", "--")], [("String", "--")], true),
    "Eksakte plassholdere er ikke romavvik når regelen krever plassholder.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "AP.02"), ("String", null)], false),
    null, "Duplisert romparameter godtas når én har gyldig verdi.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", null), ("String", "AP.02")], false),
    null, "Gyldig romverdi godtas uavhengig av parameterrekkefølge.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "A"), ("String", "B")], false),
    null, "Ulike utfylte verdier er ikke i seg selv et romavvik.");
Check(Rule14RoomValueValidator.FindParameterIssue([("Integer", null), ("String", "AP.02")], false),
    null, "En ugyldig duplikatparameter hindrer ikke en gyldig tekstverdi.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", null), ("String", " ")], false),
    "ingen gyldig verdi blant 2 instansparametere: blank verdi", "Bare blanke duplikatverdier rapporteres.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "--"), ("String", " ")], false),
    "ingen gyldig verdi blant 2 instansparametere: verdien '--' er ikke gyldig / blank verdi",
    "Ugyldige plassholdere og blanke duplikatverdier rapporteres fortsatt.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "--"), ("String", "Rom 12")], true),
    null, "Én eksakt plassholder er nok når parameterregelen krever den.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "Rom 12"), ("String", " ")], true),
    "ingen gyldig verdi blant 2 instansparametere: krever nøyaktig '--'",
    "Utfylt romtekst omgår ikke særregelen som krever plassholder.");
Check(Rule14RoomValueValidator.FindParameterIssue([("Integer", "1")], false),
    "feil lagringstype Integer", "Ikke-tekstparameter rapporteres.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", null)], false),
    "blank verdi", "Tom verdi rapporteres.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "  ")], false),
    "blank verdi", "Whitespace rapporteres.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", " -- ")], false),
    "verdien '--' er ikke gyldig", "Plassholder rapporteres for vanlige elementer.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "Rom 12")], false),
    null, "Gyldig romtekst beholdes.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "--")], true),
    null, "Eksakt plassholder godtas der den kreves.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", " -- ")], true),
    "krever nøyaktig '--'", "Plassholderkravet er eksakt.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "Rom 12")], true),
    "krever nøyaktig '--'", "Infoelement/trekkerør med romtekst rapporteres.");
CheckCondition(!Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=50 mm"),
    "K5B-trekkerør på nøyaktig 50 mm bruker romverdier.");
CheckCondition(!Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=110 mm"),
    "K5B-trekkerør på minst 50 mm bruker romverdier.");
CheckCondition(!Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "Ø=125mm"),
    "Størrelseslesingen er skiftleifri og godtar tett mm-format.");
CheckCondition(!Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "50,5 mm"),
    "Desimalkomma godtas for størrelser over terskelen.");
CheckCondition(Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=49 mm"),
    "K5B-trekkerør under 50 mm beholder plassholderregelen.");
CheckCondition(Rule14RoomValueValidator.RequiresConduitPlaceholder("K5A", "ø=110 mm"),
    "50 mm-unntaket gjelder ikke andre entrepriser.");
CheckCondition(Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ukjent størrelse"),
    "Ukjent størrelse bruker fortsatt plassholderregelen.");
CheckCondition(Rule14RoomValueValidator.HasSizeBelow50Mm("ø=25 mm"),
    "25 mm-trekkerør utelates uten et typenavnunntak.");
CheckCondition(Rule14RoomValueValidator.HasSizeBelow50Mm("ø=49,99 mm"),
    "Størrelser rett under 50 mm utelates også med desimalkomma.");
CheckCondition(Rule14RoomValueValidator.HasSizeBelow50Mm("ø=25 mmxø=32 mm"),
    "Fittings utelates når alle dimensjonene er under 50 mm.");
CheckCondition(Rule14RoomValueValidator.HasSizeBelow50Mm("ø=25 mm/ø=25 mm")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("ø=25 mm/ø=50 mm"),
    "Revit-modellens skråstrekformat for fittingdimensjoner følger samme strenge grense.");
CheckCondition(!Rule14RoomValueValidator.HasSizeBelow50Mm("ø=50 mmxø=25 mm")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("ø=25 mmxø=50 mm"),
    "Reduksjonsfittings med én 50 mm-dimensjon beholdes uavhengig av rekkefølge.");
CheckCondition(!Rule14RoomValueValidator.HasSizeBelow50Mm("50 mm")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("ø=125 mm"),
    "Grensen er strengt under 50 mm, ikke til og med 50 mm.");
CheckCondition(!Rule14RoomValueValidator.HasSizeBelow50Mm(null)
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("ukjent størrelse")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("0 mm")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("-25 mm")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("25 mmx-32 mm"),
    "Ukjent, null og ugyldig størrelse er ikke bevis på et lite trekkerør.");
CheckCondition(!Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=50 mmxø=25 mm"),
    "Størrelseslesingen mister ikke en stor dimensjon før en tett x-separator.");
CheckCondition(!Rule14RoomValueValidator.HasSizeBelow50Mm("25 mmx63")
    && !Rule14RoomValueValidator.HasSizeBelow50Mm("25 mmx2 in"),
    "En ekstra dimensjon uten mm eller med annen enhet skal ikke skjules av størrelsesunntaket.");
bool largeK5BConduitRequiresPlaceholder = Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=110 mm");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "Gjennomkjøringsspor P1")], largeK5BConduitRequiresPlaceholder),
    null, "Reell romtekst godtas for K5B-trekkerør fra 50 mm.");
Check(Rule14RoomValueValidator.FindParameterIssue([("String", "--")], largeK5BConduitRequiresPlaceholder),
    "verdien '--' er ikke gyldig", "Plassholder avvises for K5B-trekkerør fra 50 mm.");
CheckCondition(Rule14RoomValueValidator.HasSizeAtLeast50Mm("ø=50 mm/ø=50 mm")
    && Rule14RoomValueValidator.HasSizeAtLeast50Mm("ø=25 mm/ø=110 mm")
    && !Rule14RoomValueValidator.RequiresConduitPlaceholder("K5B", "ø=50 mm/ø=50 mm"),
    "Fittingstørrelser fra 50 mm krever romtekst, også reduksjoner.");
CheckCondition(!Rule14RoomValueValidator.HasSizeAtLeast50Mm("50 mm/25 in")
    && !Rule14RoomValueValidator.HasSizeAtLeast50Mm("50 mm/-25 mm"),
    "Ugyldige eller blandede enheter autoriserer ikke rompolicy fra 50 mm.");

Rule14ExceptionRule slokkeRule = Rule14ExceptionRule.Parse("Alle familier som begynner med Slokke");
Check(slokkeRule.FamilyPrefix, "Slokke", "Familieprefikset leses fra unntaksregelen.");
CheckCondition(slokkeRule.MatchesFamily(" Slokkeanlegg detektor "), "Familieprefiks matcher trimmet navn skiftleifritt.");
CheckCondition(!slokkeRule.MatchesFamily("Utstyr Slokkeanlegg"), "Familieprefiks matcher bare fra starten av familienavnet.");
Check(Rule14ExceptionRule.Parse("Alle familier som begynner med Inertgass").FamilyPrefix,
    "Inertgass", "Inertgass legges til som familieprefiks.");
Rule14ExceptionRule strømskinneTypeRule = Rule14ExceptionRule.Parse("Alle typenavn som begynner med Strømskinne");
Check(strømskinneTypeRule.TypePrefix, "Strømskinne", "Strømskinne legges til som typenavnprefiks.");
CheckCondition(strømskinneTypeRule.MatchesElement("Cable Tray with Fittings", false, false,
    "Strømskinne 2500A 200 mm x 350 mm", null), "Strømskinne-unntak matcher typenavn når familienavnet er annerledes.");
CheckCondition(!strømskinneTypeRule.MatchesElement("Strømskinne", false, false, "Kabelbro rett", null),
    "Strømskinne-typeunntaket matcher ikke bare familienavnet.");
Rule14ExceptionRule aspirationRule = Rule14ExceptionRule.Parse("Alle typenavn som begynner med Aspirasjonrør");
Check(aspirationRule.FamilyPrefix, "", "Aspirasjonrør-regelen utelater hele Conduit-familien.");
Check(aspirationRule.TypePrefix, "Aspirasjonrør", "Aspirasjonrør-regelen matcher typenavn.");
CheckCondition(aspirationRule.MatchesElement("M_Conduit Elbow - without Fittings - RNC", false, true,
    "Aspirasjonrør bend", "ø=25 mmxø=25 mm"), "Aspirasjonrør-bend fanges via typenavn.");
CheckCondition(!aspirationRule.MatchesElement("Conduit with Fittings", true, false,
    "Standard", null), "Aspirasjonrør-regelen fanger ikke hele Conduit-familien.");
Rule14ExceptionRule detailArrowRule = Rule14ExceptionRule.Parse(
    "Alle typenavn som begynner med 3D Detaljpil nummer");
Check(detailArrowRule.TypePrefix, Rule14ExceptionRule.NumberedDetailArrowTypePrefix,
    "3D Detaljpil-prefixet beholder avsluttende mellomrom internt.");
CheckCondition(detailArrowRule.MatchesElement("Detail Components", false, false,
    "3D Detaljpil nummer 01", null), "Nummerert 3D Detaljpil-type fanges.");
CheckCondition(!detailArrowRule.MatchesElement("Detail Components", false, false,
    "3D Detaljpil nummerert", null), "3D Detaljpil-prefixet krever mellomrom etter nummer.");
CheckCondition(!detailArrowRule.MatchesElement("Detail Components", false, false,
    "3D Detaljpil 01", null), "3D Detaljpil uten nummer-prefix fanges ikke.");
Rule14ExceptionRule conduitBendRule = Rule14ExceptionRule.Parse(Rule14ExceptionRule.ConduitBendTwentyFiveMmDescription);
CheckCondition(conduitBendRule.MatchesElement("M_Conduit Elbow - without Fittings - RNC", false, true,
    "Trekkerør bend 25 mm K5B", "ø=25 mmxø=25 mm"), "25 mm-trekkerørsbend fanges fra type og Size.");
CheckCondition(!conduitBendRule.MatchesElement("M_Conduit Elbow - without Fittings - RNC", false, true,
    "Trekkerør bend 16 mm K5B", "ø=16 mmxø=16 mm"), "16 mm-bend fanges ikke som 25 mm.");
CheckCondition(!conduitBendRule.MatchesElement("Other family", false, true,
    "Standard elbow 25 mm", "ø=25 mmxø=25 mm"), "Andre 25 mm-fittings fanges ikke som trekkerørsbend.");
Rule14ExceptionRule conduitRule = Rule14ExceptionRule.Parse(Rule14ExceptionRule.ConduitTwentyFiveMmDescription);
CheckCondition(conduitRule.MatchesElement("Trekkerør", true, false, "Trekkerør 25 mm K5B", null),
    "Conduit-typenavn med mellomrom gjenkjennes som 25mm.");
CheckCondition(conduitRule.MatchesElement("Annet", true, false, "Annet", "ø=25 mm"),
    "Conduit Size-parameter med 25 mm gjenkjennes.");
CheckCondition(!conduitRule.MatchesElement("Annet", true, false, "Annet", "ø=32 mm"),
    "Andre Conduit-størrelser gjenkjennes ikke.");
CheckCondition(!conduitRule.MatchesElement("Annet", false, false, "25 mm utstyr", "ø=25 mm"),
    "25 mm-regelen gjelder bare Conduit.");
CheckCondition(!conduitRule.MatchesElement("Annet", true, false, "125 mm K5B", "ø=125 mm"),
    "25 mm-regelen matcher ikke 125 mm.");
CheckCondition(!conduitRule.MatchesElement("Annet", true, false, "25 mm1", null),
    "25 mm-regelen krever en tallgrense etter enheten.");
CheckCondition(!Rule14RoomValueValidator.HasSizeBelow50Mm("25 mmxø=50 mm"),
    "Den direkte størrelseslesingen beholder 50 mm-grensen etter en x-dimensjon.");
try
{
    Rule14ExceptionRule.Parse("Slokke-familier");
    throw new InvalidOperationException("Ukjent unntaksformat skulle vært avvist.");
}
catch (InvalidDataException)
{
    checks++;
}

string tempDirectory = Path.Combine(Path.GetTempPath(), "Rule14Exceptions_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempDirectory);
try
{
    string reportDirectory = Path.Combine(tempDirectory, "reports");
    Directory.CreateDirectory(reportDirectory);
    string olderReport = Path.Combine(reportDirectory, "Mangler_rominformasjon 20261119_092839_326.xlsx");
    string previousReport = Path.Combine(reportDirectory, "Mangler_rominformasjon 20261120_074452_730.xlsx");
    string malformedReport = Path.Combine(reportDirectory, "Mangler_rominformasjon old.xlsx");
    string unrelatedReport = Path.Combine(reportDirectory, "Other_report.xlsx");
    File.WriteAllText(olderReport, "older");
    File.WriteAllText(previousReport, "previous");
    File.WriteAllText(malformedReport, "malformed");
    File.WriteAllText(unrelatedReport, "unrelated");
    Check(Rule14ReportFileManager.DeleteMostRecentReport(reportDirectory), previousReport,
        "Bare den nyeste tidsstemplede Regel 14-rapporten slettes.");
    CheckCondition(File.Exists(olderReport) && File.Exists(malformedReport) && File.Exists(unrelatedReport),
        "Eldre rapporter, ugyldige filnavn og andre filer bevares.");

    string retriedReport = Path.Combine(reportDirectory, "retry-report.xlsx");
    int writeAttempts = 0;
    int actualAttempts = Rule14ReportFileManager.WriteReportWithRetry(retriedReport, path =>
    {
        writeAttempts++;
        if (writeAttempts < 3)
        {
            File.WriteAllText(path, "incomplete");
            throw new IOException("Midlertidig skrivefeil.");
        }
        File.WriteAllText(path, "complete");
    }, CancellationToken.None);
    Check(actualAttempts.ToString(), "3", "Rapportskriving prøves på nytt maksimalt tre ganger.");
    Check(File.ReadAllText(retriedReport), "complete", "Rapporten flyttes først etter vellykket skriving.");
    Check(Directory.GetFiles(reportDirectory, "retry-report.xlsx.*.tmp").Length.ToString(), "0",
        "Midlertidige rapportfiler fjernes etter vellykket retry.");

    string failedReport = Path.Combine(reportDirectory, "failed-report.xlsx");
    int failedAttempts = 0;
    try
    {
        Rule14ReportFileManager.WriteReportWithRetry(failedReport, path =>
        {
            failedAttempts++;
            File.WriteAllText(path, "incomplete");
            throw new IOException("Vedvarende skrivefeil.");
        }, CancellationToken.None);
        throw new InvalidOperationException("Vedvarende skrivefeil skulle vært rapportert.");
    }
    catch (IOException exception) when (exception.Message.Contains("etter 3 forsøk", StringComparison.Ordinal))
    {
        checks++;
    }
    Check(failedAttempts.ToString(), "3", "Vedvarende I/O-feil stopper etter tre forsøk.");
    CheckCondition(!File.Exists(failedReport)
        && Directory.GetFiles(reportDirectory, "failed-report.xlsx.*.tmp").Length == 0,
        "Mislykket rapportskriving etterlater ingen delvis rapport eller midlertidig fil.");

    Check(Rule14ExceptionRules.GetWorkbookPath(tempDirectory),
        Path.Combine(tempDirectory, "config", "Mangler_rominformasjon.xlsx"),
        "Rule 14 henter kildearbeidsboken fra config-mappen.");
    string workbookPath = Path.Combine(tempDirectory, Rule14ExceptionRules.WorkbookFileName);
    using (var file = File.Create(workbookPath))
    using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
    {
        WriteEntry(archive, "xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Unntak\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        WriteEntry(archive, "xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
        WriteEntry(archive, "xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Alle familier som begynner med Gulvboks</t></is></c></row><row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>Alle familier som begynner med Strømskinne</t></is></c></row></sheetData></worksheet>");
    }

    List<Rule14ExceptionRule> rules = Rule14ExceptionRules.ReadWorkbookExceptions(workbookPath);
    Check(rules.Count.ToString(), "2", "Unntaksfanen leses fra XLSX.");
    Check(rules[1].FamilyPrefix, "Strømskinne", "Norske tegn bevares fra XLSX.");

    string reportPath = Path.Combine(tempDirectory, "rule14-layout.xlsx");
    string[] reportHeaders = { "Avvik", "ElementId", "Revit-kategori" };
    ExcelListReportWriter.Write(reportPath, new[]
    {
        new ExcelListReportWriter.WorksheetData("Mangler rominfo", reportHeaders,
            new List<string[]> { new[] { "blank verdi", "42", "Elektrisk utstyr" } },
            columnWidths: new Dictionary<string, double>
            {
                ["Avvik"] = 48,
                ["ElementId"] = 14,
                ["Revit-kategori"] = 24
            })
    });
    using (var reportFile = File.OpenRead(reportPath))
    using (var reportArchive = new ZipArchive(reportFile, ZipArchiveMode.Read))
    using (Stream worksheetStream = reportArchive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
    {
        XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument worksheet = XDocument.Load(worksheetStream);
        string[] actualHeaders = worksheet.Descendants(spreadsheet + "row").First()
            .Elements(spreadsheet + "c")
            .Select(cell => (string?)cell.Element(spreadsheet + "is")?.Element(spreadsheet + "t") ?? string.Empty)
            .ToArray();
        Check(string.Join("|", actualHeaders), "Avvik|ElementId|Revit-kategori",
            "Rapportens handlingskolonner står først.");
        string[] actualWidths = worksheet.Descendants(spreadsheet + "col")
            .Select(column => (string?)column.Attribute("width") ?? string.Empty)
            .ToArray();
        Check(string.Join("|", actualWidths), "48|14|24", "Rapportens kolonnebredder følger layouten.");
        Check((string?)worksheet.Descendants(spreadsheet + "autoFilter").Single().Attribute("ref"),
            "A1:C2", "Rapportfilteret dekker overskrifter og data.");
    }
}
finally
{
    Directory.Delete(tempDirectory, recursive: true);
}

Console.WriteLine("Rule14Runner: " + checks + " fokuserte kontroller bestått; ingen Revit-modell kjørt.");

static void WriteEntry(ZipArchive archive, string path, string content)
{
    using Stream stream = archive.CreateEntry(path).Open();
    using var writer = new StreamWriter(stream, Encoding.UTF8);
    writer.Write(content);
}