namespace SavingsTracker.TargetAllocation

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Overview
open SavingsTracker.Securities

/// The ways saving a target allocation can fail.
type TargetAllocationError =
    /// The targets add up to something else than 100 percent.
    | SumNotWhole of sum: Percentage

/// How far one bucket is from its target. Positive means above it.
type Distance =
    {
        /// The current share minus the target share.
        Share: Percentage
        /// The current value minus the target share of the total, in SEK, rounded half away from
        /// zero to two decimals.
        Value: Money
        /// The share distance divided by the target share; None when the target is zero.
        Drift: Percentage option
    }

/// How far an allocation is from its target.
type AllocationDistance =
    {
        /// One distance per category.
        Categories: CategoryTable<Distance>
        /// The distance of the holdings without a category, whose target is zero.
        Uncategorised: Distance
    }

/// Why the distance from a target cannot be calculated.
type DistanceError =
    /// The allocation's total is less than zero, so its shares have misleading signs.
    | NegativeTotal of total: Money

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

    /// How far the allocation is from the target. When the total is zero, every category is short by
    /// its whole target. Expects amounts in SEK.
    val distance:
        target: CategoryTable<NonNegative<Percentage>> ->
        allocation: Allocation ->
            Result<AllocationDistance, DistanceError>
