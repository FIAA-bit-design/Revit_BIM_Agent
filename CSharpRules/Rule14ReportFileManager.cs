using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace CW.Assistant.Generated;

internal static class Rule14ReportFileManager
{
    private const string ReportPrefix = "Mangler_rominformasjon ";
    private const string TimestampFormat = "yyyyMMdd_HHmmss_fff";
    private const int MaximumIoAttempts = 3;
    private const int RetryDelayMilliseconds = 250;

    internal static string? DeleteMostRecentReport(string reportDirectory)
    {
        string? mostRecentPath = null;
        DateTime mostRecentTimestamp = DateTime.MinValue;

        foreach (string path in Directory.EnumerateFiles(
            reportDirectory, ReportPrefix + "*.xlsx", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileNameWithoutExtension(path);
            if (!fileName.StartsWith(ReportPrefix, StringComparison.Ordinal)
                || !DateTime.TryParseExact(fileName.Substring(ReportPrefix.Length), TimestampFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime timestamp))
                continue;

            if (timestamp <= mostRecentTimestamp) continue;
            mostRecentPath = path;
            mostRecentTimestamp = timestamp;
        }

        if (mostRecentPath is null) return null;
        File.Delete(mostRecentPath);
        return mostRecentPath;
    }

    internal static int WriteReportWithRetry(
        string reportPath,
        Action<string> writeReport,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writeReport);

        for (int attempt = 1; attempt <= MaximumIoAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string temporaryPath = reportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                writeReport(temporaryPath);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, reportPath);
                return attempt;
            }
            catch (IOException exception)
            {
                DeleteTemporaryFile(temporaryPath);
                if (attempt == MaximumIoAttempts)
                    throw new IOException(
                        "Regel 14 kunne ikke skrive Excel-rapporten etter "
                        + MaximumIoAttempts.ToString(CultureInfo.InvariantCulture) + " forsøk.",
                        exception);

                Thread.Sleep(RetryDelayMilliseconds);
            }
            catch
            {
                DeleteTemporaryFile(temporaryPath);
                throw;
            }
        }

        throw new InvalidOperationException("Rapportskrivingen ble avsluttet uten resultat.");
    }

    private static void DeleteTemporaryFile(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
