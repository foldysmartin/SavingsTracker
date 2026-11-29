namespace Api

open System
open Giraffe
open Giraffe.ViewEngine
open Microsoft.AspNetCore.Http
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Messaging
open SavingsTracker.Shared
open SavingsTracker.Web

/// The manual entry form on an account's page, and the handler that stores what it posts.
module ManualEntry =
    /// The kind options, as stored case name and the label a person reads.
    let kindOptions =
        [
            "Buy", "Buy"
            "Sell", "Sell"
            "Dividend", "Dividend"
            "Deposit", "Deposit"
            "LendingInterest", "Lending interest"
            "InterestPayment", "Interest payment"
            "CapitalGainsTax", "Capital gains tax"
        ]

    /// The text fields sharing one style.
    let private fieldInput name inputType placeholder =
        input [ _type inputType; _name name; _placeholder placeholder
                _class "rounded border border-gray-300 px-2 py-1" ]

    /// One labelled field.
    let private field labelText name inputType placeholder =
        label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
            span [] [ str labelText ]
            fieldInput name inputType placeholder
        ]

    /// The form that records one transaction. Every field is rendered; the kind selects which
    /// ones apply, so nothing depends on scripting.
    let form (accountId: AccountId) (token: string) (errors: (string * string) list) : XmlNode =
        let errorFor name =
            errors
            |> List.filter (fun (field, _) -> field = name)
            |> List.map (fun (_, reason) -> p [ _class "text-xs text-red-700" ] [ str reason ])
            |> fun nodes -> div [] nodes

        form [ _method "post"
               _action (sprintf "/accounts/%s/transactions" (Uri.EscapeDataString(AccountId.value accountId)))
               _class "mt-10 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4" ] [
            h2 [ _class "text-lg font-semibold text-gray-900" ] [ str "Add transaction" ]
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]

            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Kind" ]
                select [ _name "kind"; _class "rounded border border-gray-300 px-2 py-1" ] (
                    kindOptions
                    |> List.map (fun (value, label) -> option [ _value value ] [ str label ])
                )
            ]
            errorFor "kind"

            field "ISIN" "isin" "text" "IE00B77D4428"
            errorFor "isin"
            field "Date" "date" "date" ""
            errorFor "date"
            field "Quantity" "quantity" "text" "0"
            errorFor "quantity"
            field "Price" "price" "text" "0.00"
            errorFor "price"
            field "Amount" "amount" "text" "0.00"
            errorFor "amount"
            field "Fee" "fee" "text" "0.00"
            errorFor "fee"
            field "Tax" "tax" "text" "0.00"
            errorFor "tax"
            field "ADR fee" "adrFee" "text" "0.00"
            errorFor "adrFee"

            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Currency" ]
                select [ _name "currency"; _class "rounded border border-gray-300 px-2 py-1" ] [
                    for code in [ "SEK"; "USD"; "EUR"; "GBP" ] do
                        option [ _value code ] [ str code ]
                ]
            ]
            errorFor "currency"

            button [ _type "submit"
                     _class "self-start rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Add transaction"
            ]
        ]

    /// Stores the posted transaction in one unit of work and reports what happened.
    let store (database: AppDatabase) (accountId: AccountId) (transaction: Transaction) : Result<int, string> =
        let work = database.Connection.beginTransaction ()

        match Transactions.apply (fun message -> database.Bus.send work.Database message) work.Database accountId [ transaction ] with
        | Ok written ->
            work.commit ()
            Ok written
        | Error(TransactionError.UnknownAccount _) ->
            work.rollback ()
            Error "The account has not been created."
        | Error(TransactionError.Duplicates _) ->
            work.rollback ()
            Error Views.Labels.duplicateMessage
        | Error(TransactionError.VersionConflict _) ->
            work.rollback ()
            Error "The account changed while saving; try again."
        | Error(TransactionError.CurrencyMismatch _) ->
            work.rollback ()
            Error "This account holds a different currency."
        | Error(TransactionError.Oversell(isin, owned, shortfall)) ->
            work.rollback ()
            Error(sprintf "The sell of %s takes %d more shares than the account holds (%d)." (Isin.value isin) shortfall (Quantity.value owned))
        | Error(TransactionError.BusFailed(_, HandlerError boxed)) ->
            work.rollback ()

            // The overview reports its own error through the bus, so the currency refusal it raises
            // surfaces here rather than as a generic storage failure.
            match boxed with
            | :? OverviewError as overviewError ->
                match overviewError with
                | OverviewError.CurrencyMismatch _ -> Error "This account holds a different currency."
            | _ -> Error "The transaction could not be saved."
