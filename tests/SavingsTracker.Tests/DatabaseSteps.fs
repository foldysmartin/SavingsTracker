namespace SavingsTracker.Tests

open SavingsTracker.Persistence
open SavingsTracker.Broker

/// A fresh in-memory database for one scenario. The schema is committed up front; each unit of
/// work begins its own transaction. Step definitions own one of these; TickSpec instantiates a
/// step class per scenario.
type DatabaseFixture() =
    let mutable database: Database option = None
    let mutable current: SavingsTracker.Persistence.Transaction option = None

    member this.Open() =
        match Persistence.openConnection (ConnectionString ":memory:") with
        | Connection(openedDatabase, openedTransaction) ->
            // The schema is created and committed before the scenario's work begins, so a
            // rejected unit of work rolls back only its own statements.
            let schemaTransaction = openedTransaction.beginTransaction ()
            openedDatabase.execute (Transactions.schemaScript, []) |> ignore
            openedDatabase.execute (Overview.schemaScript, []) |> ignore
            schemaTransaction.commit ()
            database <- Some openedDatabase
            current <- Some openedTransaction

    member _.Database =
        match database with
        | Some value -> value
        | None -> failwith "The scenario has no database. Add a 'Given a fresh database' step."

    /// The handle a unit of work begins its transaction from.
    member _.CurrentTransaction =
        match current with
        | Some value -> value
        | None -> failwith "The scenario has no transaction. Add a 'Given a fresh database' step."

    /// Begins a transaction for a unit of work and keeps the handle for Commit or Rollback.
    member this.BeginWork() =
        let opened = this.CurrentTransaction.beginTransaction ()
        current <- Some opened
        opened

    member this.Commit() =
        this.CurrentTransaction.commit ()

    /// Discards the pending unit of work.
    member this.Rollback() =
        this.CurrentTransaction.rollback ()
