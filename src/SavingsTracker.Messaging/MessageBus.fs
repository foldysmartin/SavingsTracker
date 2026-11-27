namespace SavingsTracker.Messaging

open System
open SavingsTracker.Persistence

type HandlerError = HandlerError of obj

type SendError = HandlerFailed of messageType: Type * error: HandlerError

type MessageBus =
    abstract send<'a>: database: Database -> message: 'a -> Result<unit, SendError>
    abstract subscribe<'a, 'error>: handler: (Database -> 'a -> Result<unit, 'error>) -> unit
