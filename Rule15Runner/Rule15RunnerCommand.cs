using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using Autodesk.Revit.DB;
using CW.Assistant.Extensions.Contracts;
using CW.Assistant.Extensions.Revit;
using CW.Assistant.Generated;
using Result = CW.Assistant.Extensions.Contracts.Result;

namespace Rule15Runner;

public class Rule15RunnerCommand : IRevitExtension<Rule15RunnerArgs>
{
    public IExtensionResult Run(IRevitExtensionContext context, Rule15RunnerArgs args, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(args);
            Validator.ValidateObject(args, new ValidationContext(args), true);
            cancellationToken.ThrowIfCancellationRequested();
            Document? document = context.UIApplication.ActiveUIDocument?.Document;
            if (document is null) return Result.Text.Failed($"Ingen aktiv Revit-modell i tilkoblet prosess PID {Environment.ProcessId}; Regel 15 ble ikke kjørt.");
            bool isStaModel = string.Equals(document.Title, Rule15K5BFamilyReport.StaModelTitle, StringComparison.Ordinal)
                && string.Equals(document.PathName, Rule15K5BFamilyReport.StaModelPath, StringComparison.Ordinal);
            if (!isStaModel)
                return Result.Text.Failed(
                    $"Regel 15 støtter bare BAS FBU-modellen. Tilkoblet Revit PID {Environment.ProcessId} "
                    + $"viser '{document.Title}', sti '{document.PathName}'; rapporten ble ikke laget.");

            return Result.Text.Succeeded(new Rule15K5BFamilyReport().Execute(document, args.WorkspaceRoot, cancellationToken));
        }
        catch (OperationCanceledException)
        {
            return Result.Text.Failed("Regel 15 ble avbrutt før rapporten var ferdig.");
        }
        catch (Exception exception)
        {
            return Result.Text.Failed("Regel 15 feilet: " + exception);
        }
    }
}
