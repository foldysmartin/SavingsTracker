namespace SavingsTracker.Broker

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence

/// A transaction in its parsed, currency-carrying form. Amounts are magnitudes; direction is
/// carried by the case.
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

/// The ways storing transactions can fail.
type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError

/// Called with the broker and the transactions that were written.
type TransactionOutbound = BrokerId * Transaction list -> unit

module Transactions =
    /// The SQL that creates the tx_ tables and indexes when absent. Idempotent.
    val schemaScript: string
    /// Inserts each transaction, stamping it with a fresh broker version and invoking the
    /// outbound with the transactions that were written. Does not commit; the caller owns the
    /// database transaction.
    val apply:
        outbound: TransactionOutbound ->
        database: Database ->
        brokerId: BrokerId ->
        transactions: Transaction list ->
            Result<int, TransactionError>
    /// Reads the broker's current version and its transactions in insertion order.
    val read: database: Database -> brokerId: BrokerId -> int * Transaction list
