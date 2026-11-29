namespace SavingsTracker.Broker

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging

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
    /// Interest the broker paid into the account. Cash only: it never affects a security.
    | InterestPayment of date: DateOnly * amount: Money
    /// Tax charged on realised gains. Cash only: it reduces cash and never affects a security.
    | CapitalGainsTax of date: DateOnly * amount: Money

/// The ways storing transactions can fail.
type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError
    /// A sell that takes more shares than the broker holds. Carries the security, the shares
    /// held at that point, and how many more were sold than owned, so no position can go below
    /// zero.
    | Oversell of isin: Isin * owned: Quantity * shortfall: int
    | BusFailed of messageType: Type * error: HandlerError

/// The message sent when transactions were written.
type TransactionsWritten =
    {
        /// The account the transactions were written for.
        AccountId: AccountId
        /// The transactions accepted by the write.
        Transactions: Transaction list
    }

module Transactions =
    /// The SQL that creates the tx_ tables and indexes when absent. Idempotent.
    val schemaScript: string
    /// Inserts each transaction, stamping it with a fresh broker version and sending the
    /// TransactionsWritten message with the transactions that were written. Does not commit; the
    /// caller owns the database transaction.
    val apply:
        send: (TransactionsWritten -> Result<unit, SendError>) ->
        database: Database ->
        accountId: AccountId ->
        transactions: Transaction list ->
            Result<int, TransactionError>
    /// Reads the broker's current version and its transactions in insertion order. Read-only: any
    /// Query handle, including one from Connection.readDatabase, serves it.
    val read: database: Query -> accountId: AccountId -> int * Transaction list
