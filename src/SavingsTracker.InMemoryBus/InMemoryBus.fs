namespace SavingsTracker.InMemoryBus

open System
open System.Collections.Generic
open SavingsTracker.Messaging
open SavingsTracker.Persistence

/// The handlers registered for one message type, already adapted to the bus's own error type.
/// Immutable: appending returns a new list, so a send that has taken a reference dispatches
/// against a stable snapshot.
type private HandlerList<'a>(handlers: (Database -> 'a -> Result<unit, HandlerError>) list) =
    member _.Append(handler: Database -> 'a -> Result<unit, HandlerError>) : HandlerList<'a> =
        HandlerList<'a>(handlers @ [ handler ])

    member _.Send(database: Database, message: 'a) : Result<unit, SendError> =
        let rec deliver remaining =
            match remaining with
            | [] -> Ok()
            | handler :: rest ->
                match handler database message with
                | Ok() -> deliver rest
                | Error error -> Error(HandlerFailed(typeof<'a>, error))

        deliver handlers

/// Adapts a handler's own error type to the bus's boxed HandlerError.
module private Handler =
    /// Boxes an error for HandlerError. A null error value becomes a NullReferenceException-free
    /// stand-in, because HandlerError carries a non-null object.
    let private errorValue (error: 'error) : obj =
        match box error with
        | null -> obj ()
        | boxed -> boxed

    let boxed (handler: Database -> 'a -> Result<unit, 'error>) : Database -> 'a -> Result<unit, HandlerError> =
        fun database message -> handler database message |> Result.mapError (errorValue >> HandlerError)

module InMemoryBus =
    let create () : MessageBus =
        let gate = obj ()
        let table = Dictionary<Type, objnull>()

        { new MessageBus with
            member _.subscribe<'a, 'error>(handler: Database -> 'a -> Result<unit, 'error>) =
                lock gate (fun () ->
                    let adapted = Handler.boxed handler

                    let updated =
                        match table.TryGetValue typeof<'a> with
                        | true, existing when not (isNull existing) ->
                            (unbox<HandlerList<'a>> existing).Append adapted
                        | _ -> HandlerList<'a> [ adapted ]

                    table.[typeof<'a>] <- box updated)

            member _.send<'a>(database: Database) (message: 'a) : Result<unit, SendError> =
                // Take the current list under the lock; dispatch outside it, against the snapshot.
                let snapshot =
                    lock gate (fun () ->
                        match table.TryGetValue typeof<'a> with
                        | true, existing when not (isNull existing) -> Some(unbox<HandlerList<'a>> existing)
                        | _ -> None)

                match snapshot with
                | None -> Ok()
                | Some registered -> registered.Send(database, message) }
