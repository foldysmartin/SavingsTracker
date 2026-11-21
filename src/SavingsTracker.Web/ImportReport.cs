using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using SavingsTracker.Avanza.Import;

namespace SavingsTracker.Web;

/// <summary>
/// How an import turned out, in the shape the page renders. The F# result is translated once,
/// here, so the markup never pattern-matches an F# union.
/// </summary>
public sealed record ImportReport(bool Succeeded, int Inserted, IReadOnlyList<string> Failures)
{
    /// <summary>Translates an import result into what the page renders.</summary>
    public static ImportReport From(FSharpResult<int, FSharpList<ImportError>> result) =>
        result.IsOk
            ? new ImportReport(true, result.ResultValue, Array.Empty<string>())
            : new ImportReport(false, 0, ToFailures(result.ErrorValue));

    private static IReadOnlyList<string> ToFailures(FSharpList<ImportError> errors)
    {
        var messages = new List<string>();

        foreach (var error in errors)
        {
            messages.Add(
                error switch
                {
                    ImportError.ParseFailed failed =>
                        string.Join(
                            ", ",
                            failed.Item.Select(parseError => $"rad {parseError.Line}: {parseError.Reason}")),
                    ImportError.UnattachableAdr adr =>
                        $"ADR-avgift utan utdelning för {Shared.IsinModule.value(adr.isin)} den {adr.date:yyyy-MM-dd}",
                    ImportError.RedemptionDisagreement disagreement =>
                        $"Inlösen stämmer inte för {Shared.IsinModule.value(disagreement.isin)}"
                        + $" den {disagreement.date:yyyy-MM-dd} ({disagreement.field})",
                    ImportError.CurrencyMismatch _ => "Valutorna stämmer inte överens",
                    ImportError.VersionConflict conflict =>
                        $"Importen krockade med en annan ändring ({conflict.expected} mot {conflict.actual})",
                    ImportError.Storage storage => storage.Item,
                    _ => "Okänt fel",
                });
        }

        return messages;
    }
}
