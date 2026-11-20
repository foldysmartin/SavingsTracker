namespace SavingsTracker.InMemoryBus

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

module InMemoryBus =
    let create
        (database: Database)
        (update: Database -> BrokerId -> Transaction list -> Result<unit, OverviewError>)
        : TransactionOutbound =
        ignore database
        ignore update
        failwith "not implemented"
