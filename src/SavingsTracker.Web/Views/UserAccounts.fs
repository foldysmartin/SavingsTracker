namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Accounts
open SavingsTracker.Shared
open SavingsTracker.Web

/// One user's page: the accounts they own.
module UserAccounts =
    /// The user and name that identify the account.
    let private accountIdOf account =
        match account with
        | Account.Current current -> current.AccountId
        | Account.Savings savings -> savings.AccountId

    /// The cash the account holds.
    let private accountCash account =
        match account with
        | Account.Current current -> current.Cash
        | Account.Savings savings -> savings.Cash

    /// The kind the list shows for the account.
    let private kindText account =
        match account with
        | Account.Current _ -> "Current"
        | Account.Savings _ -> "Savings"

    /// The number of securities the account holds, or a dash for a kind that cannot hold any.
    let private securityText account =
        match account with
        | Account.Current _ -> "—"
        | Account.Savings savings -> string (List.length savings.Securities)

    /// A savings account's cash plus what its positions are worth in its currency, or a dash for
    /// a kind that cannot hold securities.
    let private totalValueText account =
        match account with
        | Account.Current _ -> "—"
        | Account.Savings savings ->
            savings.Securities
            |> List.fold
                (fun total security ->
                    Money.add total security.CurrentValue.InAccountCurrency
                    |> Result.defaultWith (fun mismatch ->
                        invalidOp (sprintf "A position is not valued in the account currency: %A" mismatch)))
                savings.Cash
            |> Labels.cashText

    /// One row of the list: the account's name, kind, cash, security count and total value.
    let private accountRow (account: Account) : XmlNode =
        let accountId = accountIdOf account

        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4" ] [
                a [ _href (AccountAddress.path accountId)
                    _class "font-semibold underline" ] [
                    str (NormalizedName.value accountId.Account)
                ]
            ]
            td [ _class "py-2 pr-4" ] [ str (kindText account) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.cashText (accountCash account)) ]
            td [ _class "py-2 pr-4" ] [ str (securityText account) ]
            td [ _class "py-2 pr-4" ] [ str (totalValueText account) ]
        ]

    /// Renders the user's page: their name, then one row per account.
    let userPage (user: NormalizedName) (accounts: Account list) : XmlNode =
        Layout.layout (NormalizedName.value user) [
            h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str (NormalizedName.value user) ]
            table [ _class "w-full border-collapse text-left text-sm" ] [
                thead [] [
                    tr [ _class "border-b border-gray-300 text-gray-700" ] [
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Account" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Kind" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Cash" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Securities" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Total value" ]
                    ]
                ]
                tbody [] (accounts |> List.map accountRow)
            ]
        ]
