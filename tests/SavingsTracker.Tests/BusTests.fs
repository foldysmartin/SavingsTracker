namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Persistence
open SavingsTracker.Messaging
open SavingsTracker.InMemoryBus

/// Contract checks for the bus, kept as ordinary facts rather than scenarios because they describe
/// a library surface rather than application behaviour (ADR 0004).
module BusTests =
    /// The bus never touches a database while dispatching; a stub stands in for one.
    let private database: Database =
        { new Database with
            member _.execute(_, _) = invalidOp "the bus must not execute statements"
            member _.query(_, _) = invalidOp "the bus must not run queries"
            member _.querySingle(_, _) = invalidOp "the bus must not run queries" }

    [<Fact>]
    let ``sending with no subscriber returns Ok`` () =
        let bus = InMemoryBus.create ()
        Assert.Equal(Ok(), bus.send database 42)

    [<Fact>]
    let ``a failing handler yields HandlerFailed with the message type`` () =
        let bus = InMemoryBus.create ()

        bus.subscribe<int, string> (fun _ _ -> Error "boom")

        match bus.send database 42 with
        | Ok() -> failwith "The send should have failed."
        | Error(HandlerFailed(messageType, HandlerError error)) ->
            Assert.Equal(typeof<int>, messageType)
            Assert.Equal(box "boom", error)

    [<Fact>]
    let ``a send stops at the first failing handler`` () =
        let bus = InMemoryBus.create ()
        let ran = ResizeArray<string>()

        bus.subscribe<int, string> (fun _ _ ->
            ran.Add "first"
            Error "boom")

        bus.subscribe<int, string> (fun _ _ ->
            ran.Add "second"
            Ok())

        bus.send database 42 |> ignore

        Assert.Equal<string list>([ "first" ], List.ofSeq ran)

    [<Fact>]
    let ``handlers run in registration order on every send`` () =
        let bus = InMemoryBus.create ()
        let ran = ResizeArray<string>()

        bus.subscribe<int, string> (fun _ _ -> ran.Add "first"; Ok())
        bus.subscribe<int, string> (fun _ _ -> ran.Add "second"; Ok())
        bus.send database 1 |> ignore
        bus.send database 2 |> ignore

        Assert.Equal<string list>([ "first"; "second"; "first"; "second" ], List.ofSeq ran)

    [<Fact>]
    let ``a handler registered after a send only sees later sends`` () =
        let bus = InMemoryBus.create ()
        let ran = ResizeArray<string>()

        bus.send database 1 |> ignore
        bus.subscribe<int, string> (fun _ _ -> ran.Add "late"; Ok())
        Assert.Empty ran
        bus.send database 2 |> ignore
        Assert.Equal<string list>([ "late" ], List.ofSeq ran)
