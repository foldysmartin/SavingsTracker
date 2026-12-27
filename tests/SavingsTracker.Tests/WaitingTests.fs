namespace SavingsTracker.Tests

open System
open System.Diagnostics
open global.Xunit

/// Contract checks for the retry helper every other test waits with.
module WaitingTests =
    /// A check that fails with its own number until it has been called often enough, then returns that
    /// number.
    let private passingAtCall (passing: int) =
        let mutable calls = 0

        fun () ->
            calls <- calls + 1
            if calls < passing then failwithf "failure %d" calls
            calls

    [<Fact>]
    let ``a check that passes at once is called once`` () =
        Assert.Equal(1, Waiting.within Waiting.limit (passingAtCall 1))

    [<Fact>]
    let ``a check that passes late gives its result`` () =
        Assert.Equal(4, Waiting.within Waiting.limit (passingAtCall 4))

    [<Fact>]
    let ``a check that never passes fails with its last error`` () =
        let mutable calls = 0

        let check () : unit =
            calls <- calls + 1
            failwithf "failure %d" calls

        let error = Assert.ThrowsAny<Exception>(fun () -> Waiting.within (TimeSpan.FromMilliseconds 100.0) check)

        Assert.True(calls > 1, "The check was not retried.")
        Assert.Equal(sprintf "failure %d" calls, error.Message)

    [<Fact>]
    let ``a scenario's check is given up after two seconds`` () =
        let elapsed = Stopwatch.StartNew()

        Assert.ThrowsAny<Exception>(fun () -> Waiting.eventually (fun () -> failwith "never") |> ignore<unit>) |> ignore

        Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds 2.0, Waiting.limit)
