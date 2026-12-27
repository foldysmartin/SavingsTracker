namespace SavingsTracker.SqliteBus

open System
open System.Collections.Concurrent
open System.IO
open System.Reflection
open System.Text.Json
open System.Text.Json.Serialization
open System.Threading
open System.Threading.Tasks
open Microsoft.Data.Sqlite
open SavingsTracker.Messaging
open SavingsTracker.Persistence

type SqliteBus =
    inherit MessageBus
    abstract run: stopping: CancellationToken -> Task

type private StoredMessage =
    {
        Id: int64
        Type: string
        Payload: string
    }

/// Why a message is set aside.
type private Failure = { MessageId: int64; Reason: string }

/// The mq_message table.
module private Queue =
    let add (database: Database) (messageType: string) (payload: string) : unit =
        database.execute (
            "insert into mq_message (type, payload) values (@type, @payload)",
            [ "@type", messageType :> obj; "@payload", payload :> obj ]
        )
        |> ignore

    let oldestPending (database: Query) : StoredMessage option =
        database.querySingle ("select id, type, payload from mq_message where error is null order by id limit 1", [])
        |> Option.map (fun row ->
            {
                Id = unbox<int64> row.["id"]
                Type = string row.["type"]
                Payload = string row.["payload"]
            })

    let remove (database: Database) (id: int64) : unit =
        database.execute ("delete from mq_message where id = @id", [ "@id", id :> obj ]) |> ignore

    let setAside (database: Database) (failure: Failure) : unit =
        database.execute (
            "update mq_message set error = @error, failed_at = current_timestamp where id = @id",
            [ "@error", failure.Reason :> obj; "@id", failure.MessageId :> obj ]
        )
        |> ignore

module private Json =
    let private options = JsonFSharpOptions.Default().ToJsonSerializerOptions()

    let write (message: 'a) : string = JsonSerializer.Serialize(message, options)

    /// Values with a private constructor are read as they were written, without parsing them again.
    let read (payload: string) : Result<'a, string> =
        try
            JsonSerializer.Deserialize(payload, typeof<'a>, options) |> unbox<'a> |> Ok
        with error ->
            Error(sprintf "The payload could not be read: %O" error)

/// The handlers of one message type, in registration order. They take the stored payload, so that
/// handlers of different types fit in one table.
type private Subscription =
    {
        MessageType: Type
        Handlers: (Database -> string -> Result<unit, string>) list
    }

module private Subscription =
    let private handling (handler: Database -> 'a -> Result<unit, 'error>) (database: Database) (payload: string) =
        Json.read payload
        |> Result.bind (fun message ->
            try
                handler database message |> Result.mapError (sprintf "A handler returned an error: %+A")
            with error ->
                Error(sprintf "A handler threw: %O" error))

    let create (handler: Database -> 'a -> Result<unit, 'error>) : Subscription =
        { MessageType = typeof<'a>; Handlers = [ handling handler ] }

    let append (added: Subscription) (existing: Subscription) : Subscription =
        if existing.MessageType <> added.MessageType then
            invalidOp (
                sprintf
                    "%O and %O are stored under the same name, %s. Rename one of them."
                    existing.MessageType
                    added.MessageType
                    added.MessageType.Name
            )

        { existing with Handlers = existing.Handlers @ added.Handlers }

    /// Runs the handlers, stopping at the first failure.
    let deliver (database: Database) (payload: string) (subscription: Subscription) : Result<unit, string> =
        subscription.Handlers
        |> List.fold (fun outcome handler -> outcome |> Result.bind (fun () -> handler database payload)) (Ok())

module private Polling =
    [<Literal>]
    let IntervalMilliseconds = 10

/// Delivers the messages of one database to the subscriptions, which are keyed by type name.
type private Worker(connection: Connection, subscriptions: ConcurrentDictionary<string, Subscription>) =
    let queue = Connection.readDatabase connection

    /// None when another transaction kept the database locked for longer than SQLite waits.
    let unlessLocked (access: unit -> 'a) : 'a option =
        let sqliteBusy, sqliteLocked = 5, 6

        try
            Some(access ())
        with :? SqliteException as error when error.SqliteErrorCode = sqliteBusy || error.SqliteErrorCode = sqliteLocked ->
            None

    /// Tries until the lock is released. None when stopping is cancelled first.
    let rec beginTransaction (stopping: CancellationToken) : UnitOfWork option =
        match unlessLocked connection.beginTransaction with
        | None when not stopping.IsCancellationRequested -> beginTransaction stopping
        | outcome -> outcome

    /// Commits what the action wrote when it succeeds and rolls it back otherwise. Does nothing when
    /// stopping is cancelled before the transaction begins.
    let inTransaction (stopping: CancellationToken) (action: Database -> Result<unit, Failure>) : Result<unit, Failure> =
        match beginTransaction stopping with
        | None -> Ok()
        | Some work ->
            let outcome =
                try
                    let outcome = action work.Database
                    if Result.isOk outcome then work.commit ()
                    outcome
                with _ ->
                    work.rollback ()
                    reraise ()

            if Result.isError outcome then work.rollback ()
            outcome

    let handle (database: Database) (message: StoredMessage) : Result<unit, string> =
        match subscriptions.TryGetValue message.Type with
        | true, subscription -> Subscription.deliver database message.Payload subscription
        | _ -> Error(sprintf "No handler is registered for messages of type %s." message.Type)

    /// SQLite rolls a transaction back itself after some errors, such as a full disk. When a handler
    /// hides such an error, its writes are gone and the finished transaction refuses to remove the message.
    let remove (database: Database) (message: StoredMessage) : Result<unit, string> =
        try
            Ok(Queue.remove database message.Id)
        with :? InvalidOperationException as error ->
            Error(sprintf "The transaction was rolled back although the handlers reported no error: %O" error)

    let deliverOldest (database: Database) : Result<unit, Failure> =
        // Read again now that no other worker can take it: one may have since the message was found.
        match Queue.oldestPending database with
        | None -> Ok()
        | Some message ->
            handle database message
            |> Result.bind (fun () -> remove database message)
            |> Result.mapError (fun reason -> { MessageId = message.Id; Reason = reason })

    member _.DeliverUntil(stopping: CancellationToken) : unit =
        while not stopping.IsCancellationRequested do
            match unlessLocked (fun () -> Queue.oldestPending queue) |> Option.flatten with
            | None -> stopping.WaitHandle.WaitOne Polling.IntervalMilliseconds |> ignore
            | Some _ ->
                match inTransaction stopping deliverOldest with
                | Ok() -> ()
                | Error failure ->
                    inTransaction stopping (fun database -> Ok(Queue.setAside database failure)) |> ignore

module SqliteBus =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.SqliteBus.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The SqliteBus schema resource is missing.")

        use reader = new StreamReader(stream)
        reader.ReadToEnd()

    let create (connection: Connection) : SqliteBus =
        let subscriptions = ConcurrentDictionary<string, Subscription>()
        let worker = Worker(connection, subscriptions)

        { new SqliteBus with
            member _.send<'a> (database: Database) (message: 'a) : Result<unit, DatabaseError> =
                try
                    Ok(Queue.add database typeof<'a>.Name (Json.write message))
                with :? SqliteException as error ->
                    Error(DatabaseError error.Message)

            member _.subscribe<'a, 'error>(handler: Database -> 'a -> Result<unit, 'error>) =
                let added = Subscription.create handler

                subscriptions.AddOrUpdate(typeof<'a>.Name, added, (fun _ existing -> Subscription.append added existing))
                |> ignore

            // Beginning a transaction can block for half a minute, so the work gets a thread of its own
            // instead of holding up the caller or a thread of the pool.
            member _.run(stopping) =
                Task.Factory.StartNew(
                    (fun () -> worker.DeliverUntil stopping),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                ) }
