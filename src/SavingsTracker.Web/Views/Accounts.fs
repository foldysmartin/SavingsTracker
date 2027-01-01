namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Accounts
open SavingsTracker.Securities
open SavingsTracker.Overview
open SavingsTracker.Shared
open SavingsTracker.Web

/// The list of accounts that have activity.
module Accounts =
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

    /// One row of the list: the account's user, name, kind, cash, security count and total value.
    let private accountRow (account: Account) : XmlNode =
        let accountId = accountIdOf account

        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4" ] [ str (NormalizedName.value accountId.User) ]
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

    /// The form that creates an account of either kind from a user, a name and a currency. It suggests the
    /// known users, and accepts any other name.
    let private createForm (token: string) (knownUsers: NormalizedName list) : XmlNode =
        let suggestionsId = "known-users"

        form [ _method "post"; _action "/current"
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "User" ]
                input [ _type "text"; _name "user"; _placeholder "User name"; _list suggestionsId
                        _class "rounded border border-gray-300 px-2 py-1" ]
                datalist [ _id suggestionsId ] [
                    for user in knownUsers -> option [ _value (NormalizedName.value user) ] []
                ]
            ]
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "New account" ]
                input [ _type "text"; _name "name"; _placeholder "Account name"
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Currency" ]
                select [ _name "currency"; _class "rounded border border-gray-300 px-2 py-1" ] [
                    for currency in [ "SEK"; "USD"; "EUR"; "GBP" ] do
                        option [ _value currency ] [ str currency ]
                ]
            ]
            button [ _type "submit"; _formaction "/savings"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Create savings"
            ]
            button [ _type "submit"; _formaction "/current"
                     _class "rounded border border-gray-900 px-4 py-2 text-sm font-semibold text-gray-900 hover:bg-gray-100" ] [
                str "Create current"
            ]
        ]

    /// The line for one security that could not be refreshed, or None for throttling, which is
    /// reported once for the whole run.
    let private failureLine (error: SecurityError) : string option =
        match error with
        | Throttled _ -> None
        | NotFound isin
        | UnsupportedCurrency(isin, _)
        | FetchFailed(isin, _)
        | ParseFailed(isin, _)
        | StorageFailed(isin, _) -> Some(SecurityText.unrefreshedLine isin error)

    /// The banner reporting how a price refresh went: the counts, then throttling, then one line per
    /// failure. A run with none of these had nothing due. Red when any security was left
    /// unrefreshed, green otherwise.
    let refreshOutcome (report: RefreshReport) : XmlNode =
        let throttled =
            report.Failed
            |> List.filter (function
                | Throttled _ -> true
                | _ -> false)

        // The security the service refused counts with the ones never asked for.
        let unrefreshed = throttled.Length + report.NotAttempted.Length
        let failures = report.Failed |> List.choose failureLine

        let lines =
            [
                if not (List.isEmpty report.Updated && List.isEmpty report.Unchanged) then
                    sprintf "Prices refreshed: %d updated, %d unchanged." report.Updated.Length report.Unchanged.Length

                if unrefreshed > 0 then
                    let counted = if unrefreshed = 1 then "security was" else "securities were"
                    sprintf "The price service is limiting requests; %d %s not refreshed." unrefreshed counted

                yield! failures
            ]

        let colours =
            if unrefreshed = 0 && List.isEmpty failures then
                "border-green-300 bg-green-50 text-green-900"
            else
                "border-red-300 bg-red-50 text-red-900"

        let shown =
            if List.isEmpty lines then [ "Already up to date." ] else lines

        div [ _class ("mb-6 rounded border px-4 py-3 " + colours) ] [
            for line in shown -> p [] [ str line ]
        ]

    /// The form that refreshes the prices of the held securities.
    let private refreshForm (token: string) : XmlNode =
        form [ _method "post"; _action "/prices/refresh"; _class "mb-6" ] [
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
            button [ _type "submit"
                     _class "rounded border border-gray-900 px-4 py-2 text-sm font-semibold text-gray-900 hover:bg-gray-100" ] [
                str "Refresh prices"
            ]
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

    /// Renders the home page: an optional banner and error, the create and refresh forms, the
    /// allocation, then the accounts list.
    let accountsPage
        (token: string)
        (knownUsers: NormalizedName list)
        (accounts: Account list)
        (allocation: Allocation)
        (banner: XmlNode option)
        (error: string option)
        : XmlNode =
        let table =
            if List.isEmpty accounts then
                [
                    p [ _class "text-gray-600" ] [
                        str "No accounts yet. Create one to get started."
                    ]
                ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "User" ]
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

        let errorLine =
            error
            |> Option.map (fun message ->
                div [ _class "mb-4 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] [ str message ])
            |> Option.toList

        Layout.layout "SavingsTracker" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "SavingsTracker" ] ]
            @ (banner |> Option.toList)
            @ errorLine
            @ [ createForm token knownUsers ]
            @ [ refreshForm token ]
            @ [ allocationSection allocation ]
            @ table
        )
