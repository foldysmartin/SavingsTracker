namespace SavingsTracker.Tests

open System
open SavingsTracker.Shared

/// The names of one scenario's users and accounts. Scenarios share a database, and a run may repeat in one
/// process, so each user a feature names is stored with a suffix no other scenario has. That keeps the
/// accounts apart, whose names are stored as the feature writes them.
///
/// A feature writes an account of another user than the default one as "Erik / Avanza".
type AccountNames() =
    let suffix = Guid.NewGuid().ToString "N"
    let mutable storedUsers: Map<string, string> = Map.empty
    let mutable accounts: Set<AccountId> = Set.empty

    /// The user as this scenario types it. Blank text stays blank.
    let typedUser (user: string) : string =
        if String.IsNullOrWhiteSpace user then
            user
        else
            let typed = sprintf "%s %s" user suffix
            storedUsers <- storedUsers |> Map.add user (NormalizedName.value (TestAccount.userNamed typed))
            typed

    /// The user and the account name to type for a feature's name, in the feature's spelling.
    member _.Typed(name: string) : string * string =
        let user, account = TestAccount.parts name
        typedUser user, account

    /// The user a feature's name stands for in this scenario.
    member _.UserOf(user: string) : NormalizedName = TestAccount.userNamed (typedUser user)

    /// The account a feature's name stands for in this scenario.
    member this.AccountOf(name: string) : AccountId =
        let accountId = this.Typed name ||> TestAccount.ownedBy
        accounts <- accounts |> Set.add accountId
        accountId

    /// The text of a page as the scenario expects it, with the stored name of each user named so far.
    member _.InText(text: string) : string =
        storedUsers |> Map.fold (fun (expected: string) user stored -> expected.Replace(user, stored)) text

    /// The users, as they are stored, who have an account with this name in the scenario.
    member _.UsersOf(accountName: string) : string list =
        [
            for accountId in accounts do
                if NormalizedName.value accountId.Account = accountName then
                    yield NormalizedName.value accountId.User
        ]
