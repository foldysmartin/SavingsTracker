namespace SavingsTracker.Tests

open System
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
module SecuritiesModule = SavingsTracker.Securities.Securities
open SavingsTracker.SqliteBus
open SavingsTracker.Web
open SavingsTracker.Tests.Property

/// A database file with the tables of every module, and the bus that keeps the overview and the
/// allocations in step with them. Disposing it stops the delivery of messages, then deletes the file.
type TrackerDatabase() =
    let file = new TemporaryDatabase([])
    let bus = SqliteBus.create file.Connection
    let starting = obj ()
    let mutable delivery: RunningBus option = None
    let resolving = obj ()

    do
        Subscriptions.register bus
        DatabaseSetup.applySchemas file.Connection

    member _.Connection = file.Connection

    member _.Bus = bus

    /// Starts delivering messages unless it already does. A web application delivers them itself, so a
    /// scenario that runs one on a database of its own does without this.
    member _.Deliver() : unit =
        lock starting (fun () ->
            if delivery.IsNone then
                delivery <- Some(new RunningBus(bus)))

    /// Runs an action that resolves securities, such as an import. Two resolving one new ISIN at once
    /// would have the second fail to store it, so one resolves at a time.
    member _.WhileResolving(action: unit -> 'a) : 'a = lock resolving action

    interface IDisposable with
        member _.Dispose() =
            delivery |> Option.iter (fun running -> (running :> IDisposable).Dispose())
            (file :> IDisposable).Dispose()

/// What every scenario shares. There is one temporary database per test process, deleted when it exits.
/// Scenarios isolate themselves by using accounts of their own rather than a database of their own.
module Shared =
    let database = new TrackerDatabase()

    let private securities = SecuritiesStub()

    let sources = SecurityServices.sourcesAt securities.Url

    do AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> (database :> IDisposable).Dispose())

/// The database one scenario runs on: the shared one, unless its first step asks for its own. TickSpec
/// gives every step class of a scenario the same instance, and disposes it when the scenario ends.
type ScenarioDatabase() =
    let mutable own: TrackerDatabase option = None
    let mutable isInUse = false

    /// What works on the database, the last one started first.
    let mutable applications: IDisposable list = []

    /// The scenario's database. From the first use on, the scenario can no longer choose another.
    member _.Tracker: TrackerDatabase =
        isInUse <- true
        own |> Option.defaultValue Shared.database

    member _.ChooseOwn() =
        if isInUse then
            failwith "The scenario already uses the shared database. Ask for its own in the first step."

        own <- Some(new TrackerDatabase())

    /// Stops the application when the scenario ends, before the scenario's own database is deleted.
    member _.StoppingAtEnd(application: 'application when 'application :> IDisposable) : 'application =
        applications <- (application :> IDisposable) :: applications
        application

    /// Fails on the shared database. Steps that could change the result of another test call this first.
    member _.RequireOwn() =
        if own.IsNone then
            failwith "This step could change the result of another test. Start the scenario with 'Given a database of its own'."

    interface IDisposable with
        member _.Dispose() =
            for application in applications do
                application.Dispose()

            own |> Option.iter (fun database -> (database :> IDisposable).Dispose())

type DatabaseSteps(scenario: ScenarioDatabase) =
    /// The scenario or its feature says why in a comment.
    [<Given("a database of its own")>]
    member _.GivenADatabaseOfItsOwn() = scenario.ChooseOwn()

/// One scenario's handle on a database, which is the shared one by default. TickSpec instantiates a step
/// class per scenario; each gets this view, which owns the unit of work the scenario is driving. The first
/// use starts the delivery of the database's messages.
type DatabaseFixture(chosen: Lazy<TrackerDatabase>) =
    let mutable current: UnitOfWork option = None

    let tracker =
        lazy
            (let database = chosen.Value
             database.Deliver()
             database)

    new() = DatabaseFixture(lazy Shared.database)

    member _.Connection = tracker.Value.Connection

    member _.Bus = tracker.Value.Bus

    /// Creates the account through the module that owns it, in its own committed unit of work.
    member this.CreateAccount(accountId: AccountId, currency: Currency) =
        let work = tracker.Value.Connection.beginTransaction ()
        match Transactions.create tracker.Value.Bus.send work.Database accountId currency with
        | Ok() -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The account could not be created: %A" error

    /// Runs an action that resolves securities itself, such as an import.
    member _.WhileResolving(action: unit -> 'a) : 'a = tracker.Value.WhileResolving action

    /// Stores the securities, which a transaction naming one depends on.
    member _.Resolve(isins: Isin list) =
        tracker.Value.WhileResolving(fun () ->
            for isin in isins do
                match SecuritiesModule.resolve Shared.sources tracker.Value.Bus tracker.Value.Connection isin with
                | Ok _ -> ()
                | Error error -> failwithf "The security could not be resolved: %A" error)

    /// The read surface every scenario reads the overview through.
    member _.ReadDatabase: Query = Connection.readDatabase tracker.Value.Connection

    /// Reads the account's stored transactions through a unit that is rolled back afterwards, so
    /// the read leaves nothing open and sees the committed state.
    member _.ReadTransactions(accountId: AccountId) : int * Transaction list =
        let work = tracker.Value.Connection.beginTransaction ()
        try Transactions.read work.Database accountId
        finally work.rollback ()

    /// Begins a unit of work and keeps it for Commit or Rollback.
    member _.BeginWork() =
        let opened = tracker.Value.Connection.beginTransaction ()
        current <- Some opened
        opened

    member _.CurrentWork =
        match current with
        | Some value -> value
        | None -> failwith "The scenario has no unit of work. Add a 'Given a fresh account' step."

    member this.Commit() = this.CurrentWork.commit ()

    /// Discards the pending unit of work.
    member this.Rollback() = this.CurrentWork.rollback ()
