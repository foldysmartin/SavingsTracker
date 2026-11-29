namespace SavingsTracker.Accounts

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings

/// One security's position in the overview.
type Security =
    {
        /// The security identifier.
        Isin: Isin
        /// Net shares held; zero for a fully exited position.
        Owned: Quantity
        /// Cumulative buy cost, never reduced by sales.
        TotalCost: Money
        /// Cumulative sell proceeds, never reduced by purchases.
        TotalSold: Money
        /// Dividends received net of tax and ADR fees.
        Dividends: Money
    }

/// An account's current position: cash plus its securities.
type Broker =
    {
        /// The account the overview belongs to.
        Broker: AccountId
        /// Cash held with the account.
        Cash: Money
        /// Every security the account has traded, including fully exited ones.
        Securities: Security list
    }

/// The ways reading or updating an overview can fail.
type OverviewError = CurrencyMismatch of MoneyError

module Overview =
    /// The SQL that creates the ov_ tables when absent. Idempotent.
    val schemaScript: string
    /// Applies the cash and per-security effects of the given transactions. Does not commit.
    val update:
        database: Database ->
        accountId: AccountId ->
        transactions: Transaction list ->
            Result<unit, OverviewError>
    /// Registers an account at zero cash in its currency. Subscribed to SavingsAccountCreated, so
    /// a created account is listed before it has any transaction. Does not commit.
    val register: database: Database -> accountId: AccountId -> currency: Currency -> Result<unit, OverviewError>
    /// Reads the current overview; securities with Owned = 0 are included. Read-only: any Query
    /// handle, including one from Connection.readDatabase, serves it.
    val read: database: Query -> accountId: AccountId -> Broker
    /// Reads every account that has activity, ordered by account id. An account has activity once
    /// it owns a cash row, so an account absent from the result has never had a transaction stored.
    val list: database: Query -> Broker list
