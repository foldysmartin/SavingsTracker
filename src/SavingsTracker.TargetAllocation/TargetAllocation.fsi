namespace SavingsTracker.TargetAllocation

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Securities

/// The ways saving a target allocation can fail.
type TargetAllocationError =
    /// The targets add up to something else than 100 percent.
    | SumNotWhole of sum: Percentage

/// The share of each category that every user's allocation is compared with.
module TargetAllocation =
    /// The SQL that creates the ta_ table when absent and fills in 100 percent Cash for a target that
    /// was never saved. Idempotent.
    val schemaScript: string

    /// Stores the target, replacing the earlier one. The shares must add up to exactly 100 percent;
    /// nothing is written on an Error. Does not commit.
    val save:
        database: Database ->
        target: CategoryTable<NonNegative<Percentage>> ->
            Result<unit, TargetAllocationError>

    /// The stored target. Expects the schema script to have run. Read-only: any Query handle,
    /// including one from Connection.readDatabase, serves it.
    val read: database: Query -> CategoryTable<NonNegative<Percentage>>
