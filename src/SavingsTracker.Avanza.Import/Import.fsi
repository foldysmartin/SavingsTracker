namespace SavingsTracker.Avanza.Import

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Messaging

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
    | Storage of string

module Import =
    /// Parses, merges and stores the CSV text for the account on the connection, reporting how
    /// many transactions were inserted. Written transactions are published on the bus, and the
    /// whole import is one database transaction.
    val parse:
        bus: MessageBus ->
        connection: Connection ->
        accountId: AccountId ->
        text: string ->
            Result<int, ImportError list>
