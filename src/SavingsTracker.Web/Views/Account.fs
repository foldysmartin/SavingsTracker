namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Shared
open SavingsTracker.Web

/// One account's page: its position, and the way to its transaction log.
module Account =
    /// The tab bar shared by the overview and the log. The current tab is not a link.
    let tabBar (accountId: AccountId) (current: string) : XmlNode =
        let tab name href =
            if name = current then
                span [ _class "border-b-2 border-gray-900 px-3 py-2 font-semibold text-gray-900" ] [ str name ]
            else
                a [ _href href; _class "px-3 py-2 text-gray-600 hover:text-gray-900" ] [ str name ]

        nav [ _class "mb-6 flex gap-2 border-b border-gray-200 text-sm" ] [
            tab "Overview" (AccountAddress.path accountId)
            tab "Transactions" (AccountAddress.transactionsPath accountId)
        ]

    /// The page heading: the account's title, with the user linking to the page of their accounts.
    let header (accountId: AccountId) : XmlNode =
        h1 [ _class "mb-4 text-4xl font-extrabold tracking-tight text-gray-900" ] [
            a [ _href (AccountAddress.userPath accountId.User); _class "underline" ] [ str (NormalizedName.value accountId.User) ]
            str (sprintf " – %s" (NormalizedName.value accountId.Account))
        ]

    /// Whether the security is priced in another currency than the account holds.
    let private hasLocalValue (security: Security) =
        Money.currency security.CurrentValue.InSecurityCurrency
        <> Money.currency security.CurrentValue.InAccountCurrency

    /// One securities row. A fully exited position is greyed out. When the table has a local value
    /// column, the cell is filled only for a security priced in another currency.
    let securityRow (showLocalValue: bool) (security: Security) : XmlNode =
        let owned = Quantity.value security.Owned

        let rowClass =
            if owned = 0 then
                "border-b border-gray-200 text-gray-400"
            else
                "border-b border-gray-200"

        tr [ _class rowClass ] [
            td [ _class "py-2 pr-4 font-mono" ] [ str (Isin.value security.Isin) ]
            td [ _class "py-2 pr-4" ] [ str security.Name ]
            td [ _class "py-2 pr-4" ] [ str (string owned) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.amountText security.TotalCost) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.amountText security.TotalSold) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.amountText security.Dividends) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.amountText security.CurrentValue.InAccountCurrency) ]
            if showLocalValue then
                td [ _class "py-2 pr-4" ] [
                    if hasLocalValue security then
                        // In another currency than the rest of the row, so the code is shown.
                        str (Labels.cashText security.CurrentValue.InSecurityCurrency)
                ]
        ]

    /// The securities table, or the empty state when the account has traded none.
    let securitiesTable (securities: Security list) : XmlNode list =
        if List.isEmpty securities then
            [ p [ _class "text-gray-600" ] [ str "No securities yet." ] ]
        else
            let showLocalValue = securities |> List.exists hasLocalValue

            [
                table [ _class "w-full border-collapse text-left text-sm" ] [
                    thead [] [
                        tr [ _class "border-b border-gray-300 text-gray-700" ] [
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "ISIN" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Name" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Owned" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Total cost" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Total sold" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Dividends" ]
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Value" ]
                            if showLocalValue then
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Value (local)" ]
                        ]
                    ]
                    tbody [] (securities |> List.map (securityRow showLocalValue))
                ]
            ]

    /// The account's cash.
    let cashLine (cash: Money) : XmlNode =
        div [ _class "mb-6 text-lg" ] [
            span [ _class "font-semibold" ] [ str "Cash: " ]
            str (Labels.cashText cash)
        ]

    /// The antiforgery field every form carries. Giraffe's csrfTokenHtml writes the header name
    /// rather than the form field name, so the input is rendered here instead.
    let csrfField (token: string) : XmlNode =
        input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]

    /// The form that imports an account's export.
    let importForm (token: string) (accountId: AccountId) : XmlNode =
        form [ _method "post"; _enctype "multipart/form-data"
               _action (AccountAddress.importPath accountId)
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            csrfField token
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Transaction export" ]
                input [ _type "file"; _name "file"; _accept ".csv,text/csv"
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            button [ _type "submit"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Import"
            ]
        ]

    /// The form that sets a current account's cash. The currency is fixed at creation, so it is
    /// shown as text rather than posted. The version the page shows is posted, so a save from an
    /// out-of-date page is refused.
    let cashForm (token: string) (account: CurrentAccount) : XmlNode =
        form [ _method "post"
               _action (AccountAddress.cashPath account.AccountId)
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            csrfField token
            input [ _type "hidden"; _name "version"; _value (string account.Version) ]
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Cash" ]
                input [ _type "text"; _name "amount"; _placeholder "0.00"
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            span [ _class "text-sm text-gray-700" ] [ str (Currency.code (Money.currency account.Cash)) ]
            button [ _type "submit"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Set cash"
            ]
        ]

    /// Renders an account's overview: heading and tabs, any banner, the import form, the cash line
    /// and the securities.
    let accountPage (token: string) (account: Account) (banner: XmlNode option) (entryForm: XmlNode) : XmlNode =
        match account with
        | Account.Savings savings ->
            Layout.layout (AccountAddress.title savings.AccountId) (
                [ header savings.AccountId; tabBar savings.AccountId "Overview" ]
                @ (banner |> Option.toList)
                @ [ importForm token savings.AccountId; cashLine savings.Cash ]
                @ securitiesTable savings.Securities
                @ [ entryForm ]
            )
        | Account.Current current ->
            Layout.layout (AccountAddress.title current.AccountId) (
                [ header current.AccountId; tabBar current.AccountId "Overview" ]
                @ (banner |> Option.toList)
                @ [ cashLine current.Cash; cashForm token current ]
            )

