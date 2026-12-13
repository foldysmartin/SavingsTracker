namespace SavingsTracker.Securities

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging

/// What is known about a security's price.
type Quote =
    /// The latest stored price, in the currency of the primary listing, and the day it was
    /// fetched.
    | Priced of price: Price * currency: Currency * pricedOn: DateOnly
    /// The quote service knows the security but had no price for it when it was resolved.
    | Unquoted

/// A stored security.
type Security =
    {
        /// The ISIN that identifies the security.
        Isin: Isin
        /// The name the listing service returned, stored once and never updated.
        Name: string
        /// The latest price, or Unquoted.
        Quote: Quote
    }

/// Sent whenever a price row is written: on first resolve and on a refresh that changed the price.
type PriceUpdated =
    {
        /// The security whose price changed.
        Isin: Isin
        /// The new price.
        Price: Price
        /// The currency of the price.
        Currency: Currency
        /// The day the price was fetched.
        PricedOn: DateOnly
    }

/// The base addresses of the external services securities are looked up in.
type SecuritySources =
    {
        /// The base address of the listing service (OpenFIGI).
        OpenFigiUrl: string
        /// The base address of the quote service (Yahoo).
        YahooUrl: string
    }

/// The ways resolving or refreshing a security can fail.
type SecurityError =
    /// The ISIN has no primary listing: its prefix has no exchange list, or the listing service
    /// reports no listing on any exchange in the list.
    | NotFound of Isin
    /// The quote is in a currency the tracker does not support.
    | UnsupportedCurrency of isin: Isin * currency: string
    /// A service answered that it is limiting requests.
    | Throttled of Isin
    /// A service could not be reached or answered with a failing status.
    | FetchFailed of isin: Isin * reason: string
    /// A service answered but its payload could not be read.
    | ParseFailed of isin: Isin * reason: string
    /// The security could not be stored or read back.
    | StorageFailed of isin: Isin * reason: string
    /// A subscriber of PriceUpdated reported an error.
    | BusFailed of messageType: Type * error: HandlerError

/// What a price refresh did with each ISIN it was given.
type RefreshReport =
    {
        /// Securities whose price changed and was stored.
        Updated: Isin list
        /// Securities whose price was fetched and had not changed.
        Unchanged: Isin list
        /// Securities already checked on the day of the refresh.
        AlreadyChecked: Isin list
        /// Securities without a quote, which are never fetched again.
        Unquoted: Isin list
        /// Securities left unfetched because the quote service throttled the run.
        NotAttempted: Isin list
        /// Securities whose refresh failed.
        Failed: SecurityError list
    }

/// Resolves securities by ISIN and keeps their prices current. Each security commits in its own
/// unit of work, so work done before a failure is never lost or fetched again; PriceUpdated
/// handlers run inside that unit of work, and a handler error rolls the security back. Reads
/// never fetch. Every request to either service names the client as price-client/1.0.
module Securities =
    /// The SQL that creates the se_ tables and indexes when absent. Idempotent.
    val schemaScript: string

    /// Reads a stored security, priced or unquoted. Never fetches.
    val read: database: Query -> isin: Isin -> Security option

    /// Reads the stored securities among the ISINs, keyed by ISIN. Never fetches; unknown ISINs
    /// are absent from the map.
    val readMany: database: Query -> isins: Isin list -> Map<Isin, Security>

    /// Returns the stored security, or fetches it when absent: the primary listing comes from the
    /// listing service and the price from the quote service.
    ///
    /// The primary listing is chosen by the ISIN's two-letter prefix, which names an ordered list
    /// of exchanges (OpenFIGI exchange codes): US, CA and KY take US; IE, LU and XS take LN, GR,
    /// IM; NL takes NA, SM; SE takes SS; GB takes LN; DE takes GY; FR takes FP; FI takes FH. The
    /// listing on the earliest exchange in the list is taken. Its quote symbol is the ticker, with
    /// slashes and spaces replaced by dashes, plus the exchange's suffix: none for US, .L (LN),
    /// .DE (GR, GY), .MI (IM), .AS (NA), .MC (SM), .ST (SS), .PA (FP), .HE (FH). A prefix without
    /// a list is NotFound without a request. A failing quote for the chosen listing is reported as
    /// it is; no other listing is tried. The chosen exchange is stored, so a refresh quotes the
    /// same symbol.
    ///
    /// A fetched security is stored with its first price and announced with PriceUpdated, all in
    /// one unit of work that commits on success and rolls back on any error, including a failing
    /// PriceUpdated subscriber. When the quote service answers for the symbol with neither a
    /// price nor a currency (both null or left out), the security is stored as Unquoted and
    /// returned, with no price and no PriceUpdated; an answer lacking only one of the two, or
    /// without a result, is ParseFailed. A stored security, priced or unquoted, is returned
    /// without any request or event. Exceptions are reported as errors.
    val resolve:
        sources: SecuritySources ->
        bus: MessageBus ->
        connection: Connection ->
        isin: Isin ->
            Result<Security, SecurityError>

    /// Resolves each distinct ISIN as resolve does, in order of first appearance. Stored ISINs
    /// are not sent to the listing service, and the others are looked up ten per request. Each
    /// security commits on its own, so a failure never undoes the securities resolved before or
    /// after it. Returns every security, or the errors of the ISINs that failed.
    val resolveMany:
        sources: SecuritySources ->
        bus: MessageBus ->
        connection: Connection ->
        isins: Isin list ->
            Result<Security list, SecurityError list>

    /// Refreshes the stored prices of the given ISINs from the quote service only, one unit of work
    /// per security. A security never resolved is reported as NotFound without a request, and an
    /// Unquoted one as Unquoted, also without a request: it is never fetched again. A priced one
    /// already checked on today is skipped. A fetched price that equals the stored one only moves
    /// its check date; a different price is stored for today and announced with PriceUpdated. A
    /// quote answer with neither price nor currency for a priced security is ParseFailed and keeps
    /// the stored price. The securities checked longest ago go first (ties by ISIN). A throttled
    /// quote stops the run: that security is reported as Throttled and the rest as NotAttempted,
    /// while the ones already refreshed stay committed. Any other failure is reported and the run
    /// continues. today is the day the refresh runs; callers pass DateOnly.FromDateTime
    /// DateTime.Today.
    val refreshPrices:
        sources: SecuritySources ->
        bus: MessageBus ->
        connection: Connection ->
        today: DateOnly ->
        isins: Isin list ->
            RefreshReport
