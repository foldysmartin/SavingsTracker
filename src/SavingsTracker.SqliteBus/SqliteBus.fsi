namespace SavingsTracker.SqliteBus

open System.Threading
open System.Threading.Tasks
open SavingsTracker.Messaging
open SavingsTracker.Persistence

/// A MessageBus that stores each message in the database it is sent through and delivers it later,
/// from run. Messages are stored under the short name of their type: subscribing two message types
/// that share one throws. A sent message nobody subscribes to is stored too, and set aside by run.
type SqliteBus =
    inherit MessageBus
    /// Delivers pending messages, oldest first, until stopping is cancelled, and then completes. It
    /// works on a thread of its own. Handler writes and the removal of the message are committed
    /// together. A message that has no handlers, cannot be read, or whose handler returns an error or
    /// throws is set aside: its writes are rolled back, it keeps the error, and it is not tried again.
    /// While another transaction locks the database, run keeps trying. Any other fault ends run with
    /// that exception, and the message stays pending.
    /// A cancelled run first finishes the message it is delivering, or its wait for a lock, which
    /// lasts up to about 30 seconds.
    /// Several runs may work on one file. When a handler fails, another run may try the message once
    /// more before it is set aside.
    abstract run: stopping: CancellationToken -> Task

module SqliteBus =
    /// The SQL that creates the mq_ table when absent. Idempotent.
    val schemaScript: string
    /// Creates a bus with no handlers. It delivers the messages stored in the connection's database,
    /// including those left there by an earlier bus.
    val create: connection: Connection -> SqliteBus
