namespace SavingsTracker.Tests

open System
open System.Diagnostics
open global.Xunit
open SavingsTracker.Web

/// Contract checks for the wait a page does after a save.
module OverviewWaitTests =
    /// Gives the versions one read at a time, and the last one for every later read.
    let private reading (versions: int option list) =
        let mutable remaining = versions
        let mutable reads = 0

        let read () =
            reads <- reads + 1

            match remaining with
            | [ last ] -> last
            | next :: later ->
                remaining <- later
                next
            | [] -> failwith "A test gives at least one version."

        read, (fun () -> reads)

    let private wait (read: unit -> int option) (expected: int) : Followed =
        (OverviewWait.untilVersion read expected).WaitAsync(Waiting.limit).GetAwaiter().GetResult()

    [<Theory>]
    [<InlineData(3)>]
    [<InlineData(4)>]
    let ``an overview that has the version is read once`` (version: int) =
        let read, reads = reading [ Some version ]

        Assert.Equal(Reached, wait read 3)
        Assert.Equal(1, reads ())

    [<Fact>]
    let ``an overview that reaches the version later is waited for`` () =
        let read, reads = reading [ None; Some 1; Some 2; Some 3 ]

        Assert.Equal(Reached, wait read 3)
        Assert.Equal(4, reads ())

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let ``an overview that stays behind is given up after two seconds`` (accountIsKnown: bool) =
        let version = if accountIsKnown then Some 2 else None
        let read, reads = reading [ version ]
        let elapsed = Stopwatch.StartNew()

        Assert.Equal(Behind version, wait read 3)
        Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds 2.0, Waiting.limit)
        Assert.True(reads () > 2, "The overview was not read again.")
