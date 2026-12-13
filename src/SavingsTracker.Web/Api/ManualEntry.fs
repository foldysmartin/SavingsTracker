namespace Api

open System
open Giraffe
open Giraffe.ViewEngine
open Microsoft.AspNetCore.Http
open SavingsTracker.Securities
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

    /// The text a posted form carried for an input, or empty when there is nothing to keep.
    let private postedValue (posted: TransactionForm option) (name: string) : string =
        posted
        |> Option.bind (fun form ->
            match name with
            | "isin" -> form.Isin
            | "date" -> form.Date
            | "quantity" -> form.Quantity
            | "price" -> form.Price
            | "amount" -> form.Amount
            | "fee" -> form.Fee
            | "tax" -> form.Tax
            | "adrFee" -> form.AdrFee
            | _ -> None)
        |> Option.defaultValue ""

    /// The text fields sharing one style. A value is rendered only when there is one to keep.
    let private fieldInput name inputType placeholder (value: string) =
        input ([ _type inputType; _name name; _placeholder placeholder
                 _class "rounded border border-gray-300 px-2 py-1" ]
               @ (if value = "" then [] else [ _value value ]))

    /// The kinds whose form shows a field, as the select values the inline script compares against.
    let private kindsSharing (name: string) : string =
        kindOptions
        |> List.map fst
        |> List.filter (fun kind -> TransactionForm.fieldsFor kind |> Set.contains name)
        |> String.concat " "

    /// One field inside a container the inline script shows or hides. The container stays in the
    /// DOM with its input enabled, so a POST without scripting still carries the field. It carries
    /// `hidden` unless the chosen kind uses it, which keeps the server-rendered form correct
    /// before the script runs.
    let private fieldGroup (chosenKind: string) (posted: TransactionForm option) labelText name inputType placeholder =
        let used = TransactionForm.fieldsFor chosenKind |> Set.contains name

        div
            ([ attr "data-fields" (kindsSharing name) ]
             @ (if used then [] else [ _hidden ]))
            [ label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                  span [] [ str labelText ]
                  fieldInput name inputType placeholder (postedValue posted name)
              ] ]

    /// The currency the form shows, which the posted form keeps so a failed POST does not reset it.
    let private chosenCurrency (posted: TransactionForm option) =
        match posted |> Option.map (fun form -> form.Currency) |> Option.defaultValue "" with
        | "" -> "SEK"
        | currency -> currency

    /// The form that records one transaction. Every field is rendered; the kind selects which
    /// ones apply, and a small inline script hides the rest when the kind changes. A posted form
    /// keeps its kind, currency and field values; the kind is visible without the script.
    let form (accountId: AccountId) (token: string) (errors: (string * string) list) (posted: TransactionForm option) : XmlNode =
        let errorFor name =
            errors
            |> List.filter (fun (field, _) -> field = name)
            |> List.map (fun (_, reason) -> p [ _class "text-xs text-red-700" ] [ str reason ])
            |> fun nodes -> div [] nodes

        let selectedKind =
            match posted |> Option.map (fun form -> form.Kind) with
            | Some kind when kindOptions |> List.exists (fun (value, _) -> value = kind) -> kind
            | _ -> fst kindOptions.Head

        let currencyText = chosenCurrency posted

        form [ _method "post"
               _action (sprintf "/accounts/%s/transactions" (Uri.EscapeDataString(AccountId.value accountId)))
               _class "mt-10 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4" ] [
            h2 [ _class "text-lg font-semibold text-gray-900" ] [ str "Add transaction" ]
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]

            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Kind" ]
                select [ _name "kind"; _id "kind"; _class "rounded border border-gray-300 px-2 py-1" ] (
                    kindOptions
                    |> List.map (fun (value, label) ->
                        option
                            ([ _value value ]
                             @ (if value = selectedKind then [ _selected ] else []))
                            [ str label ])
                )
            ]
            errorFor "kind"

            fieldGroup selectedKind posted "ISIN" "isin" "text" "IE00B77D4428"
            errorFor "isin"
            fieldGroup selectedKind posted "Date" "date" "date" ""
            errorFor "date"
            fieldGroup selectedKind posted "Quantity" "quantity" "text" "0"
            errorFor "quantity"
            fieldGroup selectedKind posted "Price" "price" "text" "0.00"
            errorFor "price"
            fieldGroup selectedKind posted "Amount" "amount" "text" "0.00"
            errorFor "amount"
            fieldGroup selectedKind posted "Fee" "fee" "text" "0.00"
            errorFor "fee"
            fieldGroup selectedKind posted "Tax" "tax" "text" "0.00"
            errorFor "tax"
            fieldGroup selectedKind posted "ADR fee" "adrFee" "text" "0.00"
            errorFor "adrFee"

            // The currency is fixed: the account's page shows it as text, and the value the form
            // posts rides in a hidden input so the POST still carries it.
            div [ attr "data-fields" (kindsSharing "currency") ] [
                label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                    span [] [ str "Currency" ]
                    input [ _type "hidden"; _name "currency"; _value currencyText ]
                    span [ _class "text-gray-900" ] [ str currencyText ]
                ]
            ]
            errorFor "currency"

            button [ _type "submit"
                     _class "self-start rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Add transaction"
            ]

            script [] [
                rawText (
                    "document.getElementById('kind').addEventListener('change', function () {"
                    + " document.querySelectorAll('[data-fields]').forEach(function (group) {"
                    + " var kinds = group.getAttribute('data-fields').split(' ');"
                    + " group.hidden = kinds.indexOf(this.value) < 0;"
                    + " }, this); });"
                )
            ]
        ]

    /// Stores the security a buy, sell or dividend names before anything is written, fetching it
    /// when it is new. Cash-only transactions name none.
    let private resolveSecurity (sources: SecuritySources) (database: AppDatabase) (transaction: Transaction) : Result<unit, string> =
        match transaction with
        | Buy(isin, _, _, _, _, _)
        | Sell(isin, _, _, _, _, _)
        | Dividend(isin, _, _, _, _, _) ->
            match Securities.resolve sources database.Bus database.Connection isin with
            | Ok _ -> Ok()
            | Error error -> Error(Views.SecurityText.unresolvedLine isin error)
        | Deposit _
        | LendingInterest _
        | InterestPayment _
        | CapitalGainsTax _ -> Ok()

    /// Applies the transaction in one unit of work and reports what happened.
    let private apply (database: AppDatabase) (accountId: AccountId) (transaction: Transaction) : Result<int, string> =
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
        | Error(TransactionError.UnknownSecurity isin) ->
            work.rollback ()
            Error(sprintf "The security %s is not known." (Isin.value isin))
        | Error(TransactionError.BusFailed(_, HandlerError boxed)) ->
            work.rollback ()

            // The overview reports its own error through the bus, so the currency refusal it raises
            // surfaces here rather than as a generic storage failure.
            match boxed with
            | :? OverviewError as overviewError ->
                match overviewError with
                | OverviewError.CurrencyMismatch _ -> Error "This account holds a different currency."
                | OverviewError.UnknownSecurity isin ->
                    Error(sprintf "The security %s is not known." (Isin.value isin))
                | OverviewError.ExchangeRate _ -> Error Views.Labels.exchangeRateMessage
            | _ -> Error "The transaction could not be saved."

    /// Resolves the transaction's security, then stores the transaction in its own unit of work and
    /// reports what happened. A security that cannot be resolved writes nothing.
    let store (sources: SecuritySources) (database: AppDatabase) (accountId: AccountId) (transaction: Transaction) : Result<int, string> =
        // Resolved first: the security commits in a unit of work of its own, which could not start
        // while the transaction's unit of work holds the write lock.
        resolveSecurity sources database transaction
        |> Result.bind (fun () -> apply database accountId transaction)
