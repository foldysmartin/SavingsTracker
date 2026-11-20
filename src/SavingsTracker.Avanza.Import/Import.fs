namespace SavingsTracker.Avanza.Import

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

type ParseError = { Line: int; Reason: string }

type ImportError =
    | ParseFailed of ParseError list
    | UnattachableAdr of isin: Isin * date: DateOnly
    | RedemptionDisagreement of isin: Isin * date: DateOnly * field: string
    | CurrencyMismatch of MoneyError
    | VersionConflict of expected: int * actual: int
    | Storage of string

module Import =
    let parse (connection: Connection) (text: string) : Result<int, ImportError list> =
        ignore connection
        ignore text
        failwith "not implemented"
