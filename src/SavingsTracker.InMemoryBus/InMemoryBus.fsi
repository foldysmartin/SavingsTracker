namespace SavingsTracker.InMemoryBus

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

module InMemoryBus =
    /// Produces the outbound Transactions.apply invokes, routing written transactions to
    /// the overview update.
    val create:
        database: Database ->
        update:
            (Database -> BrokerId -> Transaction list -> Result<unit, OverviewError>) ->
            TransactionOutbound
