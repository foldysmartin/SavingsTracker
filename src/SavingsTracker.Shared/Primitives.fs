namespace SavingsTracker.Shared

type Currency =
    | SEK
    | USD
    | EUR
    | GBP

type BrokerId = Broker of string

type Isin = Isin of string

module Isin =
    let parse (text: string) : Result<Isin, string> =
        ignore text
        failwith "not implemented"

    let value (isin: Isin) : string =
        ignore isin
        failwith "not implemented"

type Quantity = Quantity of int

module Quantity =
    let parse (text: string) : Result<Quantity, string> =
        ignore text
        failwith "not implemented"

    let value (quantity: Quantity) : int =
        ignore quantity
        failwith "not implemented"

type Money = Money of value: decimal * currency: Currency

type MoneyError = CurrencyMismatch of left: Currency * right: Currency

module Money =
    let parse (currency: Currency) (text: string) : Result<Money, string> =
        ignore currency
        ignore text
        failwith "not implemented"

    let add (left: Money) (right: Money) : Result<Money, MoneyError> =
        ignore left
        ignore right
        failwith "not implemented"

    let subtract (left: Money) (right: Money) : Result<Money, MoneyError> =
        ignore left
        ignore right
        failwith "not implemented"

    let value (money: Money) : decimal =
        ignore money
        failwith "not implemented"

    let currency (money: Money) : Currency =
        ignore money
        failwith "not implemented"

type Price = Price of decimal

module Price =
    let parse (text: string) : Result<Price, string> =
        ignore text
        failwith "not implemented"

    let weightedAverage (pairs: (Price * Quantity) list) : Price =
        ignore pairs
        failwith "not implemented"

    let value (price: Price) : decimal =
        ignore price
        failwith "not implemented"
