namespace SavingsTracker.Web

open System
open System.Diagnostics
open System.Threading.Tasks

/// How a wait for the overview ended.
type Followed =
    /// The overview has the version that was saved.
    | Reached
    /// Time ran out. The version is the overview's own; None when it does not know the account yet.
    | Behind of version: int option

/// Messages reach the overview after the save that sent them, so a page waits here before it shows
/// the new figures.
module OverviewWait =
    let private pollInterval = TimeSpan.FromMilliseconds 10.0

    let private limit = TimeSpan.FromSeconds 2.0

    /// Reads the overview's version of an account until it is at least the expected one, for at most
    /// two seconds. A version past the expected one comes from a later save, which includes this one.
    let untilVersion (read: unit -> int option) (expected: int) : Task<Followed> =
        task {
            let elapsed = Stopwatch.StartNew()
            let mutable version = read ()

            // Option orders None before every version.
            while version < Some expected && elapsed.Elapsed < limit do
                do! Task.Delay pollInterval
                version <- read ()

            return if version >= Some expected then Reached else Behind version
        }
