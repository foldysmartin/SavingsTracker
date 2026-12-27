namespace SavingsTracker.Tests

open System
open System.Threading
open SavingsTracker.Persistence
open SavingsTracker.SqliteBus

/// The messages a database still holds, as the tests look into them.
module MessageQueue =
    let private column (name: string) (sql: string) (connection: Connection) : string list =
        (Connection.readDatabase connection).query (sql, []) |> List.map (fun row -> string row.[name])

    /// The payloads of the messages not delivered yet, oldest first.
    let pendingPayloads (connection: Connection) : string list =
        connection |> column "payload" "select payload from mq_message where error is null order by id"

    /// The errors of the messages set aside, oldest first.
    let errors (connection: Connection) : string list =
        connection |> column "error" "select error from mq_message where error is not null and failed_at is not null order by id"

    /// The types of the messages set aside, oldest first.
    let typesSetAside (connection: Connection) : string list =
        connection |> column "type" "select type from mq_message where error is not null order by id"

    /// Waits until every message is delivered or set aside. Handler writes commit with the removal of
    /// the message, so all effects can be read afterwards.
    let waitUntilHandled (connection: Connection) : unit =
        Waiting.until "no message is pending" (fun () -> List.isEmpty (pendingPayloads connection))

/// A bus delivering messages in the background. Disposing it stops the delivery and waits for its end.
type RunningBus(bus: SqliteBus) =
    let stopping = new CancellationTokenSource()
    let delivery = bus.run stopping.Token

    /// Waits until every message in the database is delivered or set aside, or the delivery has ended
    /// with an error, which it throws.
    member _.UntilHandled(connection: Connection) : unit =
        Waiting.until "no message is pending" (fun () ->
            delivery.IsCompleted || List.isEmpty (MessageQueue.pendingPayloads connection))

        if delivery.IsCompleted then delivery.GetAwaiter().GetResult()

    interface IDisposable with
        member _.Dispose() =
            stopping.Cancel()
            delivery.WaitAsync(Waiting.limit).GetAwaiter().GetResult()
            stopping.Dispose()

/// Makes later saves in a database fail. Each fault is a trigger, so it reaches the app through SQLite,
/// as a real one does. Only for a database of the test's own.
module StorageFault =
    let private trigger = "storage_fault"

    let private run (connection: Connection) (statements: string list) : unit =
        let work = connection.beginTransaction ()

        for statement in statements do
            work.Database.execute (statement, []) |> ignore

        work.commit ()

    /// Has SQLite reject every message of the type, so that its send returns an error.
    let refuseMessages (connection: Connection) (messageType: string) : unit =
        run connection [
            sprintf
                "create trigger %s before insert on mq_message when new.type = '%s'
                 begin select raise(abort, 'no %s can be stored'); end"
                trigger
                messageType
                messageType
        ]

    /// Has the statement, such as "insert on ca_cash", fail, so that the module running it throws. The
    /// error is not a violated constraint, which a module may take for a duplicate.
    let breakWrites (connection: Connection) (statement: string) : unit =
        run connection [
            sprintf "create trigger %s before %s begin insert into broken_disk values (1); end" trigger statement
        ]

    /// Has every transaction that sends a message fail at its commit, where the missing parent is found.
    let breakCommits (connection: Connection) : unit =
        run connection [
            "create table fault_parent (id integer primary key)"
            "create table fault_child (parent_id integer references fault_parent (id) deferrable initially deferred)"
            sprintf "create trigger %s after insert on mq_message begin insert into fault_child values (1); end" trigger
        ]

    let repair (connection: Connection) : unit =
        run connection [ sprintf "drop trigger %s" trigger ]
