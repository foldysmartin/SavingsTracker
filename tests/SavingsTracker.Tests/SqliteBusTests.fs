namespace SavingsTracker.Tests

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Threading.Tasks
open global.Xunit
open Microsoft.Data.Sqlite
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Accounts
open SavingsTracker.SqliteBus
open SavingsTracker.Tests.Property

/// Limits how long a test waits for work on another thread.
module Waiting =
    /// Longer than any wait that succeeds, including SQLite's own five seconds for a lock.
    let limit = TimeSpan.FromSeconds 20.0

    let until (expectation: string) (condition: unit -> bool) : unit =
        if not (SpinWait.SpinUntil(condition, limit)) then
            failwithf "Gave up waiting until %s." expectation

/// The numbered messages the queue tests send, and what their handlers leave in the database.
module Numbered =
    type Numbered = { Number: int }

    let schemaScripts =
        [
            SqliteBus.schemaScript
            "create table effect (id integer primary key autoincrement, note text not null)"
        ]

    let record (database: Database) (note: string) : unit =
        database.execute ("insert into effect (note) values (@note)", [ "@note", note :> obj ]) |> ignore

    /// Sends the messages in one transaction and commits it.
    let publish (bus: SqliteBus) (connection: Connection) (numbers: int list) : unit =
        let work = connection.beginTransaction ()

        for number in numbers do
            Assert.Equal(Ok(), bus.send work.Database { Number = number })

        work.commit ()

    /// A bus whose only handler records the number of each message.
    let recordingBus (connection: Connection) : SqliteBus =
        let bus = SqliteBus.create connection

        bus.subscribe<Numbered, string> (fun database message ->
            record database (string message.Number)
            Ok())

        bus

    let private column (name: string) (sql: string) (file: TemporaryDatabase) : string list =
        (Connection.readDatabase file.Connection).query (sql, []) |> List.map (fun row -> string row.[name])

    /// The notes the handlers committed, oldest first.
    let effects = column "note" "select note from effect order by id"

    let pendingPayloads = column "payload" "select payload from mq_message where error is null order by id"

    /// The errors of the messages set aside, oldest first.
    let errors = column "error" "select error from mq_message where error is not null and failed_at is not null order by id"

/// A bus delivering messages in the background. Disposing it stops the delivery and waits for its end.
type RunningBus(bus: SqliteBus) =
    let stopping = new CancellationTokenSource()
    let delivery = bus.run stopping.Token

    /// Waits until every message in the file is delivered or set aside, or the delivery has ended with an
    /// error, which it throws. Handler writes commit with the removal of the message, so all effects can
    /// be read afterwards.
    member _.UntilHandled(file: TemporaryDatabase) : unit =
        Waiting.until "no message is pending" (fun () ->
            delivery.IsCompleted || List.isEmpty (Numbered.pendingPayloads file))

        if delivery.IsCompleted then delivery.GetAwaiter().GetResult()

    interface IDisposable with
        member _.Dispose() =
            stopping.Cancel()
            delivery.WaitAsync(Waiting.limit).GetAwaiter().GetResult()
            stopping.Dispose()

/// Two message types whose short name is the same.
module First =
    type Renamed = { Number: int }

module Second =
    type Renamed = { Number: int }

/// Contract checks for the durable bus (ADR 0004). Each fact has a database of its own: the facts
/// check the exact contents of the queue, and a worker delivers every message in its file, including
/// those of other tests.
module SqliteBusTests =
    open Numbered

    let private newDatabase () = new TemporaryDatabase(schemaScripts)

    [<Fact>]
    let ``a committed message is stored and a rolled-back one is not`` () =
        use file = newDatabase ()
        let bus = SqliteBus.create file.Connection
        let discarded = file.Connection.beginTransaction ()
        Assert.Equal(Ok(), bus.send discarded.Database { Number = 1 })
        discarded.rollback ()

        publish bus file.Connection [ 2 ]

        Assert.Equal<string list>([ """{"Number":2}""" ], pendingPayloads file)

    // Messages wait in the file while the app is upgraded, so the stored form may not change unnoticed.
    [<Fact>]
    let ``a message is stored as JSON under the short name of its type`` () =
        use file = newDatabase ()
        let bus = SqliteBus.create file.Connection
        let update: CashUpdate = { AccountId = Valid.accountId "Savings A"; Cash = Valid.money SEK 10.00m; Version = 4 }
        let work = file.Connection.beginTransaction ()

        Assert.Equal(Ok(), bus.send work.Database update)
        work.commit ()

        let stored =
            (Connection.readDatabase file.Connection).querySingle ("select type, payload, error from mq_message", [])

        let expected: Row =
            Map.ofList
                [
                    "type", "CashUpdate" :> obj
                    "payload",
                    """{"AccountId":"Savings A","Cash":{"Case":"Money","Fields":[10.00,{"Case":"SEK"}]},"Version":4}""" :> obj
                    "error", DBNull.Value :> obj
                ]

        Assert.Equal(Some expected, stored)

    [<Fact>]
    let ``a message SQLite rejects is a database error with SQLite's reason`` () =
        use file = new TemporaryDatabase([])
        let bus = SqliteBus.create file.Connection
        let work = file.Connection.beginTransaction ()

        match bus.send work.Database { Number = 1 } with
        | Error(DatabaseError reason) -> Assert.Contains("no such table: mq_message", reason)
        | Ok() -> failwith "Expected the send to fail without the mq_ table."

        work.rollback ()

    [<Fact>]
    let ``the handlers of each message run in registration order and the message is removed`` () =
        use file = newDatabase ()
        let bus = SqliteBus.create file.Connection

        for name in [ "first"; "second"; "third" ] do
            bus.subscribe<Numbered, string> (fun database message ->
                record database (sprintf "%s %d" name message.Number)
                Ok())

        publish bus file.Connection [ 1; 2 ]
        use running = new RunningBus(bus)
        running.UntilHandled file

        Assert.Equal<string list>(
            [ "first 1"; "second 1"; "third 1"; "first 2"; "second 2"; "third 2" ],
            effects file
        )

        Assert.Empty(errors file)

    [<Fact>]
    let ``a bus with nothing to do notices each new message at once`` () =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        use running = new RunningBus(bus)
        let elapsed = Stopwatch.StartNew()

        for number in 1..5 do
            publish bus file.Connection [ number ]
            running.UntilHandled file

        // A page waits two seconds for one message, and this allows as long for each of them.
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds 10.0, sprintf "five messages took %O" elapsed.Elapsed)

    [<Fact>]
    let ``a handler registered while the bus runs receives later messages`` () =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        use running = new RunningBus(bus)
        publish bus file.Connection [ 1 ]
        running.UntilHandled file

        bus.subscribe<Numbered, string> (fun database _ ->
            record database "late"
            Ok())

        publish bus file.Connection [ 2 ]
        running.UntilHandled file

        Assert.Equal<string list>([ "1"; "2"; "late" ], effects file)

    /// Delivers message 1 to a handler that records it, then the given one, then one that must not run,
    /// and message 2 to handlers that all succeed. Returns the error message 1 is set aside with.
    let private errorAfter (schema: string list) (failing: Database -> Result<unit, MoneyError>) : string =
        use file = new TemporaryDatabase(schemaScripts @ schema)
        let bus = recordingBus file.Connection

        bus.subscribe<Numbered, MoneyError> (fun database message ->
            if message.Number = 1 then failing database else Ok())

        bus.subscribe<Numbered, string> (fun database message ->
            record database (sprintf "last %d" message.Number)
            Ok())

        publish bus file.Connection [ 1; 2 ]
        use running = new RunningBus(bus)
        running.UntilHandled file

        Assert.Equal<string list>([ "2"; "last 2" ], effects file)
        Assert.Single(errors file)

    [<Fact>]
    let ``a message whose handler returns an error is set aside with that error`` () =
        let error = errorAfter [] (fun _ -> Error(MoneyError.CurrencyMismatch(SEK, USD)))
        Assert.Contains("CurrencyMismatch (SEK, USD)", error)

    [<Fact>]
    let ``a message whose handler throws is set aside with the exception and where it came from`` () =
        let error = errorAfter [] (fun _ -> invalidOp "the handler broke")
        Assert.Contains("System.InvalidOperationException: the handler broke", error)
        Assert.Contains("SqliteBusTests", error)

    /// SQLite answers this statement by rolling the whole transaction back itself, as it may when the
    /// disk is full.
    let private losingTransaction (database: Database) =
        database.execute ("insert or rollback into taken (id) values (1)", []) |> ignore

    let private taken = [ "create table taken (id integer primary key)"; "insert into taken values (1)" ]

    [<Fact>]
    let ``a message is set aside when SQLite rolls the transaction back and the handler throws`` () =
        let error =
            errorAfter taken (fun database ->
                losingTransaction database
                Ok())

        Assert.Contains("UNIQUE constraint failed: taken.id", error)

    [<Fact>]
    let ``a message is not taken as delivered when its handler hides that SQLite rolled back`` () =
        use file = new TemporaryDatabase(schemaScripts @ taken)
        let bus = recordingBus file.Connection

        bus.subscribe<Numbered, string> (fun database message ->
            if message.Number = 1 then
                try
                    losingTransaction database
                with :? SqliteException ->
                    ()

            Ok())

        publish bus file.Connection [ 1; 2 ]
        use running = new RunningBus(bus)
        running.UntilHandled file

        Assert.Equal<string list>([ "2" ], effects file)
        Assert.Contains("rolled back", Assert.Single(errors file))

    [<Fact>]
    let ``a message of a type nobody subscribes to is set aside`` () =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        let work = file.Connection.beginTransaction ()
        let unknown: First.Renamed = { Number = 1 }
        Assert.Equal(Ok(), bus.send work.Database unknown)
        work.commit ()
        publish bus file.Connection [ 2 ]

        use running = new RunningBus(bus)
        running.UntilHandled file

        Assert.Equal<string list>([ "2" ], effects file)
        Assert.Contains("Renamed", Assert.Single(errors file))

    [<Theory>]
    [<InlineData("not JSON")>]
    [<InlineData("null")>]
    [<InlineData("{}")>]
    [<InlineData("""{"Number":"one"}""")>]
    let ``a message whose payload cannot be read is set aside`` (payload: string) =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        let work = file.Connection.beginTransaction ()

        work.Database.execute (
            "insert into mq_message (type, payload) values ('Numbered', @payload)",
            [ "@payload", payload :> obj ]
        )
        |> ignore

        work.commit ()
        publish bus file.Connection [ 2 ]

        use running = new RunningBus(bus)
        running.UntilHandled file

        Assert.Equal<string list>([ "2" ], effects file)
        Assert.Contains("payload", Assert.Single(errors file))

    [<Fact>]
    let ``subscribing two message types with one short name throws`` () =
        use file = newDatabase ()
        let bus = SqliteBus.create file.Connection
        bus.subscribe<First.Renamed, string> (fun _ _ -> Ok())
        // A second handler of the same type is not a clash.
        bus.subscribe<First.Renamed, string> (fun _ _ -> Ok())

        let error =
            Assert.Throws<InvalidOperationException>(fun () -> bus.subscribe<Second.Renamed, string> (fun _ _ -> Ok()))

        Assert.Contains(string typeof<First.Renamed>, error.Message)
        Assert.Contains(string typeof<Second.Renamed>, error.Message)

    [<Fact>]
    let ``cancelling completes run and leaves later messages pending`` () =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        let running = new RunningBus(bus)
        publish bus file.Connection [ 1 ]
        running.UntilHandled file

        (running :> IDisposable).Dispose()
        publish bus file.Connection [ 2 ]
        (bus.run (CancellationToken true)).WaitAsync(Waiting.limit).GetAwaiter().GetResult()

        Assert.Equal<string list>([ "1" ], effects file)
        Assert.Equal<string list>([ """{"Number":2}""" ], pendingPayloads file)

    /// Waits for a run that must end with an error from SQLite, and returns that error.
    let private faultOf (bus: SqliteBus) : string =
        use stopping = new CancellationTokenSource(Waiting.limit)
        let delivery = bus.run stopping.Token
        Assert.Throws<SqliteException>(fun () -> delivery.GetAwaiter().GetResult()).Message

    [<Fact>]
    let ``run ends with an error of SQLite other than a lock`` () =
        use file = new TemporaryDatabase([])
        Assert.Contains("no such table: mq_message", faultOf (SqliteBus.create file.Connection))

    [<Fact>]
    let ``a failed commit ends run, releases the lock and leaves the message pending`` () =
        use file =
            new TemporaryDatabase(
                schemaScripts
                @ [
                    "create table parent (id integer primary key)"
                    "create table child (parent_id integer references parent (id) deferrable initially deferred)"
                ]
            )

        let bus = recordingBus file.Connection

        // Checked at the commit, where the parent is missing.
        bus.subscribe<Numbered, string> (fun database _ ->
            database.execute ("insert into child (parent_id) values (1)", []) |> ignore
            Ok())

        publish bus file.Connection [ 1 ]

        Assert.Contains("FOREIGN KEY constraint failed", faultOf bus)
        Assert.Empty(effects file)
        Assert.Single(pendingPayloads file) |> ignore

        let work = file.Connection.beginTransaction ()
        work.Database.execute ("insert into parent (id) values (1)", []) |> ignore
        work.commit ()
        use running = new RunningBus(bus)
        running.UntilHandled file
        Assert.Equal<string list>([ "1" ], effects file)

    [<Fact>]
    let ``messages from many threads arrive once each, in the order they were committed`` () =
        use file = new TemporaryDatabase(schemaScripts @ [ "create table published (id integer primary key autoincrement, number text)" ])
        let bus = recordingBus file.Connection
        use running = new RunningBus(bus)
        let publishers, messagesEach = 6, 10
        use ready = new Barrier(publishers)

        // Every third message is rolled back. The others note their commit order in the same transaction.
        let publishFrom publisher =
            ready.SignalAndWait()

            for index in 1..messagesEach do
                let number = publisher * 100 + index
                let work = file.Connection.beginTransaction ()
                Assert.Equal(Ok(), bus.send work.Database { Number = number })
                work.Database.execute ("insert into published (number) values (@number)", [ "@number", number :> obj ]) |> ignore
                if index % 3 = 0 then work.rollback () else work.commit ()

        let threads =
            [|
                for publisher in 1..publishers ->
                    Task.Factory.StartNew((fun () -> publishFrom publisher), TaskCreationOptions.LongRunning)
            |]

        Assert.True(Task.WaitAll(threads, Waiting.limit), "the publishers did not finish")
        running.UntilHandled file

        let published =
            (Connection.readDatabase file.Connection).query ("select number from published order by id", [])
            |> List.map (fun row -> string row.["number"])

        Assert.Equal(publishers * 7, published.Length)
        Assert.Equal<string list>(published, effects file)

    /// Copies the database as a crash would leave it. The -shm file is left out, because SQLite rebuilds
    /// it from the -wal file.
    let private crashCopy (file: TemporaryDatabase) : TemporaryDatabase =
        let copy = new TemporaryDatabase([])

        // The new file's own log must not be applied to the copied content.
        use pooled = new SqliteConnection(sprintf "Data Source=%s" copy.Path)
        SqliteConnection.ClearPool pooled

        for suffix in [ ""; "-wal" ] do
            File.Copy(file.Path + suffix, copy.Path + suffix, true)

        copy

    /// Starts a new worker on the crashed file and sends message 2, which shows that the worker is past
    /// message 1.
    let private assertDeliveredOnceAfterRestart (crashed: TemporaryDatabase) =
        let bus = recordingBus crashed.Connection
        use running = new RunningBus(bus)
        publish bus crashed.Connection [ 2 ]
        running.UntilHandled crashed
        Assert.Equal<string list>([ "1"; "2" ], effects crashed)
        Assert.Empty(errors crashed)

    [<Fact>]
    let ``a message takes effect once when the process stops before, during or after its delivery`` () =
        use file = newDatabase ()
        let bus = recordingBus file.Connection
        use handling = new Barrier(2)

        bus.subscribe<Numbered, string> (fun _ _ ->
            handling.SignalAndWait Waiting.limit |> ignore
            handling.SignalAndWait Waiting.limit |> ignore
            Ok())

        publish bus file.Connection [ 1 ]
        use before = crashCopy file
        use running = new RunningBus(bus)
        Assert.True(handling.SignalAndWait Waiting.limit, "the handler was not called")
        use during = crashCopy file
        Assert.True(handling.SignalAndWait Waiting.limit, "the handler did not go on")
        running.UntilHandled file
        use after = crashCopy file

        Assert.Single(pendingPayloads before) |> ignore
        Assert.Single(pendingPayloads during) |> ignore
        Assert.Empty(pendingPayloads after)

        for crashed in [ before; during; after ] do
            assertDeliveredOnceAfterRestart crashed

/// The threads that SQLite told, with the given error code, that a lock was not released in time.
type LockTimeouts(errorCode: int) =
    let threads = ConcurrentDictionary<int, bool>()

    let watch =
        EventHandler<FirstChanceExceptionEventArgs>(fun _ thrown ->
            match thrown.Exception with
            | :? SqliteException as error when error.SqliteErrorCode = errorCode ->
                threads.[Environment.CurrentManagedThreadId] <- true
            | _ -> ())

    do AppDomain.CurrentDomain.FirstChanceException.AddHandler watch

    member _.UntilOn(count: int) : unit =
        Waiting.until (sprintf "%d threads gave up on a lock" count) (fun () -> threads.Count >= count)

    interface IDisposable with
        member _.Dispose() = AppDomain.CurrentDomain.FirstChanceException.RemoveHandler watch

/// Connections that report a lock sooner than the app's, which wait thirty seconds.
module Impatient =
    let private openWith (settings: string) (file: TemporaryDatabase) : Connection =
        Persistence.openConnection (ConnectionString(sprintf "%s;Default Timeout=1;%s" file.Path settings))

    /// Reports SQLite's code 5 after the busy timeout of five seconds.
    let connectionTo = openWith ""

    /// Shares its cache with the others opened like it. They also lock single tables, and report code 6
    /// after one second.
    let sharedConnectionTo = openWith "Cache=Shared"

    let assertDelivered (numbers: int list) (file: TemporaryDatabase) (running: RunningBus) : unit =
        running.UntilHandled file
        Assert.Equal<string list>(numbers |> List.map string, Numbered.effects file)
        Assert.Empty(Numbered.errors file)

/// The one check that waits out the busy timeout. It is a module of its own so that it runs at the same
/// time as the other bus tests. It has a database of its own, because it locks the whole file.
module SqliteBusBusyTests =
    open Numbered

    [<Fact>]
    let ``a message waits while another connection writes`` () =
        use file = new TemporaryDatabase(schemaScripts)
        let connection = Impatient.connectionTo file
        let bus = recordingBus connection
        publish bus file.Connection [ 1 ]
        let lock = connection.beginTransaction ()
        use timeouts = new LockTimeouts(5)

        use running = new RunningBus(bus)
        timeouts.UntilOn 1
        lock.rollback ()

        Impatient.assertDelivered [ 1 ] file running

/// Contract checks for the durable bus while another transaction locks the database (ADR 0004). Each
/// fact has a database of its own, because it locks the whole file.
module SqliteBusLockTests =
    open Numbered

    let private locked = 6

    let private newDatabase () = new TemporaryDatabase(schemaScripts)

    [<Fact>]
    let ``the search for a message waits while the queue itself is locked`` () =
        use file = newDatabase ()
        let connection = Impatient.sharedConnectionTo file
        let bus = recordingBus connection
        let work = connection.beginTransaction ()
        Assert.Equal(Ok(), bus.send work.Database { Number = 1 })
        use timeouts = new LockTimeouts(locked)

        use running = new RunningBus(bus)
        timeouts.UntilOn 1
        work.commit ()

        Impatient.assertDelivered [ 1 ] file running

    [<Fact>]
    let ``run returns to its caller and can be cancelled while the database is locked`` () =
        use file = newDatabase ()
        let connection = Impatient.sharedConnectionTo file
        let bus = recordingBus connection
        publish bus file.Connection [ 1 ]
        let lock = connection.beginTransaction ()
        use timeouts = new LockTimeouts(locked)
        use stopping = new CancellationTokenSource()

        // Called on another thread, so that a run that does not return fails this fact and not the suite.
        let call = Task.Factory.StartNew((fun () -> bus.run stopping.Token), TaskCreationOptions.LongRunning)
        Assert.True(call.Wait Waiting.limit, "run did not return to its caller")
        timeouts.UntilOn 1
        Assert.False(call.Result.IsCompleted)
        stopping.Cancel()
        Assert.True(call.Result.Wait Waiting.limit, "run did not stop")

        lock.rollback ()
        Assert.Empty(effects file)
        Assert.Single(pendingPayloads file) |> ignore

    [<Fact>]
    let ``two workers that found the same message deliver it once`` () =
        use file = newDatabase ()
        let connection = Impatient.sharedConnectionTo file
        let buses = List.init 2 (fun _ -> recordingBus connection)
        let numbers = [ 1..20 ]
        publish buses.Head file.Connection numbers
        let lock = connection.beginTransaction ()
        use timeouts = new LockTimeouts(locked)

        use running = new RunningBus(buses.[0])
        use _ = new RunningBus(buses.[1])
        // A worker begins a transaction only after it has found a message, so both have found the first.
        timeouts.UntilOn 2
        lock.rollback ()

        Impatient.assertDelivered numbers file running
