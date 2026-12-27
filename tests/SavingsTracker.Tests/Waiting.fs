namespace SavingsTracker.Tests

open System
open System.Diagnostics
open System.Threading

/// Retries checks on work that another thread finishes. Never call these with a unit of work open: it
/// holds the write lock the other thread may need.
module Waiting =
    let private pollInterval = TimeSpan.FromMilliseconds 10.0

    /// How long a scenario waits for the overview and the allocations to follow a save.
    let private deliveryLimit = TimeSpan.FromSeconds 2.0

    /// Longer than any wait that succeeds, including SQLite's own five seconds for a lock.
    let limit = TimeSpan.FromSeconds 20.0

    /// Runs the check until it returns, and gives back its result. The attempt at the time limit is the
    /// last one, and its exception is the caller's.
    let within (timeLimit: TimeSpan) (check: unit -> 'a) : 'a =
        let elapsed = Stopwatch.StartNew()

        let rec attempt () =
            if elapsed.Elapsed >= timeLimit then
                check ()
            else
                let passed =
                    try
                        Some(check ())
                    with _ ->
                        None

                match passed with
                | Some result -> result
                | None ->
                    Thread.Sleep pollInterval
                    attempt ()

        attempt ()

    /// Runs the check until it returns or two seconds are up.
    let eventually (check: unit -> 'a) : 'a = within deliveryLimit check

    /// Waits until the condition holds, for as long as the limit allows.
    let until (expectation: string) (condition: unit -> bool) : unit =
        within limit (fun () ->
            if not (condition ()) then
                failwithf "Gave up waiting until %s." expectation)

/// Lets a stand-in service hold back its answers until the test releases them, so that several callers
/// are certain to wait for the service at the same time. Disposing it releases them too.
type HeldRequests(expected: int) =
    let arrived = new CountdownEvent(expected)
    let released = new ManualResetEventSlim(false)
    let mutable received = 0

    /// Called by the service for each request it receives. Returns the request's number, from 1, once the
    /// answers are released.
    member _.Hold() : int =
        let number = Interlocked.Increment &received
        arrived.Signal() |> ignore
        released.Wait Waiting.limit |> ignore
        number

    /// Waits until every expected request has arrived.
    member _.WaitForAll() : unit =
        if not (arrived.Wait Waiting.limit) then
            failwith "The service did not receive the expected requests."

    member _.Release() : unit = released.Set()

    interface IDisposable with
        member _.Dispose() = released.Set()
