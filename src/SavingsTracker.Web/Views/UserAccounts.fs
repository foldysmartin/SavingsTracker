namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Accounts
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.Shared
open SavingsTracker.Web

/// One user's page: their allocation and the accounts they own.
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

    /// A share as a percentage with one decimal and a percent sign, rounded half away from zero,
    /// independent of the machine's culture.
    let private shareText (share: decimal) : string =
        let percentage = System.Math.Round(share * 100m, 1, System.MidpointRounding.AwayFromZero)
        percentage.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %"

    /// One row of the allocation table: the bucket's name, its value in SEK and its share.
    let private allocationRow (name: string) (holding: Holding) (rowClass: string) : XmlNode =
        tr [ _class rowClass ] [
            td [ _class "py-2 pr-4" ] [ str name ]
            td [ _class "py-2 pr-4 text-right" ] [ str (Labels.amountText holding.Value) ]
            td [ _class "py-2 pr-4 text-right" ] [ str (shareText holding.Share) ]
        ]

    /// The allocation section: the value held in each category in SEK and its share of the total.
    /// Uncategorised is listed only when something is held without a category.
    let private allocationSection (allocation: Allocation) : XmlNode =
        let categories =
            [
                "Stocks", Stocks
                "Bonds", Bonds
                "Gold", Gold
                "CTA", Cta
                "Cash", Cash
            ]

        let uncategorised =
            if Money.value allocation.Uncategorised.Value = 0m then
                []
            else
                [ allocationRow "Uncategorised" allocation.Uncategorised "border-b border-gray-200" ]

        let totalShare = if Money.value allocation.Total = 0m then 0m else 1m

        section [ _class "mb-8" ] [
            h2 [ _class "mb-3 text-xl font-bold text-gray-900" ] [ str "Allocation (SEK)" ]
            table [ _id "allocation"; _class "w-full border-collapse text-left text-sm" ] [
                thead [] [
                    tr [ _class "border-b border-gray-300 text-gray-700" ] [
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Category" ]
                        th [ _class "py-2 pr-4 text-right font-semibold" ] [ str "Value" ]
                        th [ _class "py-2 pr-4 text-right font-semibold" ] [ str "Share" ]
                    ]
                ]
                tbody [] (
                    [
                        for name, category in categories ->
                            allocationRow name (CategoryTable.get category allocation.Categories) "border-b border-gray-200"
                    ]
                    @ uncategorised
                    @ [
                        allocationRow
                            "Total"
                            { Value = allocation.Total; Share = totalShare }
                            "border-t border-gray-300 font-semibold"
                    ]
                )
            ]
        ]

    /// The accounts, one row each.
    let private accountsSection (accounts: Account list) : XmlNode =
        section [] [
            h2 [ _class "mb-3 text-xl font-bold text-gray-900" ] [ str "Accounts" ]
            table [ _id "accounts"; _class "w-full border-collapse text-left text-sm" ] [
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

    /// Renders the user's page: their name, their allocation, then one row per account.
    let userPage (user: NormalizedName) (allocation: Allocation) (accounts: Account list) : XmlNode =
        Layout.layout (NormalizedName.value user) [
            h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str (NormalizedName.value user) ]
            allocationSection allocation
            accountsSection accounts
        ]
