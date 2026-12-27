namespace SavingsTracker.Tests

open System
open SavingsTracker.Shared

/// The names of one scenario's accounts. Scenarios share a database, and a run may repeat in one process,
/// so each name a feature uses is stored with a suffix no other scenario has.
type AccountNames() =
    let suffix = Guid.NewGuid().ToString "N"
    let mutable storedNames: Map<string, string> = Map.empty

    /// The account a feature's name stands for in this scenario.
    member _.AccountOf(name: string) : AccountId =
        let accountId =
            AccountId.parse (sprintf "%s %s" name suffix) |> Result.defaultWith (fun reason -> failwith reason)

        storedNames <- storedNames |> Map.add name (AccountId.value accountId)
        accountId

    /// The name the scenario's account is stored under. A blank name stays blank.
    member this.Stored(name: string) : string =
        if String.IsNullOrWhiteSpace name then name else AccountId.value (this.AccountOf name)

    /// The text of a page as the scenario expects it, with the stored name of each account named so far.
    member _.InText(text: string) : string =
        storedNames |> Map.fold (fun (expected: string) name stored -> expected.Replace(name, stored)) text
