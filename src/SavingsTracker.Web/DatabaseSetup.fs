namespace SavingsTracker.Web

open SavingsTracker.Accounts
open SavingsTracker.Messaging
open SavingsTracker.Overview
open SavingsTracker.Persistence
open SavingsTracker.Rates
open SavingsTracker.Savings
open SavingsTracker.Securities

/// Prepares a database and its bus for the modules the app is composed of. A new module's schema
/// script and subscriptions are added here.
module DatabaseSetup =
    /// Registers every subscription that keeps the overview and the allocations in step with the
    /// other modules. The handlers of one message run in the order they are registered.
    let subscribeReadModels (bus: MessageBus) : unit =
        bus.subscribe<SavingsAccountCreated, OverviewError> (fun database created ->
            Overview.registerSavingsAccount database created.AccountId created.Currency)

        bus.subscribe<CurrentAccountCreated, OverviewError> (fun database created ->
            Overview.registerCurrentAccount database created.AccountId created.Currency)

        bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
            Overview.updateSavings database written.AccountId written.Transactions)

        bus.subscribe<TransactionsWritten, AllocationError> Allocations.updateSavings

        bus.subscribe<CashUpdate, OverviewError> Overview.updateCurrent
        bus.subscribe<CashUpdate, AllocationError> Allocations.updateCurrent

        bus.subscribe<PriceUpdated, OverviewError> Overview.updatePrice
        bus.subscribe<PriceUpdated, AllocationError> Allocations.updatePrice

        bus.subscribe<SecurityCategorised, AllocationError> Allocations.updateCategory

        bus.subscribe<ExchangeRatesRefreshed, OverviewError> Overview.updateRates
        bus.subscribe<ExchangeRatesRefreshed, AllocationError> Allocations.updateRates

    /// Runs every module's schema script in one transaction.
    let applySchemas (connection: Connection) : unit =
        let work = connection.beginTransaction ()

        for script in
            [
                Transactions.schemaScript
                Overview.schemaScript
                Rates.schemaScript
                Securities.schemaScript
                Current.schemaScript
                Allocations.schemaScript
            ] do
            work.Database.execute (script, []) |> ignore

        work.commit ()
