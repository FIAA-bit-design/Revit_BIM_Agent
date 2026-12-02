#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace CW.Assistant.Generated
{
    internal sealed class GeneratedAction
    {
        private const string ScriptVersion = "0.0.7";
        private const string LogPath = @"D:\Revit\Python\Revit_BIM_Agent\logs\history\Rule06_CleanMekConnectionPoints.log";
        private const string Marker = "";
        private static readonly string[] ServiceFrequencyFamilyMarkers =
        {
            "Servicebryter",
            "Frekvensomformer",
            "Frekvensbryter"
        };

        private sealed class WorksetCheckoutDialogHandler
        {
            private const string TriggerMessage = "trying to check out a large number of elements";
            private readonly Action<string> log;

            internal int HandledCount { get; private set; }

            internal WorksetCheckoutDialogHandler(Action<string> log) => this.log = log;

            internal void HandleDialogBoxShowing(object? sender, DialogBoxShowingEventArgs eventArgs)
            {
                if (eventArgs is not TaskDialogShowingEventArgs taskDialog) return;
                string message = taskDialog.Message ?? string.Empty;
                string normalizedMessage = new string(message.Where(char.IsLetterOrDigit).ToArray());
                string normalizedTrigger = new string(TriggerMessage.Where(char.IsLetterOrDigit).ToArray());
                if (normalizedMessage.IndexOf(normalizedTrigger, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    if (normalizedMessage.IndexOf("checkout", StringComparison.OrdinalIgnoreCase) >= 0
                        && normalizedMessage.IndexOf("workset", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        log("WORKSHARING-DIAGNOSTIK: ikke-gjenkjent checkout-dialog: " + message.Substring(0, Math.Min(500, message.Length)).Replace("\r", " ").Replace("\n", " "));
                    }
                    return;
                }

                log("WORKSHARING-DIAGNOSTIK: gjenkjent dialog: " + message.Substring(0, Math.Min(500, message.Length)).Replace("\r", " ").Replace("\n", " "));
                try
                {
                    if (eventArgs.OverrideResult((int)TaskDialogResult.CommandLink1))
                    {
                        HandledCount++;
                        log("WORKSHARING: Revit godtok Check Out Worksets.");
                    }
                    else log("WORKSHARING-BLOKKERING: Revit godtok ikke Check Out Worksets.");
                }
                catch (Exception exception)
                {
                    log("WORKSHARING-BLOKKERING: kunne ikke velge Check Out Worksets: " + exception.Message);
                }
            }
        }

        private sealed class PendingWrite
        {
            internal Element Element { get; }
            internal Parameter Parameter { get; }
            internal string ParameterName { get; }
            internal string Value { get; }

            internal PendingWrite(Element element, Parameter parameter, string parameterName, string value)
            {
                Element = element;
                Parameter = parameter;
                ParameterName = parameterName;
                Value = value;
            }
        }

        public string Execute(UIApplication uiApplication, Document? activeDocument, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activeDocument is null)
            {
                return "FEIL: Ingen aktiv Revit-modell. Regel 6 stoppet før elementlesing.";
            }

            var log = new List<string>
            {
                string.Format(CultureInfo.InvariantCulture, "=== Regel 6 v{0} | {1:O} | {2} ===", ScriptVersion, DateTime.Now, activeDocument.Title)
            };
            var targets = new Dictionary<long, FamilyInstance>();
            BuiltInCategory[] categories = { BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_CommunicationDevices };
            foreach (BuiltInCategory category in categories)
            {
                foreach (FamilyInstance instance in new FilteredElementCollector(activeDocument)
                    .OfCategory(category)
                    .WhereElementIsNotElementType()
                    .OfType<FamilyInstance>())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsTargetFamilyName(GetFamilyName(instance)))
                    {
                        targets[instance.Id.Value] = instance;
                    }
                }
            }

            var writes = new List<PendingWrite>();
            int withCircuitNumber = 0;
            int withoutCircuitNumber = 0;
            int serviceFrequencyTargets = 0;
            int updatedConnected = 0;
            int updatedBelongsTo = 0;
            int updatedBuildingSystems = 0;
            int updatedPhysicalMark = 0;
            int skippedPhysicalMark = 0;
            int missingParameters = 0;
            int invalidParameters = 0;
            int readOnlyParameters = 0;
            int setFailures = 0;

            foreach (FamilyInstance instance in targets.Values.OrderBy(item => item.Id.Value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string familyName = GetFamilyName(instance);
                if (IsServiceFrequencyFamilyName(familyName))
                {
                    serviceFrequencyTargets++;
                    AddWrite(instance, "FOB_TilhorerObjekt", string.Empty, writes, log,
                        ref missingParameters, ref invalidParameters, ref readOnlyParameters, ref setFailures,
                        trimCurrent: false);
                    AddKeepRjbSegments(instance, "PGF_RIE_Bygg_VVSsystemer", writes, log,
                        ref missingParameters, ref invalidParameters, ref readOnlyParameters);
                    continue;
                }

                string circuitNumber = GetParameterText(instance, "Circuit Number", log, ref missingParameters, ref invalidParameters);
                string mcCircuitNumber = GetParameterText(instance, "MC Circuit Number", log, ref missingParameters, ref invalidParameters);
                string panelName = GetParameterText(instance, "Panel", log, ref missingParameters, ref invalidParameters);
                bool hasCircuitNumber = !string.IsNullOrWhiteSpace(circuitNumber);
                string connectedValue = hasCircuitNumber ? panelName + "-" + mcCircuitNumber : "--";
                string belongsToValue = Marker;

                if (hasCircuitNumber) withCircuitNumber++;
                else withoutCircuitNumber++;

                AddWrite(instance, "PGF_RIE_Tilkoblet", connectedValue, writes, log,
                    ref missingParameters, ref invalidParameters, ref readOnlyParameters, ref setFailures);
                AddWrite(instance, "FOB_TilhorerObjekt", belongsToValue, writes, log,
                    ref missingParameters, ref invalidParameters, ref readOnlyParameters, ref setFailures);
                AddKeepRjbSegments(instance, "PGF_RIE_Bygg_VVSsystemer", writes, log,
                    ref missingParameters, ref invalidParameters, ref readOnlyParameters);

                if (IsPhysicalMarkExempt(familyName))
                {
                    skippedPhysicalMark++;
                }
                else
                {
                    AddMarkerIfDifferent(instance, "FOB_FysiskMerke", writes, log,
                        ref missingParameters, ref invalidParameters, ref readOnlyParameters, ref setFailures);
                }
            }

            if (writes.Count > 0)
            {
                var dialogHandler = new WorksetCheckoutDialogHandler(log.Add);
                uiApplication.DialogBoxShowing += dialogHandler.HandleDialogBoxShowing;
                try
                {
                    using (var transaction = new Transaction(activeDocument, "Vask koblingspunkter MEK"))
                    {
                        TransactionStatus startStatus = transaction.Start();
                        if (startStatus != TransactionStatus.Started)
                        {
                            log.Add("TRANSAKSJONSFEIL: transaksjonen startet ikke (" + startStatus + ").");
                            return SaveAndReturn(log, "Regel 6 v" + ScriptVersion + ": transaksjonen startet ikke; ingen endringer utført.");
                        }

                        try
                        {
                            foreach (PendingWrite write in writes)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                try
                                {
                                    if (write.Parameter.Set(write.Value))
                                    {
                                        switch (write.ParameterName)
                                        {
                                            case "PGF_RIE_Tilkoblet": updatedConnected++; break;
                                            case "FOB_TilhorerObjekt": updatedBelongsTo++; break;
                                            case "PGF_RIE_Bygg_VVSsystemer": updatedBuildingSystems++; break;
                                            case "FOB_FysiskMerke": updatedPhysicalMark++; break;
                                        }
                                        log.Add(string.Format(CultureInfo.InvariantCulture, "OPPDATERT ElementId {0}: {1}='{2}'.", write.Element.Id.Value, write.ParameterName, write.Value));
                                    }
                                    else
                                    {
                                        setFailures++;
                                        log.Add(string.Format(CultureInfo.InvariantCulture, "SKRIVEFEIL ElementId {0}: Parameter.Set returnerte false for {1}.", write.Element.Id.Value, write.ParameterName));
                                    }
                                }
                                catch (Exception exception)
                                {
                                    setFailures++;
                                    log.Add(string.Format(CultureInfo.InvariantCulture, "SKRIVEFEIL ElementId {0}: {1}: {2}.", write.Element.Id.Value, write.ParameterName, exception.Message));
                                }
                            }

                            TransactionStatus commitStatus = transaction.Commit();
                            if (commitStatus != TransactionStatus.Committed)
                            {
                                if (transaction.GetStatus() == TransactionStatus.Started)
                                {
                                    transaction.RollBack();
                                }
                                log.Add("TRANSAKSJONSFEIL: commit-status " + commitStatus + ".");
                                return SaveAndReturn(log, "Regel 6 v" + ScriptVersion + ": transaksjonen ble ikke committed (" + commitStatus + ").");
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            if (transaction.GetStatus() == TransactionStatus.Started)
                            {
                                TransactionStatus rollbackStatus = transaction.RollBack();
                                if (rollbackStatus != TransactionStatus.RolledBack)
                                {
                                    log.Add("TRANSAKSJONSFEIL: avbrudd ga rollback-status " + rollbackStatus + ".");
                                }
                            }
                            throw;
                        }
                    }
                }
                finally { uiApplication.DialogBoxShowing -= dialogHandler.HandleDialogBoxShowing; }
            }

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "Regel 6 v{0}: behandlet {1}; med Circuit Number {2}; uten Circuit Number {3}; service-/frekvensfamilier {4}; oppdatert PGF_RIE_Tilkoblet {5}; FOB_TilhorerObjekt {6}; PGF_RIE_Bygg_VVSsystemer {7}; FOB_FysiskMerke {8}; fysisk merke unntatt {9}; manglende parametere {10}; feil lagringstype/duplikat {11}; skrivebeskyttede {12}; skrivefeil {13}.",
                ScriptVersion,
                targets.Count,
                withCircuitNumber,
                withoutCircuitNumber,
                serviceFrequencyTargets,
                updatedConnected,
                updatedBelongsTo,
                updatedBuildingSystems,
                updatedPhysicalMark,
                skippedPhysicalMark,
                missingParameters,
                invalidParameters,
                readOnlyParameters,
                setFailures);
            log.Insert(1, summary);
            return SaveAndReturn(log, summary);
        }

        private static bool IsTargetFamilyName(string familyName)
        {
            return familyName.StartsWith("Koblingspunkt", StringComparison.OrdinalIgnoreCase)
                || IsServiceFrequencyFamilyName(familyName);
        }

        private static bool IsServiceFrequencyFamilyName(string familyName)
        {
            return ServiceFrequencyFamilyMarkers.Any(marker =>
                familyName.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void AddKeepRjbSegments(
            FamilyInstance element,
            string parameterName,
            List<PendingWrite> writes,
            List<string> log,
            ref int missing,
            ref int invalid,
            ref int readOnly)
        {
            if (!TryGetSingleInstanceParameter(element, parameterName, out Parameter? parameter, out string issue)
                || parameter is null)
            {
                missing++;
                log.Add(FormatIssue(element.Id.Value, parameterName, issue));
                return;
            }
            if (parameter.StorageType != StorageType.String)
            {
                invalid++;
                log.Add(FormatIssue(element.Id.Value, parameterName, "parameteren har ikke lagringstypen String"));
                return;
            }

            string current = parameter.AsString() ?? string.Empty;
            string target = string.Join("; ", current.Split(';')
                .Select(part => part.Trim())
                .Where(part => part.IndexOf("RJB", StringComparison.OrdinalIgnoreCase) >= 0));
            if (string.Equals(current, target, StringComparison.Ordinal))
            {
                return;
            }
            if (parameter.IsReadOnly)
            {
                readOnly++;
                log.Add(FormatIssue(element.Id.Value, parameterName, "parameteren er skrivebeskyttet"));
                return;
            }

            writes.Add(new PendingWrite(element, parameter, parameterName, target));
        }

        private static void AddMarkerIfDifferent(
            FamilyInstance element,
            string parameterName,
            List<PendingWrite> writes,
            List<string> log,
            ref int missing,
            ref int invalid,
            ref int readOnly,
            ref int setFailures)
        {
            AddWrite(element, parameterName, Marker, writes, log, ref missing, ref invalid, ref readOnly, ref setFailures);
        }

        private static void AddWrite(
            FamilyInstance element,
            string parameterName,
            string value,
            List<PendingWrite> writes,
            List<string> log,
            ref int missing,
            ref int invalid,
            ref int readOnly,
            ref int setFailures,
            bool trimCurrent = true)
        {
            if (!TryGetSingleInstanceParameter(element, parameterName, out Parameter? parameter, out string issue)
                || parameter is null)
            {
                missing++;
                log.Add(FormatIssue(element.Id.Value, parameterName, issue));
                return;
            }
            if (parameter.StorageType != StorageType.String)
            {
                invalid++;
                log.Add(FormatIssue(element.Id.Value, parameterName, "parameteren har ikke lagringstypen String"));
                return;
            }

            string current = parameter.AsString() ?? string.Empty;
            if (trimCurrent)
            {
                current = current.Trim();
            }
            if (string.Equals(current, value, StringComparison.Ordinal))
            {
                return;
            }
            if (parameter.IsReadOnly)
            {
                readOnly++;
                log.Add(FormatIssue(element.Id.Value, parameterName, "parameteren er skrivebeskyttet"));
                return;
            }

            writes.Add(new PendingWrite(element, parameter, parameterName, value));
        }

        private static string GetParameterText(
            FamilyInstance element,
            string parameterName,
            List<string> log,
            ref int missing,
            ref int invalid)
        {
            if (!TryGetSingleInstanceParameter(element, parameterName, out Parameter? parameter, out string issue)
                || parameter is null)
            {
                missing++;
                log.Add(FormatIssue(element.Id.Value, parameterName, issue));
                return string.Empty;
            }
            if (parameter.StorageType == StorageType.String)
            {
                return (parameter.AsString() ?? string.Empty).Trim();
            }

            string value = (parameter.AsValueString() ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                invalid++;
                log.Add(FormatIssue(element.Id.Value, parameterName, "parameteren kan ikke leses som tekst"));
            }
            return value;
        }

        private static bool TryGetSingleInstanceParameter(Element element, string name, out Parameter? parameter, out string issue)
        {
            IList<Parameter> matches = element.GetParameters(name);
            if (matches.Count == 0)
            {
                parameter = null;
                issue = "instansparameteren mangler";
                return false;
            }
            if (matches.Count != 1)
            {
                parameter = null;
                issue = "flere instansparametere med samme navn";
                return false;
            }

            parameter = matches[0];
            issue = string.Empty;
            return true;
        }

        private static string GetFamilyName(FamilyInstance instance)
        {
            try
            {
                return instance.Symbol?.Family?.Name ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsPhysicalMarkExempt(string familyName)
        {
            return string.Equals(familyName, "servicebryter", StringComparison.OrdinalIgnoreCase)
                || string.Equals(familyName, "frekvensomformer", StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatIssue(long elementId, string parameterName, string reason)
        {
            return string.Format(CultureInfo.InvariantCulture, "UAVKLART ElementId {0}: {1}; årsak: {2}.", elementId, parameterName, reason);
        }

        private static string SaveAndReturn(List<string> log, string result)
        {
            string reportResult;
            try
            {
                string reportDirectory = Path.Combine(Path.GetDirectoryName(LogPath)!, "..", "reports");
                Directory.CreateDirectory(reportDirectory);
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                string reportPath = Path.Combine(reportDirectory, "Rule06_CleanMekConnectionPoints " + timestamp + ".txt");
                File.WriteAllLines(reportPath, log, new UTF8Encoding(false));
                reportResult = "Rapport: " + reportPath;
            }
            catch (Exception exception) { reportResult = "Rapport kunne ikke skrives: " + exception.Message; }
            try
            {
                File.AppendAllText(LogPath, string.Join(Environment.NewLine, log) + Environment.NewLine, new UTF8Encoding(false));
                return result + " " + reportResult + " Logg: " + LogPath;
            }
            catch (Exception exception)
            {
                return result + " " + reportResult + " Logg kunne ikke skrives: " + exception.Message;
            }
        }
    }
}