#nullable enable
using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CW.Assistant.Generated;

public static class DrofusRouteQueueReport
{
    private static readonly Regex TimestampedReportName = new(
        @"^FBU STA strekk ko \d{8}_\d{6}_\d{7}\.xlsx$", RegexOptions.CultureInvariant);

    private static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    public static void Write(DrofusRouteQueue queue, string queuePath, string path,
        IReadOnlyDictionary<string, string> connectionTypes, bool overwriteExisting = false)
    {
        DrofusRouteQueueStore.Validate(queue);
        ArgumentNullException.ThrowIfNull(connectionTypes);
        var rows = new List<string[]>();
        foreach (DrofusQueuedRoute route in queue.Routes)
        {
            if (!connectionTypes.TryGetValue(route.Route, out string? connectionType)
                || string.IsNullOrWhiteSpace(connectionType))
                throw new InvalidDataException("Mangler tilkoblingsgrunnlag for " + route.Route + ".");
            string representativeElementId = route.Members
                .Single(member => member.UniqueId == route.RepresentativeUniqueId).ElementId.ToString();
            string registeredAt = route.RegisteredAt.ToString("O");
            string lastUpdatedAt = (route.LastUpdatedAt ?? route.RegisteredAt).ToString("O");
            foreach (DrofusQueuedMember member in route.Members)
            {
                rows.Add(new[] {
                    route.Route, route.Status, connectionType, route.Detail, registeredAt, lastUpdatedAt, route.RepresentativeUniqueId,
                    representativeElementId, member.ElementId.ToString(), member.UniqueId,
                    member.UniqueId == route.RepresentativeUniqueId ? "Representant" : member.IsFitting ? "Fitting" : "Segment",
                    member.TypeName, member.DeliveryPackage, F(member.WidthMm), F(member.HeightMm),
                    member.OccurrenceId.ToString(), member.Mark, member.Sequence, member.RoomNumber,
                    route.SelectionReason, queue.ModelPath, queue.ViewUniqueId
                });
            }
        }
        ExcelListReportWriter.Write(path, new[] {
            new ExcelListReportWriter.WorksheetData("Les meg", new[] { "Tema", "Beskrivelse" }, new List<string[]> {
                new[] { "Autoritet", queuePath + " er medlemskø. Denne felles Excel-listen regenereres fra køen og er ikke redigeringsgrunnlag." },
                new[] { "Tilkoblingsgrunnlag", "Fysisk connector betyr at alle gruppemedlemmer er forbundet via støttede End-connectors. Manuelt definert i kø betyr at den brukerbekreftede køgruppen definerer strekket uten en komplett fysisk connector-kjede. Enkeltmedlem og Uavklart vises separat. Excel-listen er en avledet visning; ingen ny JSON-kilde opprettes." },
                new[] { "Pending", "Registrering grupperer per merkestreng på tvers av leveransepakker. Ingen viewendring for ApplyBatch." },
                new[] { "Applied", "Viewskjuling er utfort; dette betyr ikke at merke/sekvens/rominfo er komplette." },
                new[] { "Snapshot", "Merke og romnummer er fra registrering, ikke live-verdier eller direkte dRofus-kontroll." },
                new[] { "Notater", "Felleslisten oppdateres fra køen etter hver vellykket Rule12Runner-kommando. Hvert kømedlem har egen rad, inkludert fittings. Ikke lagre manuelle medlemskapsendringer her." } }),
            new ExcelListReportWriter.WorksheetData("Segmenter", new[] { "Strekk", "Status", "Tilkoblingsgrunnlag", "Detalj", "Registrert", "Sist oppdatert",
                "RepresentativeUniqueId", "RepresentantId", "ElementId", "UniqueId", "Rolle", "Typenavn", "Leveransepakke",
                "Bredde mm",
                "Hoyde mm", "OccurrenceId", "Merkestreng ved registrering", "Sekvens ved registrering",
                "Romnummer ved registrering", "Valggrunnlag", "Modellsti", "ViewUniqueId" }, rows) }, overwriteExisting);
    }

    public static IReadOnlyList<string> DeleteTimestampedQueueReports(string reportsDirectory, string currentReportPath)
    {
        string currentPath = Path.GetFullPath(currentReportPath);
        var deleted = new List<string>();
        if (!Directory.Exists(reportsDirectory)) return deleted;
        foreach (string candidate in Directory.EnumerateFiles(reportsDirectory, "FBU STA strekk ko *.xlsx"))
        {
            if (string.Equals(Path.GetFullPath(candidate), currentPath, StringComparison.OrdinalIgnoreCase)
                || !TimestampedReportName.IsMatch(Path.GetFileName(candidate))) continue;
            File.Delete(candidate);
            deleted.Add(candidate);
        }
        return deleted;
    }
}

