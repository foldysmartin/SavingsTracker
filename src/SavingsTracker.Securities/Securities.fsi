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

/// The kind of holding a security is counted as.
type Category =
    /// Money held as cash.
    | Cash
    /// Bonds and bond funds.
    | Bonds
    /// Stocks and stock funds.
    | Stocks
    /// Gold.
    | Gold
    /// Managed futures (commodity trading advisor) funds.
    | Cta

/// One value for each category.
type CategoryTable<'a> =
    {
        /// The value for Cash.
        Cash: 'a
        /// The value for Bonds.
        Bonds: 'a
        /// The value for Stocks.
        Stocks: 'a
        /// The value for Gold.
        Gold: 'a
        /// The value for Cta.
        Cta: 'a
    }

/// Reads and builds per-category tables.
module CategoryTable =
    /// The field of the table that belongs to the category.
    val get: category: Category -> table: CategoryTable<'a> -> 'a

    /// Builds a table by calling the function exactly once for each category.
    val init: create: (Category -> 'a) -> CategoryTable<'a>

/// A stored security.
type Security =
    {
        /// The ISIN that identifies the security.
        Isin: Isin
        /// The name the listing service returned, stored once and never updated.
        Name: string
        /// The latest price, or Unquoted.
        Quote: Quote
        /// The category the security is counted as, or None while it is uncategorised.
        Category: Category option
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

/// Sent when a security is stored with a guessed category, after PriceUpdated when the security
/// has a price.
type SecurityCategorised =
    {
        /// The security that was categorised.
        Isin: Isin
        /// The category it was given.
        Category: Category
    }

/// The external services securities are looked up in, and how long to wait for them.
type SecuritySources =
    {
        /// The base address of the listing service (OpenFIGI).
        OpenFigiUrl: string
        /// The base address of the quote service (Yahoo).
        YahooUrl: string
        /// How long one request to either service may take before it fails with FetchFailed.
        Timeout: TimeSpan
    }

/// The ways changing a security's category can fail.
type CategoryError =
    /// No security with the ISIN is stored.
    | UnknownSecurity of Isin
    /// The message could not be stored, so nothing may be committed.
    | MessageNotStored of DatabaseError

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
    /// The security, or a message about it, could not be stored, or the security could not be read
    /// back.
    | StorageFailed of isin: Isin * reason: string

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
/// unit of work, so work done before a failure is never lost or fetched again; its messages are
/// sent through that unit of work, and a failed send rolls the security back. Reads never
/// fetch. Every request to either service names the client as price-client/1.0.
module Securities =
    /// The SQL that creates the se_ tables and indexes when absent. Idempotent.
    val schemaScript: string

    /// Reads a stored security, priced or unquoted. Never fetches.
    val read: database: Query -> isin: Isin -> Security option

    /// Reads the stored securities among the ISINs, keyed by ISIN. Never fetches; unknown ISINs
    /// are absent from the map.
    val readMany: database: Query -> isins: Isin list -> Map<Isin, Security>

    /// Reads every stored security, priced or unquoted, ordered by name and then ISIN. Never
    /// fetches. A stored row that cannot be read back is left out, as read treats it.
    val list: database: Query -> Security list

    /// Sets a stored security's category and sends SecurityCategorised. Setting the category the
    /// security already has writes and sends nothing. An ISIN that is not stored is
    /// UnknownSecurity; a failed send is MessageNotStored. The caller owns the unit of work and
    /// rolls it back on an error; categorise never commits.
    val categorise:
        send: (Database -> SecurityCategorised -> Result<unit, DatabaseError>) ->
        database: Database ->
        isin: Isin ->
        category: Category ->
            Result<unit, CategoryError>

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
    /// A fetched security is stored with a guessed category. The guess uses the listing service's
    /// security type and the quote service's long name: Common Stock, ADR and Depositary Receipt
    /// are Stocks. An ETP is Bonds when the long name contains Bond, Govt or Treasury; otherwise
    /// Gold for Gold; Cta for Managed Futures or Trend; Cash for Money Market or Liquidity;
    /// otherwise, including without a long name, Stocks. Keywords are matched as whole words, without regard to
    /// case and only for an ETP, in that order. Any other or missing type leaves the security
    /// uncategorised. The guess never fails a resolve, and a refresh never changes the category.
    /// A guess that matches is announced with SecurityCategorised, after PriceUpdated, in the same
    /// unit of work; a failed send rolls the security back and is reported as StorageFailed. No
    /// guess, or a security that is already stored, sends nothing.
    ///
    /// A fetched security is stored with its first price and announced with PriceUpdated, all in
    /// one unit of work that commits on success and rolls back on any error, including a failed
    /// send. When the quote service answers for the symbol with neither a price nor a currency
    /// (both null or left out), the security is stored as Unquoted and returned, with no price and
    /// no PriceUpdated; an answer lacking only one of the two, or without a result, is ParseFailed.
    /// A stored security, priced or unquoted, is returned without any request or event. One that
    /// another caller stores while it is fetched is returned as that caller stored it, and sends
    /// nothing. Exceptions are reported as errors.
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
