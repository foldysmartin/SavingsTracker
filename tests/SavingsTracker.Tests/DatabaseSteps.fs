namespace SavingsTracker.Tests

open System
open System.IO
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

/// A database for one scenario, backed by its own temporary file because units of work each open
/// a fresh SQLite connection. The schema is committed up front; each unit of work begins its own
/// transaction. Step definitions own one of these; TickSpec instantiates a step class per scenario.
type DatabaseFixture() =
    let path =
        Path.Combine(Path.GetTempPath(), sprintf "savingstracker-%s.db" (Guid.NewGuid().ToString("N")))

    let connection = Persistence.openConnection (ConnectionString path)
    let mutable current: UnitOfWork option = None

    let deleteFiles () =
        for suffix in [ ""; "-wal"; "-shm" ] do
            let candidate = path + suffix
            if File.Exists candidate then File.Delete candidate

    do
        // The schema is created and committed before the scenario's work begins, so a rejected
        // unit of work rolls back only its own statements.
        let work = connection.beginTransaction ()
        work.Database.execute (Transactions.schemaScript, []) |> ignore
        work.Database.execute (Overview.schemaScript, []) |> ignore
        work.commit ()
        AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> deleteFiles ())

    member _.Connection = connection

    /// The read surface every scenario reads the overview through.
    member _.ReadDatabase: Query = Connection.readDatabase connection

    /// Reads the broker's stored transactions through a unit that is rolled back afterwards, so
    /// the read leaves nothing open and sees the committed state.
    member _.ReadTransactions(brokerId: BrokerId) : int * Transaction list =
        let work = connection.beginTransaction ()
        try Transactions.read work.Database brokerId
        finally work.rollback ()

    /// Begins a transaction for a unit of work and keeps the handle for Commit or Rollback.
    member this.BeginWork() =
        let opened = connection.beginTransaction ()
        current <- Some opened
        opened

    member _.CurrentWork =
        match current with
        | Some value -> value
        | None -> failwith "The scenario has no unit of work. Add a 'Given a fresh database' step."

    member this.CurrentDatabase = this.CurrentWork.Database

    member this.Commit() = this.CurrentWork.commit ()

    /// Discards the pending unit of work.
    member this.Rollback() = this.CurrentWork.rollback ()
