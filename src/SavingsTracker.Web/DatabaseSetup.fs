namespace SavingsTracker.Web

open SavingsTracker.Accounts
open SavingsTracker.EmergencyCash
open SavingsTracker.Overview
open SavingsTracker.Persistence
open SavingsTracker.Rates
open SavingsTracker.Savings
open SavingsTracker.Securities
open SavingsTracker.SqliteBus
open SavingsTracker.TargetAllocation
open SavingsTracker.Users

/// Prepares a database for the modules the app is composed of. A new module's schema script is
/// added here.
module DatabaseSetup =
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
                Users.schemaScript
                EmergencyCash.schemaScript
                TargetAllocation.schemaScript
                SqliteBus.schemaScript
            ] do
            work.Database.execute (script, []) |> ignore

        work.commit ()
