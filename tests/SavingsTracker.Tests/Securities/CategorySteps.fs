namespace SavingsTracker.Tests

open System
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.SqliteBus
open SavingsTracker.Securities
open SavingsTracker.Tests.Property

/// Steps for security categories. Every scenario gets a database of its own.
type CategorySteps() =
    let stub = SecuritiesStub()

    let sources = SecurityServices.sourcesAt stub.Url

    let file = new TemporaryDatabase([ Securities.schemaScript; SqliteBus.schemaScript ])
    let connection = file.Connection
    let bus = SqliteBus.create connection
    let events = System.Collections.Generic.List<string>()

    do
        bus.subscribe<PriceUpdated, string> (fun _ update ->
            events.Add(sprintf "PriceUpdated %s" (Isin.value update.Isin))
            Ok())

        bus.subscribe<SecurityCategorised, string> (fun _ categorised ->
            events.Add(sprintf "SecurityCategorised %s %A" (Isin.value categorised.Isin) categorised.Category)
            Ok())

    let delivery = new RunningBus(bus)

    /// What the subscribers received, once every message has been handled.
    let received () =
        delivery.UntilHandled connection
        List.ofSeq events

    let mutable change: Result<unit, CategoryError> option = None

    let isinOf (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    [<Given("the category security (\\S+) is listed")>]
    member _.GivenTheSecurityIsListed(isin: string) = stub.Quotes(isin, "100")

    [<Given("the category security (\\S+) has the security type \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasType(isin: string, securityType: string) = stub.HasSecurityType(isin, securityType)

    [<Given("the category security (\\S+) has the long name \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasName(isin: string, longName: string) = stub.HasLongName(isin, longName)

    [<Given("the category security (\\S+) has no quote")>]
    member _.GivenTheSecurityHasNoQuote(isin: string) = stub.WithoutQuote isin

    [<When("the category security (\\S+) is refreshed with a new price the next day")>]
    member _.WhenTheSecurityIsRefreshed(isin: string) =
        stub.Quotes(isin, "120")
        let tomorrow = DateOnly.FromDateTime(DateTime.Today).AddDays 1
        let report = Securities.refreshPrices sources bus connection tomorrow [ isinOf isin ]
        Assert.Equal<Isin list>([ isinOf isin ], report.Updated)

    [<When("the category security (\\S+) is resolved")>]
    member _.WhenTheSecurityIsResolved(isin: string) =
        match Securities.resolve sources bus connection (isinOf isin) with
        | Ok _ -> ()
        | Error error -> failwithf "Expected the security to resolve but got %A" error

    [<Then("the stored category security (\\S+) is uncategorised")>]
    member _.ThenTheSecurityIsUncategorised(isin: string) =
        match Securities.read (Connection.readDatabase connection) (isinOf isin) with
        | Some security -> Assert.Equal(None, security.Category)
        | None -> failwithf "Expected %s to be stored" isin

    [<Then("the stored category security (\\S+) is (Cash|Bonds|Stocks|Gold|Cta)")>]
    member _.ThenTheSecurityIsCategorised(isin: string, category: string) =
        let expected =
            match category with
            | "Cash" -> Cash
            | "Bonds" -> Bonds
            | "Stocks" -> Stocks
            | "Gold" -> Gold
            | _ -> Cta

        match Securities.read (Connection.readDatabase connection) (isinOf isin) with
        | Some security -> Assert.Equal(Some expected, security.Category)
        | None -> failwithf "Expected %s to be stored" isin

    [<Then("the category events are none")>]
    member _.ThenNoEvents() = Assert.Empty(received ())

    [<Then("the category events are (\".+)")>]
    member _.ThenTheEventsAre(listed: string) =
        let expected = listed.Split(',') |> Array.map (fun item -> item.Trim().Trim('"')) |> List.ofArray
        Assert.Equal<string list>(expected, received ())

    [<When("the category events are cleared")>]
    member _.WhenTheEventsAreCleared() =
        received () |> ignore
        events.Clear()

    [<Given("category messages cannot be stored")>]
    member _.GivenNoCategoryMessageCanBeStored() =
        StorageFault.refuseMessages connection "SecurityCategorised"

    [<When("the category security (\\S+) fails to resolve because its category cannot be sent")>]
    member _.WhenTheSecurityFailsToResolve(isin: string) =
        match Securities.resolve sources bus connection (isinOf isin) with
        | Error(StorageFailed(failed, reason)) ->
            Assert.Equal(isinOf isin, failed)
            Assert.Contains("SecurityCategorised", reason)
        | other -> failwithf "Expected StorageFailed but got %A" other

    [<Then("the category security (\\S+) is not stored")>]
    member _.ThenTheSecurityIsNotStored(isin: string) =
        Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isinOf isin))

    [<Given("the category security (\\S+) is already stored")>]
    member this.GivenTheSecurityIsStored(isin: string) =
        match Securities.resolve sources bus connection (isinOf isin) with
        | Ok _ -> this.WhenTheEventsAreCleared()
        | Error error -> failwithf "Expected the security to resolve but got %A" error

    [<When("the category security (\\S+) is categorised as (Cash|Bonds|Stocks|Gold|Cta)")>]
    member _.WhenTheSecurityIsCategorised(isin: string, category: string) =
        let chosen =
            match category with
            | "Cash" -> Cash
            | "Bonds" -> Bonds
            | "Stocks" -> Stocks
            | "Gold" -> Gold
            | _ -> Cta

        let work = connection.beginTransaction ()

        let outcome =
            Securities.categorise bus.send work.Database (isinOf isin) chosen

        match outcome with
        | Ok() -> work.commit ()
        | Error _ -> work.rollback ()

        change <- Some outcome

    [<Then("the category change succeeded")>]
    member _.ThenTheChangeSucceeded() = Assert.Equal(Some(Ok()), change)

    [<Then("the category change fails because (\\S+) is unknown")>]
    member _.ThenTheChangeFailsUnknown(isin: string) =
        Assert.Equal(Some(Error(UnknownSecurity(isinOf isin))), change)

    [<Then("the category change fails because its message is not stored")>]
    member _.ThenTheChangeFailsUnsent() =
        match change with
        | Some(Error(CategoryError.MessageNotStored _)) -> ()
        | other -> failwithf "Expected MessageNotStored but got %A" other

    [<Then("the category list is (\".+)")>]
    member _.ThenTheListIs(listed: string) =
        let expected = listed.Split(',') |> Array.map (fun item -> item.Trim().Trim('"')) |> List.ofArray

        let actual =
            Securities.list (Connection.readDatabase connection)
            |> List.map (fun security ->
                let kind =
                    match security.Quote with
                    | Priced _ -> "priced"
                    | Unquoted -> "unquoted"

                let category =
                    match security.Category with
                    | Some chosen -> sprintf "%A" chosen
                    | None -> "none"

                sprintf "%s %s %s" (Isin.value security.Isin) kind category)

        Assert.Equal<string list>(expected, actual)

    interface IDisposable with
        member _.Dispose() =
            (delivery :> IDisposable).Dispose()
            (file :> IDisposable).Dispose()
