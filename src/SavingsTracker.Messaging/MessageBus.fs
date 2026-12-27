namespace SavingsTracker.Messaging

open SavingsTracker.Persistence

type MessageBus =
    abstract send<'a>: database: Database -> message: 'a -> Result<unit, DatabaseError>
    abstract subscribe<'a, 'error>: handler: (Database -> 'a -> Result<unit, 'error>) -> unit
