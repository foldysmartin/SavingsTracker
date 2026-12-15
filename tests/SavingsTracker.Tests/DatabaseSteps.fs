namespace SavingsTracker.Tests

open System
open System.IO
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
module CurrentModule = SavingsTracker.Accounts.Current
module SecuritiesModule = SavingsTracker.Securities.Securities
open SavingsTracker.Messaging
open SavingsTracker.InMemoryBus

/// The database and bus every scenario shares. One temporary file per test process; the schema is
/// committed once at startup and the bus is subscribed once. Scenarios isolate themselves by
/// using an account id of their own rather than a database of their own.
module private Shared =
    let path =
        Path.Combine(Path.GetTempPath(), sprintf "savingstracker-shared-%s.db" (Guid.NewGuid().ToString("N")))

    let connection = Persistence.openConnection (ConnectionString path)
    let bus = InMemoryBus.create ()

    let private securities = SecuritiesStub()

    let sources: SavingsTracker.Securities.SecuritySources =
        { OpenFigiUrl = securities.Url; YahooUrl = securities.Url }

    /// Scenarios share securities, and two resolving one new ISIN at once would have the second
    /// fail to store it, so one scenario resolves at a time.
    let resolving = obj ()

    let deleteFiles () =
        for suffix in [ ""; "-wal"; "-shm" ] do
            let candidate = path + suffix
            if File.Exists candidate then File.Delete candidate

    do
        bus.subscribe<TransactionsWritten, OverviewError> (fun writtenTo written ->
            Overview.updateSavings writtenTo written.AccountId written.Transactions)

        bus.subscribe<SavingsAccountCreated, OverviewError> (fun database created ->
            Overview.registerSavingsAccount database created.AccountId created.Currency)

        bus.subscribe<SavingsTracker.Accounts.CurrentAccountCreated, OverviewError> (fun database created ->
            Overview.registerCurrentAccount database created.AccountId created.Currency)

        bus.subscribe<SavingsTracker.Accounts.CashUpdate, OverviewError> (fun database update ->
            Overview.updateCurrent database update)

        bus.subscribe<SavingsTracker.Securities.PriceUpdated, OverviewError> (fun database update ->
            Overview.updatePrice database update)

        bus.subscribe<SavingsTracker.Rates.ExchangeRatesRefreshed, OverviewError> (fun database rates ->
            Overview.updateRates database rates)

        bus.subscribe<TransactionsWritten, SavingsTracker.Overview.AllocationError> (fun database written ->
            SavingsTracker.Overview.Allocations.updateSavings database written)

        bus.subscribe<SavingsTracker.Accounts.CashUpdate, SavingsTracker.Overview.AllocationError> (fun database update ->
            SavingsTracker.Overview.Allocations.updateCurrent database update)

        bus.subscribe<SavingsTracker.Securities.PriceUpdated, SavingsTracker.Overview.AllocationError> (fun database update ->
            SavingsTracker.Overview.Allocations.updatePrice database update)

        bus.subscribe<SavingsTracker.Securities.SecurityCategorised, SavingsTracker.Overview.AllocationError> (fun database categorised ->
            SavingsTracker.Overview.Allocations.updateCategory database categorised)

        bus.subscribe<SavingsTracker.Rates.ExchangeRatesRefreshed, SavingsTracker.Overview.AllocationError> (fun database rates ->
            SavingsTracker.Overview.Allocations.updateRates database rates)

        let work = connection.beginTransaction ()
        work.Database.execute (Transactions.schemaScript, []) |> ignore
        work.Database.execute (Overview.schemaScript, []) |> ignore
        work.Database.execute (CurrentModule.schemaScript, []) |> ignore
        work.Database.execute (SecuritiesModule.schemaScript, []) |> ignore
        work.Database.execute (SavingsTracker.Rates.Rates.schemaScript, []) |> ignore
        work.Database.execute (SavingsTracker.Overview.Allocations.schemaScript, []) |> ignore
        work.commit ()
        AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> deleteFiles ())

/// One scenario's handle on the shared database. TickSpec instantiates a step class per scenario;
/// each gets this view, which owns the unit of work the scenario is driving.
type DatabaseFixture() =
    let mutable current: UnitOfWork option = None

    member _.Connection = Shared.connection

    member _.Bus = Shared.bus

    /// Creates the account through the module that owns it, in its own committed unit of work.
    member this.CreateAccount(accountId: AccountId, currency: Currency) =
        let work = Shared.connection.beginTransaction ()
        let send message = Shared.bus.send work.Database message

        match Transactions.create send work.Database accountId currency with
        | Ok() -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The account could not be created: %A" error

    /// Runs an action that resolves securities itself, such as an import.
    member _.WhileResolving(action: unit -> 'a) : 'a = lock Shared.resolving action

    /// Stores the securities, which a transaction naming one depends on.
    member _.Resolve(isins: Isin list) =
        lock Shared.resolving (fun () ->
            for isin in isins do
                match SecuritiesModule.resolve Shared.sources Shared.bus Shared.connection isin with
                | Ok _ -> ()
                | Error error -> failwithf "The security could not be resolved: %A" error)

    /// The read surface every scenario reads the overview through.
    member _.ReadDatabase: Query = Connection.readDatabase Shared.connection

    /// Reads the account's stored transactions through a unit that is rolled back afterwards, so
    /// the read leaves nothing open and sees the committed state.
    member _.ReadTransactions(accountId: AccountId) : int * Transaction list =
        let work = Shared.connection.beginTransaction ()
        try Transactions.read work.Database accountId
        finally work.rollback ()

    /// Begins a unit of work and keeps it for Commit or Rollback.
    member _.BeginWork() =
        let opened = Shared.connection.beginTransaction ()
        current <- Some opened
        opened

    member _.CurrentWork =
        match current with
        | Some value -> value
        | None -> failwith "The scenario has no unit of work. Add a 'Given a fresh account' step."

    member this.Commit() = this.CurrentWork.commit ()

    /// Discards the pending unit of work.
    member this.Rollback() = this.CurrentWork.rollback ()
