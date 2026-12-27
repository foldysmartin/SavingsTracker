namespace SavingsTracker.Tests.Property

open System
open global.Xunit
open FsCheck.Xunit
open SavingsTracker.Persistence
open SavingsTracker.Accounts
open SavingsTracker.Rates
open SavingsTracker.Savings
open SavingsTracker.Securities
open SavingsTracker.SqliteBus
open SavingsTracker.Tests

/// One thing that happens to a queue: a message is sent and its transaction committed or rolled back,
/// or the worker is replaced by a new one, as when the app restarts.
type QueueStep =
    | Publish
    | RollBack
    | Restart

/// Every message the app sends.
[<RequireQualifiedAccess>]
type AppMessage =
    | SavingsAccount of SavingsAccountCreated
    | CurrentAccount of CurrentAccountCreated
    | Transactions of TransactionsWritten
    | Cash of CashUpdate
    | Price of PriceUpdated
    | Category of SecurityCategorised
    | Rates of ExchangeRatesRefreshed

/// Properties of the durable queue. Each case has a database of its own, because a worker delivers every
/// message in its file and would take those of other tests.
[<Properties(Arbitrary = [| typeof<Generators>; typeof<HistoryGenerators> |])>]
module QueueProperties =
    // One message of each type, so that every case covers all seven.
    [<Property(MaxTest = 25)>]
    let ``every message arrives as it was sent``
        (savingsAccount: SavingsAccountCreated)
        (currentAccount: CurrentAccountCreated)
        (transactions: TransactionsWritten)
        (cash: CashUpdate)
        (price: PriceUpdated)
        (category: SecurityCategorised)
        (rates: ExchangeRatesRefreshed)
        =
        use file = new TemporaryDatabase([ SqliteBus.schemaScript ])
        let bus = SqliteBus.create file.Connection
        let received = ResizeArray<AppMessage>()

        let keep (ofMessage: 'message -> AppMessage) (_: Database) (message: 'message) : Result<unit, string> =
            received.Add(ofMessage message)
            Ok()

        bus.subscribe (keep AppMessage.SavingsAccount)
        bus.subscribe (keep AppMessage.CurrentAccount)
        bus.subscribe (keep AppMessage.Transactions)
        bus.subscribe (keep AppMessage.Cash)
        bus.subscribe (keep AppMessage.Price)
        bus.subscribe (keep AppMessage.Category)
        bus.subscribe (keep AppMessage.Rates)

        let work = file.Connection.beginTransaction ()

        let outcomes =
            [
                bus.send work.Database savingsAccount
                bus.send work.Database currentAccount
                bus.send work.Database transactions
                bus.send work.Database cash
                bus.send work.Database price
                bus.send work.Database category
                bus.send work.Database rates
            ]

        work.commit ()
        Assert.Equal<Result<unit, DatabaseError> list>(List.replicate 7 (Ok()), outcomes)

        (
            use running = new RunningBus(bus)
            running.UntilHandled file.Connection
        )

        Assert.Empty(Numbered.errors file)

        Assert.Equal<AppMessage list>(
            [
                AppMessage.SavingsAccount savingsAccount
                AppMessage.CurrentAccount currentAccount
                AppMessage.Transactions transactions
                AppMessage.Cash cash
                AppMessage.Price price
                AppMessage.Category category
                AppMessage.Rates rates
            ],
            List.ofSeq received
        )

    [<Property(MaxTest = 25)>]
    let ``committed messages are delivered once and in order whatever is rolled back or restarted``
        (steps: QueueStep list)
        =
        use file = new TemporaryDatabase(Numbered.schemaScripts)
        let bus = Numbered.recordingBus file.Connection
        let start () = new RunningBus(Numbered.recordingBus file.Connection)

        let perform (worker: RunningBus) (number: int, step: QueueStep) : RunningBus =
            match step with
            | Publish ->
                Numbered.publish bus file.Connection [ number ]
                worker
            | RollBack ->
                let work = file.Connection.beginTransaction ()
                Assert.Equal(Ok(), bus.send work.Database ({ Number = number }: Numbered.Numbered))
                work.rollback ()
                worker
            | Restart ->
                (worker :> IDisposable).Dispose()
                start ()

        let numbered = List.indexed steps

        (
            use running = numbered |> List.fold perform (start ())
            running.UntilHandled file.Connection
        )

        let committed = numbered |> List.filter (fun (_, step) -> step = Publish) |> List.map (fst >> string)
        Assert.Equal<string list>(committed, Numbered.effects file)
