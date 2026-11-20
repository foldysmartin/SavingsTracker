namespace SavingsTracker.Broker

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence

type Transaction =
    | Buy of
        isin: Isin *
        date: DateOnly *
        price: Price *
        cost: Money *
        fee: Money option *
        quantity: Quantity
    | Sell of
        isin: Isin *
        date: DateOnly *
        price: Price *
        proceeds: Money *
        fee: Money option *
        quantity: Quantity
    | Dividend of
        isin: Isin *
        date: DateOnly *
        quantity: Quantity *
        amount: Money *
        tax: Money *
        adrFee: Money
    | Deposit of date: DateOnly * amount: Money
    | LendingInterest of date: DateOnly * amount: Money

type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError

type TransactionOutbound = BrokerId * Transaction list -> unit

module Transactions =
    let schemaScript: string = failwith "not implemented"

    let apply
        (outbound: TransactionOutbound)
        (database: Database)
        (brokerId: BrokerId)
        (transactions: Transaction list)
        : Result<int, TransactionError> =
        ignore outbound
        ignore database
        ignore brokerId
        ignore transactions
        failwith "not implemented"

    let read (database: Database) (brokerId: BrokerId) : int * Transaction list =
        ignore database
        ignore brokerId
        failwith "not implemented"
