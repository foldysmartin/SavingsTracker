namespace SavingsTracker.Accounts

open SavingsTracker.Shared
open SavingsTracker.Persistence

/// Sent when a current account's cash is set, so the overview can mirror it.
type CashUpdate =
    {
        /// The account whose cash was set.
        AccountId: AccountId
        /// The cash the account now holds.
        Cash: Money
        /// The account's version after the update.
        Version: int
    }

/// Sent when a current account is created, so the overview can register it.
type CurrentAccountCreated =
    {
        /// The account that was created.
        AccountId: AccountId
        /// The currency the account is fixed to.
        Currency: Currency
        /// The account's version, which is 1 for a new account.
        Version: int
    }

/// A current account as this module holds it.
type CurrentAccount =
    {
        /// The account the cash belongs to.
        AccountId: AccountId
        /// Cash held with the account.
        Cash: Money
    }

/// The ways setting current cash can fail.
type CashError =
    /// The account has no cash row, so create has never run for it.
    | UnknownAccount of AccountId
    /// The account is at another version than the caller expected, so its cash was set in between.
    | VersionConflict of expected: int * actual: int
    /// The message could not be stored, so nothing may be committed.
    | MessageNotStored of DatabaseError

/// The ways creating a current account can fail.
type CreateError =
    /// The account already has a cash row.
    | AlreadyExists of AccountId
    /// The message could not be stored, so nothing may be committed.
    | MessageNotStored of DatabaseError

module Current =
    /// The SQL that creates the ca_ tables when absent. Idempotent.
    val schemaScript: string

    /// Stores the account's cash row at zero and sends CurrentAccountCreated. The new account has
    /// version 1. Does not commit.
    val create:
        send: (Database -> CurrentAccountCreated -> Result<unit, DatabaseError>) ->
        database: Database ->
        accountId: AccountId ->
        currency: Currency ->
            Result<unit, CreateError>

    /// Overwrites the stored amount, using the currency fixed at creation, adds one to the account's
    /// version, and always sends CashUpdate — there is no equality check and no event for
    /// "unchanged". UnknownAccount when create has never run. VersionConflict when the account is
    /// not at expectedVersion, with nothing written or sent. Of several updates that expect the same
    /// version, only one can succeed. Does not commit.
    val updateCashAccount:
        send: (Database -> CashUpdate -> Result<unit, DatabaseError>) ->
        database: Database ->
        accountId: AccountId ->
        expectedVersion: int ->
        amount: decimal ->
            Result<unit, CashError>
