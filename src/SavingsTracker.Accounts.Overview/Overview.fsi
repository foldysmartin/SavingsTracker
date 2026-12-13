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
    /// A position in another currency than its account could not be converted.
    | ExchangeRate of ExchangeRateError

module Overview =
    /// The SQL that creates the ov_ tables when absent. Idempotent.
    val schemaScript: string
    /// Applies the cash and per-security effects of the given transactions, and revalues each
    /// position they touch at its stored security's latest price, converting with the latest
    /// stored exchange rates when the security is priced in another currency than the account.
    /// UnknownSecurity, with nothing written, when a named security is not stored. ExchangeRate
    /// when a conversion has no rate to use; the caller rolls back. Does not commit.
    val updateSavings:
        database: Database ->
        accountId: AccountId ->
        transactions: Transaction list ->
            Result<unit, OverviewError>
    /// Records a security's new price on every position holding it and revalues them,
    /// converting with the latest stored exchange rates. Does nothing for a security no account
    /// holds. Subscribed to PriceUpdated, so it runs in the unit of work that stores the price.
    /// ExchangeRate when a conversion has no rate to use; the caller rolls back. Does not commit.
    val updatePrice: database: Database -> update: PriceUpdated -> Result<unit, OverviewError>
    /// Revalues the account side of every position priced in another currency than its account,
    /// with the converters the message carries. Other positions are left as they are. Subscribed
    /// to ExchangeRatesRefreshed, so it runs in the unit of work that stores the snapshot.
    /// ExchangeRate when a converter has no rate to use; the caller rolls back. Does not commit.
    val updateRates: database: Database -> rates: ExchangeRatesRefreshed -> Result<unit, OverviewError>
    /// Registers a savings account at zero cash in its currency. Subscribed to
    /// SavingsAccountCreated, so a created account is listed before it has any transaction. Does
    /// not commit.
    val registerSavingsAccount:
        database: Database ->
        accountId: AccountId ->
        currency: Currency ->
            Result<unit, OverviewError>
    /// Registers a current account at zero cash in its currency. Subscribed to
    /// CurrentAccountCreated. Does not commit.
    val registerCurrentAccount:
        database: Database ->
        accountId: AccountId ->
        currency: Currency ->
            Result<unit, OverviewError>
    /// Mirrors the cash a CashUpdate carried into the overview. Subscribed to CashUpdate. Does not
    /// commit.
    val updateCurrent:
        database: Database ->
        update: SavingsTracker.Accounts.CashUpdate ->
            Result<unit, OverviewError>
    /// Reads the current overview; securities with Owned = 0 are included. Read-only: any Query
    /// handle, including one from Connection.readDatabase, serves it. None when the account was
    /// never created.
    val read: database: Query -> accountId: AccountId -> Account option
    /// Lists every created account, ordered by account id. An account is created once it owns a
    /// cash row, so an account absent from the result was never created.
    val list: database: Query -> Account list
