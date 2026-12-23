namespace SavingsTracker.Rates

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence

/// The exchange rates stored for one day, converting amounts into a single base currency.
type ExchangeRates =
    {
        /// The day the stored snapshot publishes.
        OnDate: DateOnly
        /// The currency every conversion is expressed in.
        BaseCurrency: Currency
        /// Converts an amount into the base currency. Amounts already in the base currency pass
        /// through unchanged; any other currency cross-rates through EUR.
        Convert: Money -> Result<Money, ExchangeRateError>
    }

/// The ways reading a stored rate can fail.
and ExchangeRateError =
    /// No snapshot is stored, not even the default rates.
    | NoSnapshot
    /// The snapshot has no rate for the given currency.
    | MissingRate of Currency

/// The ways refreshing the rates can fail.
type RefreshError =
    /// The feed could not be reached or answered with a failing status.
    | FetchFailed of reason: string
    /// The feed answered but its payload could not be read.
    | ParseFailed of reason: string
    /// The snapshot could not be stored or read back.
    | StorageFailed of reason: string

/// Sent after a refresh stores a new snapshot: one converter into each supported currency.
type ExchangeRatesRefreshed =
    {
        /// The day the stored snapshot is published for.
        OnDate: DateOnly
        /// The converter into each supported currency, keyed by its base currency.
        Rates: CurrencyTable<ExchangeRates>
    }

module Rates =
    /// The SQL that creates the er_ tables and indexes when absent, and stores default rates dated
    /// 2000-01-01 when no rates are stored. Idempotent.
    val schemaScript: string

    /// Fetches the feed at url, stores today's supported quotes as the snapshot, and sends the
    /// resulting rates. A feed that does not quote every supported currency fails with
    /// ParseFailed naming the missing codes, and nothing is stored or sent. A failed send is
    /// StorageFailed. Returns the stored snapshot when it is already today's without fetching or
    /// sending. Does not commit; the caller owns the database transaction.
    val refreshExchangeRates:
        url: string ->
        send: (Database -> ExchangeRatesRefreshed -> Result<unit, DatabaseError>) ->
        database: Database ->
            Result<ExchangeRates, RefreshError>

    /// Reads the latest stored snapshot and exposes it as conversions into the given base currency.
    val exchangeRates: database: Query -> baseCurrency: Currency -> Result<ExchangeRates, ExchangeRateError>
