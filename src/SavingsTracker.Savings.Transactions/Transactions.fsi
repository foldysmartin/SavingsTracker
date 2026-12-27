namespace SavingsTracker.Savings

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
    /// Interest paid into the account. Cash only: it never affects a security.
    | InterestPayment of date: DateOnly * amount: Money
    /// Tax charged on realised gains. Cash only: it reduces cash and never affects a security.
    | CapitalGainsTax of date: DateOnly * amount: Money

/// The ways storing transactions can fail.
type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError
    /// A sell that takes more shares than the account holds. Carries the security, the shares
    /// held at that point, and how many more were sold than owned, so no position can go below
    /// zero.
    | Oversell of isin: Isin * owned: Quantity * shortfall: int
    /// The account has no creation row, so nothing may be written to it.
    | UnknownAccount of AccountId
    /// A buy, sell or dividend names a security that is not stored, so it may not be written.
    | UnknownSecurity of Isin
    /// The message could not be stored, so nothing may be committed.
    | MessageNotStored of DatabaseError

/// Sent when a savings account is created.
type SavingsAccountCreated =
    {
        /// The account that was created.
        AccountId: AccountId
        /// The currency the account is fixed to.
        Currency: Currency
        /// The account's version, which is 1 for a new account.
        Version: int
    }

/// The ways creating a savings account can fail.
type CreateError =
    /// The account already has a creation row.
    | AlreadyExists of AccountId
    /// The message could not be stored, so nothing may be committed.
    | MessageNotStored of DatabaseError

/// The message sent when transactions were written.
type TransactionsWritten =
    {
        /// The account the transactions were written for.
        AccountId: AccountId
        /// The transactions accepted by the write.
        Transactions: Transaction list
        /// The account's version after the write, as read returns it.
        Version: int
    }

module Transactions =
    /// The SQL that creates the tx_ tables and indexes when absent. Idempotent.
    val schemaScript: string
    /// Stores a savings account's creation row and sends SavingsAccountCreated. The row occupies
    /// version 1 and is hidden from read. Does not commit; the caller owns the unit of work.
    val create:
        send: (Database -> SavingsAccountCreated -> Result<unit, DatabaseError>) ->
        database: Database ->
        accountId: AccountId ->
        currency: Currency ->
            Result<unit, CreateError>
    /// Inserts each transaction, stamping it with a fresh account version and sending the
    /// TransactionsWritten message with the transactions that were written. UnknownAccount when
    /// create has never run for the id. Every amount, fee, tax and ADR fee must be in the currency
    /// the account was created with; otherwise CurrencyMismatch carries that currency and the first
    /// other one, and nothing is inserted or sent. Every security a buy, sell or dividend names must
    /// already be stored (Securities.read finds it); otherwise UnknownSecurity reports the first one
    /// that is not, and nothing is inserted. Cash-only transactions need no security. Nothing is
    /// fetched.
    /// Does not commit; the caller owns the database transaction.
    val apply:
        send: (Database -> TransactionsWritten -> Result<unit, DatabaseError>) ->
        database: Database ->
        accountId: AccountId ->
        transactions: Transaction list ->
            Result<int, TransactionError>
    /// Reads the account's current version and its transactions in insertion order, excluding the
    /// creation row. Read-only: any Query handle, including one from Connection.readDatabase,
    /// serves it.
    val read: database: Query -> accountId: AccountId -> int * Transaction list
