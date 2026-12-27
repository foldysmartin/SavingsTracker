namespace SavingsTracker.Web

open System
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open SavingsTracker.Messaging
open SavingsTracker.Persistence
open SavingsTracker.SqliteBus

module LoggedBus =
    /// Sends through the bus and logs a message that cannot be stored. The modules report such a
    /// failure as an error of their own, and not all of them pass the reason on.
    let create (logger: ILogger) (bus: MessageBus) : MessageBus =
        { new MessageBus with
            member _.send<'a> (database: Database) (message: 'a) : Result<unit, DatabaseError> =
                bus.send database message
                |> Result.mapError (fun (DatabaseError reason as error) ->
                    logger.LogError("The message {MessageType} could not be stored: {Reason}", typeof<'a>.Name, reason)
                    error)

            member _.subscribe<'a, 'error>(handler: Database -> 'a -> Result<unit, 'error>) = bus.subscribe handler }

/// Delivers the stored messages for as long as the app runs. When the delivery ends with an error, it
/// logs the error and starts again a second later.
type MessageDeliveryService(bus: SqliteBus, logger: ILogger<MessageDeliveryService>) =
    inherit BackgroundService()

    let restartDelay = TimeSpan.FromSeconds 1.0

    override _.ExecuteAsync(stopping: CancellationToken) : Task =
        task {
            while not stopping.IsCancellationRequested do
                try
                    do! bus.run stopping
                with error ->
                    logger.LogError(error, "The delivery of messages stopped. It starts again shortly.")
                    do! Task.Delay(restartDelay, stopping)
        }
