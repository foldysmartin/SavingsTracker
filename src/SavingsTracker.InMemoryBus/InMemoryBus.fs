namespace SavingsTracker.InMemoryBus

open System
open System.Collections.Generic
open SavingsTracker.Messaging
open SavingsTracker.Persistence

/// The handlers registered for one message type, already adapted to report a DatabaseError.
/// Immutable: appending returns a new list, so a send that has taken a reference dispatches
/// against a stable snapshot.
type private HandlerList<'a>(handlers: (Database -> 'a -> Result<unit, DatabaseError>) list) =
    member _.Append(handler: Database -> 'a -> Result<unit, DatabaseError>) : HandlerList<'a> =
        HandlerList<'a>(handlers @ [ handler ])

    member _.Send(database: Database, message: 'a) : Result<unit, DatabaseError> =
        let rec deliver remaining =
            match remaining with
            | [] -> Ok()
            | handler :: rest -> handler database message |> Result.bind (fun () -> deliver rest)

        deliver handlers

module private Handler =
    /// Handlers run inside send, so an error a handler reports becomes the error of the send.
    let reportingDatabaseError (handler: Database -> 'a -> Result<unit, 'error>) : Database -> 'a -> Result<unit, DatabaseError> =
        fun database message ->
            handler database message
            |> Result.mapError (fun error -> DatabaseError(sprintf "a handler of %s failed: %A" typeof<'a>.Name error))

module InMemoryBus =
    let create () : MessageBus =
        let gate = obj ()
        let table = Dictionary<Type, objnull>()

        { new MessageBus with
            member _.subscribe<'a, 'error>(handler: Database -> 'a -> Result<unit, 'error>) =
                lock gate (fun () ->
                    let adapted = Handler.reportingDatabaseError handler

                    let updated =
                        match table.TryGetValue typeof<'a> with
                        | true, existing when not (isNull existing) ->
                            (unbox<HandlerList<'a>> existing).Append adapted
                        | _ -> HandlerList<'a> [ adapted ]

                    table.[typeof<'a>] <- box updated)

            member _.send<'a>(database: Database) (message: 'a) : Result<unit, DatabaseError> =
                // Take the current list under the lock; dispatch outside it, against the snapshot.
                let snapshot =
                    lock gate (fun () ->
                        match table.TryGetValue typeof<'a> with
                        | true, existing when not (isNull existing) -> Some(unbox<HandlerList<'a>> existing)
                        | _ -> None)

                match snapshot with
                | None -> Ok()
                | Some registered -> registered.Send(database, message) }
