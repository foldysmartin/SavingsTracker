namespace SavingsTracker.Web

open System
open SavingsTracker.Shared

/// The addresses of the pages and forms of a user and of an account, and the title people read an
/// account by.
module AccountAddress =
    /// The account that the given user and account name, from a route or a form, stand for. Error with
    /// the reason when either is blank; the user is checked first.
    let parse (rawUser: string) (rawAccount: string) : Result<AccountId, string> =
        match NormalizedName.parse rawUser, NormalizedName.parse rawAccount with
        | Error _, _ -> Error "user is blank"
        | _, Error _ -> Error "account name is blank"
        | Ok user, Ok account -> Ok { User = user; Account = account }

    /// The path of the page with a user's accounts.
    let userPath (user: NormalizedName) : string =
        "/accounts/" + Uri.EscapeDataString(NormalizedName.value user)

    /// The path a user's emergency cash is posted to.
    let emergencyCashPath (user: NormalizedName) : string = userPath user + "/emergency-cash"

    /// The path of an account's page.
    let path (accountId: AccountId) : string =
        userPath accountId.User + "/" + Uri.EscapeDataString(NormalizedName.value accountId.Account)

    /// The path of an account's transaction log, which its entry form also posts to.
    let transactionsPath (accountId: AccountId) : string = path accountId + "/transactions"

    /// The path an account's export is posted to.
    let importPath (accountId: AccountId) : string = path accountId + "/import"

    /// The path a current account's cash is posted to.
    let cashPath (accountId: AccountId) : string = path accountId + "/cash"

    /// The account as people read it in headings, page titles and logs.
    let title (accountId: AccountId) : string =
        sprintf "%s – %s" (NormalizedName.value accountId.User) (NormalizedName.value accountId.Account)
