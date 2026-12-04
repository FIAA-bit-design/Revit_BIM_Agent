using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using Autodesk.Revit.DB;
using CW.Assistant.Extensions.Contracts;
using CW.Assistant.Extensions.Revit;
using CW.Assistant.Generated;
using Result = CW.Assistant.Extensions.Contracts.Result;

namespace Rule17Runner;

public class Rule17RunnerCommand : IRevitExtension<Rule17RunnerArgs>
{
    public IExtensionResult Run(IRevitExtensionContext context, Rule17RunnerArgs args, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(args);
            Validator.ValidateObject(args, new ValidationContext(args), true);
            cancellationToken.ThrowIfCancellationRequested();
            Document? document = context.UIApplication.ActiveUIDocument?.Document;
            if (document is null)
                return Result.Text.Failed($"Ingen aktiv Revit-modell i tilkoblet prosess PID {Environment.ProcessId}; Regel 17 ble ikke kjørt.");
            if (!string.Equals(document.Title, "U_F_BAS_FBU_RIE_XXX", StringComparison.Ordinal)
                || !string.Equals(document.PathName, "Autodesk Docs://Fornebubanen/U_F_BAS_FBU_RIE_XXX.rvt", StringComparison.Ordinal))
            {
                return Result.Text.Failed(
                    $"Regel 17 støtter bare BAS FBU-modellen. Tilkoblet Revit PID {Environment.ProcessId} "
                    + $"viser '{document.Title}', sti '{document.PathName}'; ingen endring ble utført.");
            }

            string result = args.Action switch
            {
                "FillMissingRoomInformation" => new Rule17FillConduitFittingRoomInformation().Run(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                "ResetUnlistedOccurrenceIds" => new Rule17ResetUnlistedConduitOccurrenceIds().Run(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                "RegisterAndColor" => new Rule17RegisterConduitRun().Run(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                "ColorActiveView" => new Rule17RegisterConduitRun().ColorActiveView(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                "SyncRegisteredRoutes" => new Rule17RegisterConduitRun().SyncRegisteredRoutes(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                "SyncPhysicalMark" => new Rule17RegisterConduitRun().SyncPhysicalMark(
                    context.UIApplication, document, cancellationToken, apply: !args.PreviewOnly,
                    workspaceRoot: args.WorkspaceRoot),
                _ => throw new ValidationException("Ukjent Regel 17-handling: " + args.Action)
            };
            return result.StartsWith("Regel 17 FEIL", StringComparison.Ordinal)
                ? Result.Text.Failed(result)
                : Result.Text.Succeeded(result);
        }
        catch (OperationCanceledException)
        {
            return Result.Text.Failed("Regel 17 ble avbrutt.");
        }
        catch (Exception exception)
        {
            return Result.Text.Failed("Regel 17 feilet: " + exception);
        }
    }
}
