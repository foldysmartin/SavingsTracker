namespace SavingsTracker.Tests

open System
open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

/// Steps for the broker list feature. Wording is kept distinct from ScenarioSteps because TickSpec
/// resolves step text across the whole assembly.
type OverviewListSteps() =
    let database = new DatabaseFixture()
    let bus = database.Bus

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let brokerList () = Overview.list database.ReadDatabase

    /// Writes one deposit for the named broker and commits it, so the broker has activity.
    let applyDeposit (name: string) (amount: string) (date: string) =
        let accountId = AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason)
        let work = database.BeginWork ()

        match Transactions.apply (fun message -> bus.send work.Database message) work.Database accountId [ Deposit(dateOf date, money amount) ] with
        | Ok _ -> database.Commit ()
        | Error error -> failwithf "The deposit could not be applied: %A" error

    [<Given("a broker named \"([^\"]+)\" with a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenABrokerWithDeposit(name: string, amount: string, date: string) =
        applyDeposit name amount date

    [<Given("a broker named \"([^\"]+)\"")>]
    member _.GivenABrokerNamed(name: string) =
        AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason) |> ignore

    [<When("I list the brokers")>]
    member _.WhenIListTheBrokers() = ()

    [<Then("the broker list is empty")>]
    member _.ThenTheBrokerListIsEmpty() = Assert.Empty(brokerList ())

    [<Then("the broker list holds \"([^\"]+)\"")>]
    member _.ThenTheBrokerListHolds(name: string) =
        let names = brokerList () |> List.map (fun broker -> AccountId.value broker.Broker)
        Assert.Contains(name, names)

    [<Then("the broker list does not hold \"([^\"]+)\"")>]
    member _.ThenTheBrokerListDoesNotHold(name: string) =
        let names = brokerList () |> List.map (fun broker -> AccountId.value broker.Broker)
        Assert.DoesNotContain(name, names)

    [<Then("the broker list holds \"([^\"]+)\" before \"([^\"]+)\"")>]
    member _.ThenTheBrokerListHoldsBefore(first: string, second: string) =
        let names = brokerList () |> List.map (fun broker -> AccountId.value broker.Broker)

        let indexOf name =
            match List.tryFindIndex ((=) name) names with
            | Some index -> index
            | None -> failwithf "The broker list does not hold %s. It holds %A" name names

        Assert.True(indexOf first < indexOf second, sprintf "%s must come before %s, but the list is %A" first second names)

    [<Then("the broker \"([^\"]+)\" has cash ([\\d.]+) and (\\d+) securities")>]
    member _.ThenTheBrokerHas(name: string, cash: string, securities: int) =
        let expectedCash = Decimal.Parse(cash, NumberStyles.Number, CultureInfo.InvariantCulture)

        match brokerList () |> List.tryFind (fun broker -> AccountId.value broker.Broker = name) with
        | Some broker ->
            Assert.Equal(expectedCash, Money.value broker.Cash)
            Assert.Equal(securities, List.length broker.Securities)
        | None -> failwithf "The broker list does not hold %s. It holds %A" name (brokerList ())
