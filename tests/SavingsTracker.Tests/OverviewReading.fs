namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts

/// Reads the overview once it has followed what is stored. The overview is updated by messages, so a read
/// right after a commit may still show the account as it was.
module OverviewReading =
    let versionOf (account: Account) : int =
        match account with
        | Account.Current current -> current.Version
        | Account.Savings savings -> savings.Version

    /// The version of a current account, or None when there is no such account.
    let private currentAccountVersion (database: Query) (accountId: AccountId) : int option =
        database.querySingle (
            """select coalesce(ca_version.version, 1) as version
               from ca_cash left join ca_version on ca_version.account_id = ca_cash.account_id
               where ca_cash.account_id = @id""",
            [ "@id", AccountId.value accountId :> obj ]
        )
        |> Option.map (fun row -> unbox<int64> row.["version"] |> int)

    /// The version the module that owns the account has stored, or None for an account that was never
    /// created.
    let private storedVersion (database: Query) (accountId: AccountId) : int option =
        match Transactions.read database accountId with
        | 0, _ -> currentAccountVersion database accountId
        | version, _ -> Some version

    /// The account as the overview reports it at the version that is stored. Waits for that version, so
    /// it also proves that something did not change.
    let caughtUp (database: Query) (accountId: AccountId) : Account =
        Waiting.eventually (fun () ->
            let account =
                Overview.read database accountId
                |> Option.defaultWith (fun () -> failwithf "The overview does not know %s." (AccountId.value accountId))

            Assert.Equal(storedVersion database accountId, Some(versionOf account))
            account)

    /// Waits until the overview has followed what is stored for the account. An account that was never
    /// created has nothing to wait for.
    let waitFor (database: Query) (accountId: AccountId) : unit =
        if (storedVersion database accountId).IsSome then
            caughtUp database accountId |> ignore
