namespace SavingsTracker.EmergencyCash

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Overview

/// The ways saving emergency cash can fail.
type EmergencyCashError =
    /// The amount is in another currency than SEK.
    | UnsupportedCurrency of Currency
    /// The amount is less than zero.
    | NegativeAmount of Money

/// The cash each user keeps aside for emergencies, which their allocation leaves out.
module EmergencyCash =
    /// The SQL that creates the ec_ table when absent. Idempotent.
    val schemaScript: string

    /// Stores the user's emergency cash, replacing any earlier amount. Zero is allowed. The currency
    /// is checked before the sign, and nothing is written on an Error. Does not check that the user
    /// has accounts. Does not commit.
    val save: database: Database -> user: NormalizedName -> amount: Money -> Result<unit, EmergencyCashError>

    /// The user's emergency cash in SEK; zero when none is stored. Read-only: any Query handle,
    /// including one from Connection.readDatabase, serves it.
    val read: database: Query -> user: NormalizedName -> Money

    /// The allocation without the user's stored emergency cash. The amount is taken from the Cash
    /// bucket and the total, but never more than the bucket holds: a smaller bucket becomes zero, and
    /// one that is zero or negative stays as it is. Every other value is unchanged. Every share is
    /// the holding's value divided by the new total, unrounded and signed; 0 when that total is zero.
    /// Expects the full allocation of the same user, as Allocations.read returns it. Read-only: any
    /// Query handle, including one from Connection.readDatabase, serves it.
    val adjust: database: Query -> user: NormalizedName -> allocation: Allocation -> Allocation
