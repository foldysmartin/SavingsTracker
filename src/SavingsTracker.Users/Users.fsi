namespace SavingsTracker.Users

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts

/// The users who own accounts. A user exists from the moment their first account is created, and is
/// never removed. A user is a label on accounts, not a login.
module Users =
    /// The SQL that creates the us_ table when absent. Idempotent.
    val schemaScript: string

    /// Stores the user of a new savings account. Does nothing when the user is already stored. Does
    /// not commit.
    val registerSavingsAccount: database: Database -> created: SavingsAccountCreated -> unit

    /// Stores the user of a new current account. Does nothing when the user is already stored. Does
    /// not commit.
    val registerCurrentAccount: database: Database -> created: CurrentAccountCreated -> unit

    /// Every stored user once, ordered by name. Empty before the first account is created. Read-only:
    /// any Query handle, including one from Connection.readDatabase, serves it.
    val list: database: Query -> NormalizedName list
