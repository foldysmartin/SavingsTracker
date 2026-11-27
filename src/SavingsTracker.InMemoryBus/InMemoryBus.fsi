namespace SavingsTracker.InMemoryBus

module InMemoryBus =
    /// Creates an empty bus. Handlers are keyed by message type.
    val create: unit -> SavingsTracker.Messaging.MessageBus
