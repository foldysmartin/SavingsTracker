namespace SavingsTracker.Messaging

open System
open SavingsTracker.Persistence

/// The error a handler reports, boxed so any handler error type can travel back through send.
type HandlerError = HandlerError of obj

/// The ways dispatching a message can fail.
type SendError = HandlerFailed of messageType: Type * error: HandlerError

/// A typed publish/subscribe bus. Handlers append in registration order; nothing is ever removed.
type MessageBus =
    /// Delivers the message to every handler registered for its type, stopping at the first
    /// failure. Ok () when no handler is registered. A handler that throws escapes send.
    abstract send<'a>: database: Database -> message: 'a -> Result<unit, SendError>
    /// Appends the handler that receives messages of type 'a. Any error the handler reports is
    /// boxed into HandlerError, so handlers keep their own error type and send reports
    /// HandlerFailed.
    abstract subscribe<'a, 'error>: handler: (Database -> 'a -> Result<unit, 'error>) -> unit
