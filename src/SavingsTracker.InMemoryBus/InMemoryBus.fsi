namespace SavingsTracker.InMemoryBus

module InMemoryBus =
    /// Creates an empty bus. Handlers are keyed by message type and run inside send, stopping at the
    /// first failure. A handler's error is reported as a DatabaseError naming the message type; a
    /// handler that throws escapes send.
    val create: unit -> SavingsTracker.Messaging.MessageBus
