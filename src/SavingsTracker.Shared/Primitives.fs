namespace SavingsTracker.Shared

open System
open System.Globalization
open System.Text.RegularExpressions

type Currency =
    | SEK
    | USD
    | EUR
    | GBP

type NormalizedName = NormalizedName of string

module NormalizedName =
    let parse (text: string) : Result<NormalizedName, string> =
        if String.IsNullOrWhiteSpace text then
            Error "name is blank"
        else
            text.Split([| ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.map (fun word ->
                let rest = word.Substring(1).ToLowerInvariant()
                Char.ToUpperInvariant(word.[0]).ToString() + rest)
            |> String.concat " "
            |> NormalizedName
            |> Ok

    let value (NormalizedName text: NormalizedName) : string = text

type User = User of NormalizedName

module User =
    let parse (text: string) : Result<User, string> =
        NormalizedName.parse text |> Result.map User |> Result.mapError (fun _ -> "user is blank")

    let value (User name: User) : string = NormalizedName.value name

type AccountName = AccountName of NormalizedName

module AccountName =
    let parse (text: string) : Result<AccountName, string> =
        NormalizedName.parse text |> Result.map AccountName |> Result.mapError (fun _ -> "account name is blank")

    let value (AccountName name: AccountName) : string = NormalizedName.value name

type AccountId = Account of NormalizedName

module AccountId =
    let parse (text: string) : Result<AccountId, string> =
        NormalizedName.parse text |> Result.map Account |> Result.mapError (fun _ -> "account id is blank")

    let value (accountId: AccountId) : string =
        match accountId with
        | Account name -> NormalizedName.value name

type Isin = Isin of string

module Isin =
    let private pattern = Regex(@"^[A-Z]{2}[A-Z0-9]{9}[0-9]$", RegexOptions.Compiled)

    let parse (text: string) : Result<Isin, string> =
        if String.IsNullOrWhiteSpace text then
            Error "ISIN is blank"
        elif text.Length <> 12 then
            Error(sprintf "ISIN must be 12 characters but was %d: %s" text.Length text)
        elif not (pattern.IsMatch text) then
            Error(sprintf "ISIN must be two letters, nine alphanumeric characters and a digit: %s" text)
        else
            Ok(Isin text)

    let value (isin: Isin) : string =
        match isin with
        | Isin text -> text

type Quantity = Quantity of int

module Quantity =
    let parse (text: string) : Result<Quantity, string> =
        match Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture) with
        | true, value when value >= 0 -> Ok(Quantity value)
        | true, value -> Error(sprintf "quantity must not be negative but was %d" value)
        | false, _ -> Error(sprintf "quantity is not a whole number: %s" text)

    let value (quantity: Quantity) : int =
        match quantity with
        | Quantity count -> count

type Money = Money of value: decimal * currency: Currency

type MoneyError = CurrencyMismatch of left: Currency * right: Currency

module Currency =
    /// Parses a three-letter currency code.
    let parse (text: string) : Result<Currency, string> =
        match text with
        | "SEK" -> Ok SEK
        | "USD" -> Ok USD
        | "EUR" -> Ok EUR
        | "GBP" -> Ok GBP
        | other -> Error(sprintf "unsupported currency: %s" other)

    /// Returns the three-letter code for the currency.
    let code (currency: Currency) : string =
        match currency with
        | SEK -> "SEK"
        | USD -> "USD"
        | EUR -> "EUR"
        | GBP -> "GBP"

type CurrencyTable<'a> = { SEK: 'a; USD: 'a; EUR: 'a; GBP: 'a }

module CurrencyTable =
    let get (currency: Currency) (table: CurrencyTable<'a>) : 'a =
        match currency with
        | SEK -> table.SEK
        | USD -> table.USD
        | EUR -> table.EUR
        | GBP -> table.GBP

    let init (create: Currency -> 'a) : CurrencyTable<'a> =
        { SEK = create SEK
          USD = create USD
          EUR = create EUR
          GBP = create GBP }

module private Decimal =
    /// Parses a decimal written with a comma or a dot. Rejects more decimal places than the given
    /// scale, and a number too large to hold that many.
    let parse (scale: int) (text: string) : Result<decimal, string> =
        if String.IsNullOrWhiteSpace text then
            Error(sprintf "not a number: %s" text)
        else
            let normalised = text.Replace(",", ".")

            match
                Decimal.TryParse(
                    normalised,
                    NumberStyles.AllowLeadingSign ||| NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture
                )
            with
            | false, _ -> Error(sprintf "not a number: %s" text)
            | true, parsed when abs parsed > Decimal.MaxValue / pown 10m scale ->
                Error(sprintf "number is too large: %s" text)
            | true, parsed ->
                let scaled = parsed * (pown 10m scale)

                if scaled <> Decimal.Truncate scaled then
                    Error(sprintf "more than %d decimal places: %s" scale text)
                else
                    Ok parsed

module Money =
    // Amounts are stored as a 64-bit count of minor units.
    let private largestStorable = decimal Int64.MaxValue / 100m

    let parse (currency: Currency) (text: string) : Result<Money, string> =
        match Decimal.parse 2 text with
        | Ok amount when abs amount > largestStorable -> Error(sprintf "amount is too large: %s" text)
        | Ok amount -> Ok(Money(amount, currency))
        | Error reason -> Error reason

    let add (left: Money) (right: Money) : Result<Money, MoneyError> =
        match (left, right) with
        | Money(leftValue, leftCurrency), Money(rightValue, rightCurrency) ->
            if leftCurrency <> rightCurrency then
                Error(CurrencyMismatch(leftCurrency, rightCurrency))
            else
                Ok(Money(leftValue + rightValue, leftCurrency))

    let subtract (left: Money) (right: Money) : Result<Money, MoneyError> =
        match (left, right) with
        | Money(leftValue, leftCurrency), Money(rightValue, rightCurrency) ->
            if leftCurrency <> rightCurrency then
                Error(CurrencyMismatch(leftCurrency, rightCurrency))
            else
                Ok(Money(leftValue - rightValue, leftCurrency))

    let value (money: Money) : decimal =
        match money with
        | Money(amount, _) -> amount

    let currency (money: Money) : Currency =
        match money with
        | Money(_, code) -> code

type Price = Price of decimal

module Price =
    /// Parses a price, keeping the source precision so a weighted average is not rounded twice.
    let parse (text: string) : Result<Price, string> =
        Decimal.parse 8 text |> Result.map Price

    let weightedAverage (pairs: (Price * Quantity) list) : Price =
        let weighted, shares =
            List.fold
                (fun (weighted: decimal, shares: int) (price, quantity) ->
                    let priceValue =
                        match price with
                        | Price value -> value

                    let count = Quantity.value quantity
                    (weighted + priceValue * decimal count, shares + count))
                (0m, 0)
                pairs

        if shares = 0 then
            match pairs with
            | [] -> Price 0m
            | (price, _) :: _ -> price
        else
            Price(Math.Round(weighted / decimal shares, 6, MidpointRounding.AwayFromZero))

    let value (price: Price) : decimal =
        match price with
        | Price value -> value
