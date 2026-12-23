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
    /// Subscribes an update that cannot fail; the bus expects every handler to return a result.
    let private subscribeUnfailing<'message> (bus: MessageBus) (update: Database -> 'message -> unit) : unit =
        bus.subscribe<'message, unit> (fun database message ->
            update database message
            Ok())

    /// Registers every subscription that keeps the overview and the allocations in step with the
    /// other modules. The handlers of one message run in the order they are registered.
    let subscribeReadModels (bus: MessageBus) : unit =
        bus.subscribe<SavingsAccountCreated, OverviewError> (fun database created ->
            Overview.registerSavingsAccount database created.AccountId created.Currency)

        bus.subscribe<CurrentAccountCreated, OverviewError> (fun database created ->
            Overview.registerCurrentAccount database created.AccountId created.Currency)

        bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
            Overview.updateSavings database written.AccountId written.Transactions)

        subscribeUnfailing<TransactionsWritten> bus Allocations.updateSavings

        bus.subscribe<CashUpdate, OverviewError> Overview.updateCurrent
        subscribeUnfailing<CashUpdate> bus Allocations.updateCurrent

        subscribeUnfailing<PriceUpdated> bus Overview.updatePrice
        subscribeUnfailing<PriceUpdated> bus Allocations.updatePrice

        subscribeUnfailing<SecurityCategorised> bus Allocations.updateCategory

        subscribeUnfailing<ExchangeRatesRefreshed> bus Overview.updateRates
        subscribeUnfailing<ExchangeRatesRefreshed> bus Allocations.updateRates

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
