namespace SavingsTracker.Web

open System
open SavingsTracker.Shared

/// The addresses an account's pages and forms use, and the title people read it by.
module AccountAddress =
    /// The account a route names, or why the route names none.
    let parse (rawName: string) : Result<AccountId, string> = AccountId.parse rawName

    /// The path of an account's page.
    let path (accountId: AccountId) : string =
        "/accounts/" + Uri.EscapeDataString(AccountId.value accountId)

    /// The path of an account's transaction log, which its entry form also posts to.
    let transactionsPath (accountId: AccountId) : string = path accountId + "/transactions"

    /// The path an account's export is posted to.
    let importPath (accountId: AccountId) : string = path accountId + "/import"

    /// The path a current account's cash is posted to.
    let cashPath (accountId: AccountId) : string = path accountId + "/cash"

    /// The account as people read it in headings, page titles and logs.
    let title (accountId: AccountId) : string = AccountId.value accountId
