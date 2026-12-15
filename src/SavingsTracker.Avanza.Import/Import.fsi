namespace SavingsTracker.Avanza.Import

open System
open SavingsTracker.Securities
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Messaging
open SavingsTracker.Rates

/// One row that could not be parsed, with the line it came from.
type ParseError =
    {
        /// The 1-based line number in the CSV, counting the header as line 1.
        Line: int
        /// What was wrong with the row.
        Reason: string
    }

/// The ways an import can fail.
type ImportError =
    | ParseFailed of ParseError list
    | UnattachableAdr of isin: Isin * date: DateOnly
    | RedemptionDisagreement of isin: Isin * date: DateOnly * field: string
    | CurrencyMismatch of MoneyError
    /// A sell that takes more shares than the account holds, with the shares held and the
    /// shortfall, so an operator can see by how much the export exceeds the position.
    | Oversell of isin: Isin * owned: Quantity * shortfall: int
    | VersionConflict of expected: int * actual: int
    /// Transactions the account already holds were rejected again on the retry that dropped them.
    | DuplicatesRemained
    | Storage of string
    /// A security the export names could not be resolved, so nothing was imported.
    | UnresolvedSecurity of isin: Isin * reason: SecurityError
    /// A position in another currency than the account could not be converted, so no transaction
    /// was written.
    | ExchangeRate of ExchangeRateError

module Import =
    /// Parses, merges and stores the CSV text for the account on the connection, reporting how
    /// many transactions were inserted. Written transactions are published on the bus, and the
    /// transactions are written in one database transaction.
    ///
    /// Before that transaction begins, every distinct ISIN a buy, sell or dividend names is
    /// resolved with Securities.resolveMany: a stored security needs no request, and a new one is
    /// fetched from the sources and committed on its own. When any cannot be resolved, nothing is
    /// imported and each failing ISIN is reported as UnresolvedSecurity; the securities that did
    /// resolve stay stored. A failing PriceUpdated subscriber names no ISIN and is reported as
    /// Storage.
    ///
    /// A subscriber that cannot convert a position for want of an exchange rate is reported as
    /// ExchangeRate instead, and no transaction is written.
    val parse:
        sources: SecuritySources ->
        bus: MessageBus ->
        connection: Connection ->
        accountId: AccountId ->
        text: string ->
            Result<int, ImportError list>
