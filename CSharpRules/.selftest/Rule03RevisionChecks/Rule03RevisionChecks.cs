#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace CW.Assistant.Generated
{
    public static class Rule03RevisionChecks
    {
        public static string Run()
        {
            MethodInfo electricalSystemMark = GetMethod("TryRemoveElectricalSystemMarkEntries");
            var electricalSystemMarkCases = new (string Value, bool Changed, string Expected)[]
            {
                ("", false, ""),
                (" \t ", false, " \t "),
                ("FBU0-423-TAV-002:189", false, "FBU0-423-TAV-002:189"),
                ("FBU0-423-TAV-002:000189", false, "FBU0-423-TAV-002:000189"),
                ("FBU0-423-TAV-002:190", true, ""),
                ("FBU0-423-TAV-002:000190", true, ""),
                ("FBU0-423-TAV-002:198", true, ""),
                ("FBU0-423-TAV-002:199", true, ""),
                ("FBU0-423-TAV-002:000199", true, ""),
                ("FBU0-423-TAV-002:200", false, "FBU0-423-TAV-002:200"),
                ("FBU0-423-TAV-002:999999999999999999999", false, "FBU0-423-TAV-002:999999999999999999999"),
                ("FBU0-423-TAV-002:bad", false, "FBU0-423-TAV-002:bad"),
                ("FBU0-423-TAV-002:190 ", true, ""),
                ("FBU0-423-TAV-002:190:198", true, ""),
                ("FBU0-423-TAV-002:198 ; FBU0-423-TAV-002:016 ; FBU0-440-NSF-008:605", true,
                    "FBU0-423-TAV-002:016 ; FBU0-440-NSF-008:605"),
                ("FBU0-423-TAV-002:189 ; FBU0-423-TAV-002:190 ; FBU0-423-TAV-002:199 ; FBU0-423-TAV-002:200", true,
                    "FBU0-423-TAV-002:189 ; FBU0-423-TAV-002:200")
            };
            foreach (var test in electricalSystemMarkCases)
            {
                object?[] arguments = { test.Value, null };
                bool changed = (bool)electricalSystemMark.Invoke(null, arguments)!;
                string actual = (string)arguments[1]!;
                Require(changed == test.Changed && actual == test.Expected,
                    "Incorrect PGF_RIE_Elkraftsystemer suffix handling for '" + test.Value + "'.");
            }

            MethodInfo missing = GetMethod("IsMissingRevisionValue");
            var cases = new (string Value, bool Missing)[]
            {
                ("", true), (" ", true), ("\t\r\n", true), ("--", true), (" -- ", true),
                ("2026.10.15", false), ("FIAA", false), ("03B", false),
                ("any filled text", false), ("-", false), ("---", false), (" 03B ", false)
            };
            foreach (var test in cases)
            {
                bool actual = (bool)missing.Invoke(null, new object[] { test.Value })!;
                Require(actual == test.Missing, "Incorrect completeness result for '" + test.Value + "'.");
            }

            MethodInfo connectionPoint = GetMethod("IsConnectionPointCategoryAndFamily");
            var connectionPointCases = new (long CategoryId, string FamilyName, bool IsConnectionPoint)[]
            {
                ((long)BuiltInCategory.OST_ElectricalFixtures, "Koblingspunkt - El", true),
                ((long)BuiltInCategory.OST_CommunicationDevices, "koblingspunkt Data", true),
                ((long)BuiltInCategory.OST_ElectricalEquipment, "Koblingspunkt - El", false),
                ((long)BuiltInCategory.OST_ElectricalFixtures, "Connection point", false)
            };
            foreach (var test in connectionPointCases)
            {
                bool actual = (bool)connectionPoint.Invoke(null, new object[] { test.CategoryId, test.FamilyName })!;
                Require(actual == test.IsConnectionPoint, "Incorrect connection-point classification for '" + test.FamilyName + "'.");
            }

            MethodInfo report = GetMethod("ToExcelReportRow");
            var context = new Dictionary<long, (string FamilyName, string MarkString)>
            {
                [123] = ("Family", "Mark")
            };
            string[] row = (string[])report.Invoke(null, new object[]
            {
                "REVISJONSAVVIK ElementId 123, pakke 'LPE''161', FOB_Revisjonsdato = ' -- ': verdien '--' er ikke gyldig.",
                context
            })!;
            Require(row.SequenceEqual(new[]
            {
                "Revisjonsavvik", "123", "Family", "Mark", "FOB_Revisjonsdato", " -- ",
                "Pakke 'LPE'161'; verdien '--' er ikke gyldig"
            }), "Revision report columns or escaped values are incorrect.");

            row = (string[])report.Invoke(null, new object[]
            {
                "REVISJONSAVVIK ElementId 123, pakke '', PGF_Revisjonsign = '': mangler.",
                context
            })!;
            Require(row.Length == 7 && row[0] == "Revisjonsavvik" && row[4] == "PGF_Revisjonsign"
                && row[5] == "" && row[6] == "Pakke ''; mangler", "Missing instance parameter is not reported.");

            row = (string[])report.Invoke(null, new object[]
            {
                "OPPDATERT ElementId 123, FOB_Status = 'S4' (statusregel).", context
            })!;
            Require(row.Length == 7 && row[0] == "Oppdatert" && row[4] == "FOB_Status"
                && row[5] == "S4", "Existing update report behavior changed.");

            MethodInfo approval = GetMethod("RequireApprovedDrofusMetadata");
            var metadata = new Dictionary<string, string>
            {
                ["SchemaVersion"] = "1", ["ModelPath"] = "model", ["Status"] = "Approved"
            };
            approval.Invoke(null, new object[] { metadata, "model" });
            foreach (var invalid in new[] { ("Status", "Pending"), ("SchemaVersion", "2"), ("ModelPath", "other") })
            {
                var candidate = new Dictionary<string, string>(metadata) { [invalid.Item1] = invalid.Item2 };
                bool blocked = false;
                try { approval.Invoke(null, new object[] { candidate, "model" }); }
                catch (TargetInvocationException exception) when (exception.InnerException is InvalidDataException) { blocked = true; }
                Require(blocked, "Unsafe dRofus metadata was accepted: " + invalid.Item1);
            }
            MethodInfo sheetReader = GetMethod("ReadDrofusSheet");
            var referenceMetadata = (List<Dictionary<string, string>>)sheetReader.Invoke(null, new object[] { "Metadata" })!;
            Require(referenceMetadata.Any(r => r["Key"] == "SchemaVersion" && r["Value"] == "1"), "Reference metadata schema was not read.");
            foreach (string sheetName in new[] { "Forekomster", "Segmenter", "Uavklart" })
            {
                var referenceRows = (List<Dictionary<string, string>>)sheetReader.Invoke(null, new object[] { sheetName })!;
                Require(referenceRows.All(r => r.ContainsKey("UniqueId") && r.ContainsKey("ExpectedOccurrenceId")), "Reference headers were not read: " + sheetName);
            }
            return "Passed: 12 revision-value cases, 4 connection-point cases, 3 report-shape cases, 4 reference-approval cases and 4 Excel-sheet checks.";
        }

        private static MethodInfo GetMethod(string name)
        {
            return typeof(GeneratedAction).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("Missing method " + name + ".");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
