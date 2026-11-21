using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using SavingsTracker.Avanza.Import;

namespace SavingsTracker.Web;

/// <summary>
/// Carries the outcome of the last import from the POST endpoint to the page that renders it.
/// The endpoint stores and the page takes, so an outcome is shown exactly once.
/// </summary>
public sealed class ImportOutcomeStore
{
    private readonly Lock gate = new();
    private FSharpResult<int, FSharpList<ImportError>>? pending;

    /// <summary>Records the outcome of an import, replacing one not yet shown.</summary>
    public void Set(FSharpResult<int, FSharpList<ImportError>> result)
    {
        lock (gate)
        {
            pending = result;
        }
    }

    /// <summary>Takes the pending outcome, leaving none for the next page view.</summary>
    public FSharpResult<int, FSharpList<ImportError>>? Take()
    {
        lock (gate)
        {
            var taken = pending;
            pending = null;
            return taken;
        }
    }
}