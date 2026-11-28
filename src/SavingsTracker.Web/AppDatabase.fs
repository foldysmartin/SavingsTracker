namespace SavingsTracker.Web

open SavingsTracker.Persistence
open SavingsTracker.Messaging

/// The single app-wide database handle and bus. SQLite serialises writes and the app is
/// single-user, so one handle serves every request.
type AppDatabase(connection: Connection, bus: MessageBus) =
    /// The handle units of work begin from.
    member _.Connection = connection
    /// The bus that keeps the overview in step with written transactions.
    member _.Bus = bus
