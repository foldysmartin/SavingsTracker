namespace SavingsTracker.Tests

open System
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open Microsoft.AspNetCore.Identity
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.Options
open global.Xunit
open TickSpec
open SavingsTracker.Authentication

/// Steps for the username and password check. The settings live in memory and the clock is passed in.
type CredentialsSteps() =
    let settings = Dictionary<string, string>()
    let attempts = LoginAttempts.create ()
    let start = DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)

    let mutable loaded: Result<Credentials, ConfigurationError> option = None
    let mutable outcome: Result<unit, SignInError> option = None
    let mutable successesPerRound: int list = []

    let configureHash (hash: string) =
        settings["Authentication:PasswordHash"] <- hash

    let load () =
        ConfigurationBuilder()
            .AddInMemoryCollection(settings |> Seq.map (fun pair -> KeyValuePair<string, string | null>(pair.Key, pair.Value)))
            .Build()
        |> Credentials.load

    let credentials =
        lazy (load () |> Result.defaultWith (fun error -> failwithf "Expected usable credentials but got %A" error))

    let correctSignIn =
        {
            Username = "saver"
            Password = "correct horse"
        }

    let signInAt (second: int) (username: string) (password: string) =
        Credentials.verify
            credentials.Value
            attempts
            (start.AddSeconds(float second))
            { Username = username; Password = password }

    let attemptRepeatedly (count: int) (second: int) username password expected =
        for _ in 1..count do
            Assert.Equal<Result<unit, SignInError>>(expected, signInAt second username password)

    /// Signs in from the given number of threads, released together, and counts the successes.
    let successesInParallel (threads: int) =
        let sharedAttempts = LoginAttempts.create ()
        use barrier = new Barrier(threads)

        let signIn () =
            barrier.SignalAndWait()
            Credentials.verify credentials.Value sharedAttempts start correctSignIn

        Array.init threads (fun _ -> Task.Factory.StartNew(signIn, TaskCreationOptions.LongRunning))
        |> Task.WhenAll
        |> _.GetAwaiter().GetResult()
        |> Array.filter Result.isOk
        |> Array.length

    [<Given("the configured username is \"([^\"]*)\"")>]
    member _.GivenTheUsername(username: string) =
        settings["Authentication:Username"] <- username

    [<Given("no username is configured")>]
    member _.GivenNoUsername() =
        settings.Remove "Authentication:Username" |> ignore

    [<Given("the configured password hash is made from \"([^\"]*)\"")>]
    member _.GivenTheHashOf(password: string) =
        configureHash (PasswordHasher<string>().HashPassword("", password))

    [<Given("the configured password hash is made from \"([^\"]*)\" with (\\d+) iterations")>]
    member _.GivenTheHashWithIterations(password: string, iterations: int) =
        let options = Options.Create(PasswordHasherOptions(IterationCount = iterations))
        configureHash (PasswordHasher<string>(options).HashPassword("", password))

    [<Given("no password hash is configured")>]
    member _.GivenNoHash() =
        settings.Remove "Authentication:PasswordHash" |> ignore

    [<Given("the configured password hash is \"([^\"]*)\"")>]
    member _.GivenTheHash(hash: string) = configureHash hash

    [<Given("the configured password hash is (\\d+) bytes starting with (\\d+)")>]
    member _.GivenTheHashBytes(length: int, marker: int) =
        Array.init length (fun index -> if index = 0 then byte marker else 0uy)
        |> Convert.ToBase64String
        |> configureHash

    [<When("the credentials are loaded")>]
    member _.WhenLoaded() = loaded <- Some(load ())

    [<Then("the credentials are accepted")>]
    member _.ThenAccepted() =
        match loaded with
        | Some(Ok _) -> ()
        | other -> failwithf "Expected the credentials to be accepted but got %A" other

    [<Then("the credentials are refused with (MissingUsername|MissingPasswordHash|MalformedPasswordHash)")>]
    member _.ThenRefused(expected: string) =
        match loaded with
        | Some(Error error) -> Assert.Equal(expected, string error)
        | other -> failwithf "Expected %s but got %A" expected other

    [<When("\"([^\"]*)\" signs in with \"([^\"]*)\"")>]
    member _.WhenSigningIn(username: string, password: string) =
        outcome <- Some(signInAt 0 username password)

    [<Given("\"([^\"]*)\" has made (\\d+) failed attempts at second (\\d+)")>]
    member _.GivenFailedAttempts(username: string, count: int, second: int) =
        attemptRepeatedly count second username "wrong horse" (Error IncorrectCredentials)

    [<Given("\"([^\"]*)\" has made (\\d+) successful attempts at second (\\d+)")>]
    member _.GivenSuccessfulAttempts(username: string, count: int, second: int) =
        attemptRepeatedly count second username "correct horse" (Ok())

    [<Given("\"([^\"]*)\" has been refused (\\d+) times at second (\\d+)")>]
    member _.GivenRefusedAttempts(username: string, count: int, second: int) =
        attemptRepeatedly count second username "correct horse" (Error TooManyAttempts)

    [<When("\"([^\"]*)\" signs in correctly at second (\\d+)")>]
    member _.WhenSigningInCorrectly(username: string, second: int) =
        outcome <- Some(signInAt second username "correct horse")

    [<Then("the sign-in succeeds")>]
    member _.ThenTheSignInSucceeds() = Assert.Equal(Some(Ok()), outcome)

    [<Then("the sign-in is refused with (TooManyAttempts|IncorrectCredentials)")>]
    member _.ThenTheSignInIsRefused(expected: string) =
        match outcome with
        | Some(Error error) -> Assert.Equal(expected, string error)
        | other -> failwithf "Expected %s but got %A" expected other

    [<When("\"saver\" signs in correctly (\\d+) times in parallel, in (\\d+) separate rounds")>]
    member _.WhenSigningInParallel(threads: int, rounds: int) =
        successesPerRound <- List.init rounds (fun _ -> successesInParallel threads)

    [<Then("exactly (\\d+) sign-ins succeed in every round")>]
    member _.ThenExactlySucceed(expected: int) =
        Assert.All(successesPerRound, fun successes -> Assert.Equal(expected, successes))
