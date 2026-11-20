namespace SavingsTracker.Avanza.Import

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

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
    | VersionConflict of expected: int * actual: int
    | Storage of string

module Import =
    /// Parses, merges and stores the CSV text on the connection, reporting how many
    /// transactions were inserted. The whole import is one database transaction.
    val parse: connection: Connection -> text: string -> Result<int, ImportError list>
