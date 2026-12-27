namespace SavingsTracker.Messaging

open SavingsTracker.Persistence

/// A typed publish/subscribe bus. Handlers append in registration order; nothing is ever removed.
type MessageBus =
    /// Sends the message through the publisher's own Database, so the message and the change it
    /// describes are committed or rolled back together. Ok () when no handler is registered. On
    /// an error the publisher reports an error of its own, and the owner of the unit of work rolls
    /// it back.
    abstract send<'a>: database: Database -> message: 'a -> Result<unit, DatabaseError>
    /// Appends the handler that receives messages of type 'a. Handlers keep their own error type.
    abstract subscribe<'a, 'error>: handler: (Database -> 'a -> Result<unit, 'error>) -> unit
