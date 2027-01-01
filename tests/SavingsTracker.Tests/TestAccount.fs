namespace SavingsTracker.Tests

open SavingsTracker.Shared

/// Accounts built from text that is known to be valid.
module TestAccount =
    /// The user of the accounts in tests where it does not matter whose they are.
    let defaultUser = "Saver"

    let private require (parsed: Result<'a, string>) : 'a =
        parsed |> Result.defaultWith (fun reason -> failwith reason)

    let userNamed (user: string) : NormalizedName = NormalizedName.parse user |> require

    /// The account with this name that belongs to the user.
    let ownedBy (user: string) (name: string) : AccountId =
        { User = userNamed user; Account = NormalizedName.parse name |> require }

    /// The default user's account with this name.
    let named (name: string) : AccountId = ownedBy defaultUser name

    /// The user and the account name a feature writes as "Erik / Avanza", or the default user and the name
    /// when it writes only a name.
    let parts (text: string) : string * string =
        match text.Split " / " with
        | [| user; account |] -> user, account
        | _ -> defaultUser, text

    /// The values of @user and @account in a query for one account's rows.
    let parameters (accountId: AccountId) : (string * obj) list =
        [
            "@user", NormalizedName.value accountId.User :> obj
            "@account", NormalizedName.value accountId.Account :> obj
        ]
