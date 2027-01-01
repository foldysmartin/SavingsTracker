namespace SavingsTracker.Accounts

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Securities
open SavingsTracker.Rates

/// What a position is worth, in two currencies.
type Valuation =
    {
        /// Shares owned times the latest price, rounded half away from zero to two decimals, in
        /// the currency the security is priced in. Zero in the account currency when the security
        /// has no price.
        InSecurityCurrency: Money
        /// The same worth in the account currency.
        InAccountCurrency: Money
    }

/// One security's position in the overview.
type Security =
    {
        /// The security identifier.
        Isin: Isin
        /// The name the security is stored under.
        Name: string
        /// Net shares held; zero for a fully exited position.
        Owned: Quantity
        /// Cumulative buy cost, never reduced by sales.
        TotalCost: Money
        /// Cumulative sell proceeds, never reduced by purchases.
        TotalSold: Money
        /// Dividends received net of tax and ADR fees.
        Dividends: Money
        /// What the shares held are worth. Zero in both currencies when none are held or the
        /// security has no price.
        CurrentValue: Valuation
    }

/// A savings account's current position: cash derived from its transactions, plus its securities.
type SavingsAccount =
    {
        /// The account the overview belongs to.
        AccountId: AccountId
        /// The version of the last message about the account that the overview applied; 1 when it has
        /// stored none.
        Version: int
        /// Cash held with the account, derived from its transactions.
        Cash: Money
        /// Every security the account has traded, including fully exited ones.
        Securities: Security list
    }

/// A current account's position: the cash the user last set.
type CurrentAccount =
    {
        /// The account the overview belongs to.
        AccountId: AccountId
        /// The version of the last message about the account that the overview applied; 1 when it has
        /// stored none.
        Version: int
        /// Cash held with the account.
        Cash: Money
    }

/// Any account the overview knows.
type Account =
    | Current of CurrentAccount
    | Savings of SavingsAccount

/// The ways reading or updating an overview can fail.
type OverviewError =
    /// A transaction is in another currency than the account.
    | CurrencyMismatch of MoneyError
    /// A transaction names a security that is not stored.
    | UnknownSecurity of Isin

module Overview =
    /// The SQL that creates the ov_ tables when absent. Idempotent.
    val schemaScript: string
    /// Applies the cash and per-security effects of the written transactions, stores the version the
    /// message carries, and revalues each
    /// position they touch at its stored security's latest price, converting with the latest
    /// exchange rates when the security is priced in another currency than the account.
    /// CurrencyMismatch when a transaction is in another currency than the account, and
    /// UnknownSecurity when a named security is not stored, both with nothing written. Does not
    /// commit.
    val updateSavings:
        database: Database ->
        written: TransactionsWritten ->
            Result<unit, OverviewError>
    /// Records a security's new price on every position holding it and revalues them,
    /// converting with the latest exchange rates. Does nothing for a security no account holds.
    /// Subscribed to PriceUpdated, so it runs in the unit of work that stores the price. Does not
    /// commit.
    val updatePrice: database: Database -> update: PriceUpdated -> unit
    /// Revalues the account side of every position priced in another currency than its account,
    /// with the latest exchange rates. Other positions are left as they are. Subscribed to
    /// ExchangeRatesRefreshed, so it runs in the unit of work that stores the snapshot. Does not
    /// commit.
    val updateRates: database: Database -> rates: ExchangeRatesRefreshed -> unit
    /// Registers a savings account at zero cash in its currency and stores its version. Subscribed to
    /// SavingsAccountCreated, so a created account is listed before it has any transaction. Does
    /// not commit.
    val registerSavingsAccount:
        database: Database ->
        created: SavingsAccountCreated ->
            Result<unit, OverviewError>
    /// Registers a current account at zero cash in its currency and stores its version. Subscribed to
    /// CurrentAccountCreated. Does not commit.
    val registerCurrentAccount:
        database: Database ->
        created: SavingsTracker.Accounts.CurrentAccountCreated ->
            Result<unit, OverviewError>
    /// Mirrors the cash and the version a CashUpdate carried into the overview. Subscribed to
    /// CashUpdate. Does not commit.
    val updateCurrent:
        database: Database ->
        update: SavingsTracker.Accounts.CashUpdate ->
            Result<unit, OverviewError>
    /// Reads the current overview; securities with Owned = 0 are included. Read-only: any Query
    /// handle, including one from Connection.readDatabase, serves it. None when the account was
    /// never created.
    val read: database: Query -> accountId: AccountId -> Account option
    /// Lists the user's accounts, ordered by account name. An account is listed from its creation, before
    /// it has any transaction. Empty for a user without accounts. Read-only: any Query handle,
    /// including one from Connection.readDatabase, serves it.
    val list: database: Query -> user: NormalizedName -> Account list
