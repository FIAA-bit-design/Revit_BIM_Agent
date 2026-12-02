using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using Autodesk.Revit.DB;
using CW.Assistant.Extensions.Contracts;
using CW.Assistant.Extensions.Revit;
using CW.Assistant.Generated;
using Result = CW.Assistant.Extensions.Contracts.Result;

namespace Rule14Runner;

public class Rule14RunnerCommand : IRevitExtension<Rule14RunnerArgs>
{
    public IExtensionResult Run(IRevitExtensionContext context, Rule14RunnerArgs args, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(args);
            Validator.ValidateObject(args, new ValidationContext(args), true);
            cancellationToken.ThrowIfCancellationRequested();
            Document? document = context.UIApplication.ActiveUIDocument?.Document;
            if (document is null) return Result.Text.Failed($"Ingen aktiv Revit-modell i tilkoblet prosess PID {Environment.ProcessId}; Regel 14 ble ikke kjørt.");
            bool isStaModel = string.Equals(document.Title, Rule14MissingRoomInformationReport.StaModelTitle, StringComparison.Ordinal)
                && string.Equals(document.PathName, Rule14MissingRoomInformationReport.StaModelPath, StringComparison.Ordinal);
            if (!isStaModel)
            {
                string activeView = document.ActiveView?.Name ?? "<none>";
                return Result.Text.Failed(
                    $"Regel 14 støtter bare BAS FBU-modellen. Tilkoblet Revit PID {Environment.ProcessId} "
                    + $"viser '{document.Title}', sti '{document.PathName}', view '{activeView}'; rapporten ble ikke laget.");
            }

            string result = new Rule14MissingRoomInformationReport().Execute(document, args.WorkspaceRoot, cancellationToken);
            return Result.Text.Succeeded(result);
        }
        catch (OperationCanceledException)
        {
            return Result.Text.Failed("Regel 14 ble avbrutt før rapporten var ferdig.");
        }
        catch (Exception exception)
        {
            return Result.Text.Failed("Regel 14 feilet: " + exception);
        }
    }
}