namespace Views

open System
open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Shared
open SavingsTracker.Web

/// One account's transaction log.
module Transactions =
    /// A cell holding text, or nothing when the case has no such field.
    let private cell (text: string) : XmlNode =
        td [ _class "py-2 pr-4" ] [ str text ]

    /// The cells for one stored transaction. Fields the case does not carry are left blank.
    let private row (transaction: Transaction) : XmlNode =
        let date, isin, quantity, price, amount, currency =
            match transaction with
            | Buy(isin, date, price, cost, _, quantity) ->
                date, Isin.value isin, string (Quantity.value quantity), (Price.value price).ToString("N6", CultureInfo.InvariantCulture), Labels.amountText cost, Currency.code (Money.currency cost)
            | Sell(isin, date, price, proceeds, _, quantity) ->
                date, Isin.value isin, string (Quantity.value quantity), (Price.value price).ToString("N6", CultureInfo.InvariantCulture), Labels.amountText proceeds, Currency.code (Money.currency proceeds)
            | Dividend(isin, date, quantity, amount, _, _) ->
                date, Isin.value isin, string (Quantity.value quantity), "", Labels.amountText amount, Currency.code (Money.currency amount)
            | Deposit(date, amount) -> date, "", "", "", Labels.amountText amount, Currency.code (Money.currency amount)
            | LendingInterest(date, amount) -> date, "", "", "", Labels.amountText amount, Currency.code (Money.currency amount)
            | InterestPayment(date, amount) -> date, "", "", "", Labels.amountText amount, Currency.code (Money.currency amount)
            | CapitalGainsTax(date, amount) -> date, "", "", "", Labels.amountText amount, Currency.code (Money.currency amount)

        tr [ _class "border-b border-gray-200" ] [
            cell (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            cell (Labels.kindLabel transaction)
            td [ _class "py-2 pr-4 font-mono" ] [ str isin ]
            cell quantity
            cell price
            cell amount
            cell currency
        ]

    /// Renders the account's log: the version it is at and one row per stored transaction.
    let transactionsPage (accountId: AccountId) (version: int) (transactions: Transaction list) : XmlNode =
        let body =
            if List.isEmpty transactions then
                [ p [ _class "text-gray-600" ] [ str "No transactions yet." ] ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Date" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Kind" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "ISIN" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Quantity" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Price" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Amount" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Currency" ]
                            ]
                        ]
                        tbody [] (transactions |> List.map row)
                    ]
                ]

        Layout.layout (sprintf "%s transactions" (AccountAddress.title accountId)) (
            [
                Account.header accountId
                Account.tabBar accountId "Transactions"
                p [ _class "mb-4 text-sm text-gray-600" ] [ str (sprintf "Version %d" version) ]
            ]
            @ body
        )
