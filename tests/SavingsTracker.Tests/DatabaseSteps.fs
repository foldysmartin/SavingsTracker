namespace SavingsTracker.Tests

open SavingsTracker.Persistence
open SavingsTracker.Broker

/// A fresh in-memory database for one scenario, with one pending transaction at a time.
/// Step definitions own one of these; TickSpec instantiates a step class per scenario.
type DatabaseFixture() =
    let mutable database: Database option = None
    let mutable current: SavingsTracker.Persistence.Transaction option = None

    member this.Open() =
        match Persistence.openConnection (ConnectionString ":memory:") with
        | Connection(openedDatabase, openedTransaction) ->
            // The schema is created and committed before the scenario's work begins, so a
            // rejected unit of work rolls back only its own statements.
            openedDatabase.execute (Transactions.schemaScript, []) |> ignore
            openedDatabase.execute (Overview.schemaScript, []) |> ignore
            openedTransaction.commit ()
            database <- Some openedDatabase
            current <- Some(openedTransaction.beginTransaction ())

    member _.Database =
        match database with
        | Some value -> value
        | None -> failwith "The scenario has no database. Add a 'Given a fresh database' step."

    member _.CurrentTransaction =
        match current with
        | Some value -> value
        | None -> failwith "The scenario has no transaction. Add a 'Given a fresh database' step."

    /// The transaction the next unit of work runs in.
    member this.BeginNext() = this.CurrentTransaction

    member this.Commit() =
        match current with
        | Some open_ ->
            open_.commit ()
            current <- Some(open_.beginTransaction ())
        | None -> ()

    member this.Rollback() =
        match current with
        | Some open_ ->
            open_.rollback ()
            current <- Some(open_.beginTransaction ())
        | None -> ()
