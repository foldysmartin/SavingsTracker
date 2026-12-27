namespace SavingsTracker.Tests

open System
open System.Collections.Generic
open System.IO
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Configuration
open global.Xunit
open TickSpec
open SavingsTracker.Authentication

/// The last used step, kept in memory in place of the file. Not synchronized, so that parallel calls
/// rely on the library's lock.
type private StepStore() =
    member val Stored: string option = None with get, set
    member val ReadFails = false with get, set
    member val WriteFails = false with get, set

    member this.Read() =
        if this.ReadFails then raise (IOException "The step cannot be read.") else this.Stored

    member this.Write(step: string) =
        if this.WriteFails then
            raise (IOException "The step cannot be written.")
        else
            this.Stored <- Some step

/// Steps for the authenticator code check. The setting and the last used step live in memory, and the
/// clock is passed in.
type AuthenticatorCodeSteps() =
    let store = StepStore()

    let mutable setting: string option = None
    let mutable loaded: Result<AuthenticatorSecret, SecretError> option = None
    let mutable outcome: Result<Result<unit, CodeError>, IOException> option = None
    let mutable acceptedPerRound: int list = []

    let load () =
        ConfigurationBuilder()
            .AddInMemoryCollection(
                setting
                |> Option.toList
                |> List.map (fun text -> KeyValuePair<string, string | null>("Authentication:AuthenticatorSecret", text))
            )
            .Build()
        |> AuthenticatorCode.load

    let usableSecret () =
        load () |> Result.defaultWith (fun error -> failwithf "Expected a usable secret but got %A" error)

    let mutable secret = lazy (usableSecret ())

    let enter (store: StepStore) (code: string) (time: int64) =
        AuthenticatorCode.verify secret.Value store.Read store.Write (DateTimeOffset.FromUnixTimeSeconds time) code

    /// Enters the code from the given number of threads, released together, and counts the acceptances.
    let acceptedInParallel (threads: int) (code: string) (time: int64) =
        let sharedStore = StepStore()
        use barrier = new Barrier(threads)

        let enterTogether () =
            barrier.SignalAndWait()
            enter sharedStore code time

        Array.init threads (fun _ -> Task.Factory.StartNew(enterTogether, TaskCreationOptions.LongRunning))
        |> Task.WhenAll
        |> _.GetAwaiter().GetResult()
        |> Array.filter Result.isOk
        |> Array.length

    [<Given("the authenticator secret is \"([^\"]*)\"")>]
    member _.GivenTheSecret(text: string) = setting <- Some text

    [<Given("no authenticator secret is configured")>]
    member _.GivenNoSecret() = setting <- None

    [<When("the authenticator secret is loaded")>]
    member _.WhenTheSecretIsLoaded() = loaded <- Some(load ())

    [<Then("the authenticator secret is accepted")>]
    member _.ThenTheSecretIsAccepted() =
        match loaded with
        | Some(Ok _) -> ()
        | other -> failwithf "Expected the secret to be accepted but got %A" other

    [<Then("the authenticator secret is refused with (MissingSecret|MalformedSecret)")>]
    member _.ThenTheSecretIsRefused(expected: string) =
        match loaded with
        | Some(Error error) -> Assert.Equal(expected, string error)
        | other -> failwithf "Expected %s but got %A" expected other

    [<Then("formatting the authenticator secret shows only \"([^\"]*)\"")>]
    member _.ThenFormattingShowsOnly(expected: string) =
        let value = usableSecret ()
        Assert.All([ string value; sprintf "%A" value; sprintf "%+A" value ], fun text -> Assert.Equal(expected, text))

    [<Given("no code has been used")>]
    member _.GivenNoCodeUsed() = store.Stored <- None

    [<Given("the stored step is \"([^\"]*)\"")>]
    member _.GivenTheStoredStep(step: string) = store.Stored <- Some step

    [<Given("reading the stored step fails")>]
    member _.GivenReadingFails() = store.ReadFails <- true

    [<Given("writing the stored step fails")>]
    member _.GivenWritingFails() = store.WriteFails <- true

    [<Given("writing the stored step works again")>]
    member _.GivenWritingWorksAgain() = store.WriteFails <- false

    [<Given("the code \"([^\"]*)\" was accepted at Unix time (\\d+)")>]
    member _.GivenAnAcceptedCode(code: string, time: int64) =
        Assert.Equal<Result<unit, CodeError>>(Ok(), enter store code time)

    [<Given("the app has restarted with the stored step")>]
    member _.GivenARestart() = secret <- lazy (usableSecret ())

    [<Given("the code \"([^\"]*)\" is entered at Unix time (\\d+)")>]
    [<When("the code \"([^\"]*)\" is entered at Unix time (\\d+)")>]
    member _.WhenTheCodeIsEntered(code: string, time: int64) =
        outcome <-
            Some(
                try
                    Ok(enter store code time)
                with :? IOException as failure ->
                    Error failure
            )

    [<Then("the code is accepted")>]
    member _.ThenTheCodeIsAccepted() =
        match outcome with
        | Some(Ok(Ok())) -> ()
        | other -> failwithf "Expected the code to be accepted but got %A" other

    [<Then("the code is refused with (MalformedLastUsedStep|IncorrectCode|CodeAlreadyUsed)")>]
    member _.ThenTheCodeIsRefused(expected: string) =
        match outcome with
        | Some(Ok(Error error)) -> Assert.Equal(expected, string error)
        | other -> failwithf "Expected %s but got %A" expected other

    [<Then("the failure reaches the caller")>]
    member _.ThenTheFailureReachesTheCaller() =
        match outcome with
        | Some(Error _) -> ()
        | other -> failwithf "Expected an exception but got %A" other

    [<Then("the stored step is now \"([^\"]*)\"")>]
    member _.ThenTheStoredStepIs(expected: string) = Assert.Equal(Some expected, store.Stored)

    [<Then("no step is stored")>]
    member _.ThenNoStepIsStored() = Assert.Equal(None, store.Stored)

    [<When("the code \"([^\"]*)\" is entered (\\d+) times in parallel at Unix time (\\d+), in (\\d+) separate rounds")>]
    member _.WhenTheCodeIsEnteredInParallel(code: string, threads: int, time: int64, rounds: int) =
        acceptedPerRound <- List.init rounds (fun _ -> acceptedInParallel threads code time)

    [<Then("the code is accepted exactly (\\d+) time in every round")>]
    member _.ThenAcceptedExactly(expected: int) =
        Assert.All(acceptedPerRound, fun accepted -> Assert.Equal(expected, accepted))
