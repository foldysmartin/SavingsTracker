namespace Api

open System
open System.Globalization
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Shared

/// The manual entry form as it arrives, before it is validated. Every field is a string because
/// that is what a form post carries; the optional columns are options so a blank one still binds.
[<CLIMutable>]
type TransactionForm =
    { Kind: string
      Isin: string option
      Date: string option
      Quantity: string option
      Price: string option
      Amount: string option
      Fee: string option
      Tax: string option
      AdrFee: string option
      Currency: string }

/// Turns the posted form into a transaction, reporting each field that could not be read.
module TransactionForm =
    /// The field a reason belongs to, with the reason.
    type FieldError = string * string

    /// The trimmed text a form carries, or empty when the field was absent.
    let private text (value: string option) =
        (value |> Option.defaultValue "").Trim()

    let private parseRequired field parse (value: string option) : Result<'a, FieldError> =
        match text value with
        | "" -> Error(field, sprintf "%s is required" field)
        | present ->
            match parse present with
            | Ok parsed -> Ok parsed
            | Error reason -> Error(field, reason)

    let private parseMoneyOrZero (currency: Currency) field (value: string option) : Result<Money, FieldError> =
        let present = if text value = "" then "0" else text value

        match Money.parse currency present with
        | Ok parsed -> Ok parsed
        | Error reason -> Error(field, reason)

    let private parseDate (value: string option) : Result<DateOnly, FieldError> =
        match text value with
        | "" -> Error("date", "date is required")
        | present ->
            try
                Ok(DateOnly.ParseExact(present, "yyyy-MM-dd", CultureInfo.InvariantCulture))
            with _ ->
                Error("date", sprintf "date must be yyyy-MM-dd: %s" present)

    /// The form fields a kind reads. It mirrors toTransaction: a kind ignores the fields its case
    /// does not carry, so those are the only fields its form needs to show. An unrecognised kind
    /// reports the trade fields, which are what the kind select falls back to.
    let fieldsFor (kind: string) : Set<string> =
        match kind with
        | "Dividend" ->
            Set.ofList [ "isin"; "date"; "quantity"; "amount"; "tax"; "adrFee"; "currency" ]
        | "Deposit" | "LendingInterest" | "InterestPayment" | "CapitalGainsTax" ->
            Set.ofList [ "date"; "amount"; "currency" ]
        | _ ->
            Set.ofList [ "isin"; "date"; "quantity"; "price"; "amount"; "fee"; "currency" ]

    let toTransaction (form: TransactionForm) : Result<Transaction, FieldError list> =
        match Currency.parse (text (Some form.Currency)) with
        | Error reason -> Error [ "currency", reason ]
        | Ok currency ->
            let isin = parseRequired "isin" Isin.parse form.Isin
            let date = parseDate form.Date
            let quantity = parseRequired "quantity" Quantity.parse form.Quantity
            let price = parseRequired "price" Price.parse form.Price
            let amount = parseRequired "amount" (Money.parse currency) form.Amount

            let optionalFee () =
                match text form.Fee with
                | "" -> Ok None
                | present ->
                    match Money.parse currency present with
                    | Ok money -> Ok(Some money)
                    | Error reason -> Error("fee", reason)

            match form.Kind with
            | "Buy" ->
                let fee = optionalFee ()

                match (isin, date, quantity, price, amount, fee) with
                | Ok isin, Ok date, Ok quantity, Ok price, Ok amount, Ok fee ->
                    Ok(Buy(isin, date, price, amount, fee, quantity))
                | _ ->
                    [ isin |> Result.map ignore; date |> Result.map ignore; quantity |> Result.map ignore
                      price |> Result.map ignore; amount |> Result.map ignore; fee |> Result.map ignore ]
                    |> List.choose (function Error error -> Some error | Ok _ -> None)
                    |> Error
            | "Sell" ->
                let fee = optionalFee ()

                match (isin, date, quantity, price, amount, fee) with
                | Ok isin, Ok date, Ok quantity, Ok price, Ok amount, Ok fee ->
                    Ok(Sell(isin, date, price, amount, fee, quantity))
                | _ ->
                    [ isin |> Result.map ignore; date |> Result.map ignore; quantity |> Result.map ignore
                      price |> Result.map ignore; amount |> Result.map ignore; fee |> Result.map ignore ]
                    |> List.choose (function Error error -> Some error | Ok _ -> None)
                    |> Error
            | "Dividend" ->
                let tax = parseMoneyOrZero currency "tax" form.Tax
                let adrFee = parseMoneyOrZero currency "adrFee" form.AdrFee

                match (isin, date, quantity, amount, tax, adrFee) with
                | Ok isin, Ok date, Ok quantity, Ok amount, Ok tax, Ok adrFee ->
                    Ok(Dividend(isin, date, quantity, amount, tax, adrFee))
                | _ ->
                    [ isin |> Result.map ignore; date |> Result.map ignore; quantity |> Result.map ignore
                      amount |> Result.map ignore; tax |> Result.map ignore; adrFee |> Result.map ignore ]
                    |> List.choose (function Error error -> Some error | Ok _ -> None)
                    |> Error
            | "Deposit" | "LendingInterest" | "InterestPayment" | "CapitalGainsTax" ->
                match (date, amount) with
                | Ok date, Ok amount ->
                    Ok(
                        match form.Kind with
                        | "Deposit" -> Deposit(date, amount)
                        | "LendingInterest" -> LendingInterest(date, amount)
                        | "InterestPayment" -> InterestPayment(date, amount)
                        | _ -> CapitalGainsTax(date, amount)
                    )
                | _ ->
                    [ date |> Result.map ignore; amount |> Result.map ignore ]
                    |> List.choose (function Error error -> Some error | Ok _ -> None)
                    |> Error
            | other -> Error [ "kind", sprintf "unknown transaction kind: %s" other ]
