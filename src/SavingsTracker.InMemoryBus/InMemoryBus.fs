namespace SavingsTracker.InMemoryBus

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

module InMemoryBus =
    let create
        (database: Database)
        (update: Database -> BrokerId -> SavingsTracker.Broker.Transaction list -> Result<unit, OverviewError>)
        : TransactionOutbound =
        fun (brokerId, transactions) ->
            match update database brokerId transactions with
            | Ok() -> ()
            | Error(OverviewError.CurrencyMismatch mismatch) ->
                raise (InvalidOperationException(sprintf "Currency mismatch: %A" mismatch))
