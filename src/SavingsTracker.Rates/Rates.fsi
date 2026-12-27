namespace SavingsTracker.Rates

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence

/// The exchange rates of one day, converting amounts into a single base currency.
type ExchangeRates =
    {
        /// The day of the rates.
        OnDate: DateOnly
        /// The currency every conversion is expressed in.
        BaseCurrency: Currency
        /// Converts an amount into the base currency. Amounts already in the base currency pass
        /// through unchanged; any other currency cross-rates through EUR.
        Convert: Money -> Money
    }

/// The ways refreshing the rates can fail.
type RefreshError =
    /// The feed could not be reached or answered with a failing status.
    | FetchFailed of reason: string
    /// The feed answered but its payload could not be read.
    | ParseFailed of reason: string
    /// The stored rates could not be read or written, or the message could not be sent.
    | StorageFailed of reason: string

/// Sent when a refresh stores a new snapshot, whose rates Rates.exchangeRates reads through the
/// Database the message is sent with.
type ExchangeRatesRefreshed =
    {
        /// The day the stored snapshot is published for.
        OnDate: DateOnly
    }

module Rates =
    /// The SQL that creates the er_ tables and indexes when absent. Idempotent.
    val schemaScript: string

    /// Fetches the feed at url with no transaction open, then stores today's supported quotes as the
    /// snapshot, sends the message and commits, all in one unit of work of its own. A feed that does
    /// not quote every supported currency fails with ParseFailed naming the missing codes, one that
    /// quotes a supported currency at zero or less fails with ParseFailed naming the currency and the
    /// rate, and in both cases nothing is stored or sent. A failed read, write, send or commit is
    /// StorageFailed, and nothing is stored. When the latest stored snapshot with a rate for every
    /// supported currency is already today's, returns it without fetching or sending. When another
    /// refresh stored today's during the fetch, returns that one without storing or sending.
    /// timeout is how long the download may take before it fails with FetchFailed.
    val refreshExchangeRates:
        url: string ->
        timeout: TimeSpan ->
        send: (Database -> ExchangeRatesRefreshed -> Result<unit, DatabaseError>) ->
        connection: Connection ->
            Result<ExchangeRates, RefreshError>

    /// Reads the latest stored snapshot that has a rate for every supported currency and exposes it
    /// as conversions into the given base currency. When none is stored, uses the default rates:
    /// EUR 1, USD 1.10, SEK 11.00 and GBP 0.85, dated 2000-01-01.
    val exchangeRates: database: Query -> baseCurrency: Currency -> ExchangeRates
