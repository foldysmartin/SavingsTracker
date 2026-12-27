namespace SavingsTracker.Tests

open System
open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts

/// Steps for the account list feature. Wording is kept distinct from ScenarioSteps because TickSpec
/// resolves step text across the whole assembly.
type OverviewListSteps() =
    let database = new DatabaseFixture()
    let bus = database.Bus
    let names = AccountNames()

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let accountList () = Overview.list database.ReadDatabase

    let accountName account =
        match account with
        | Account.Current current -> AccountId.value current.AccountId
        | Account.Savings savings -> AccountId.value savings.AccountId

    let listedNames () = accountList () |> List.map accountName

    /// The scenario's account as the list holds it.
    let listed (name: string) =
        let accounts = accountList ()

        accounts
        |> List.tryFind (fun account -> accountName account = names.Stored name)
        |> Option.defaultWith (fun () -> failwithf "The account list does not hold %s. It holds %A" name accounts)

    let accountCash account =
        match account with
        | Account.Current current -> current.Cash
        | Account.Savings savings -> savings.Cash

    let accountSecurities account =
        match account with
        | Account.Current _ -> []
        | Account.Savings savings -> savings.Securities

    let createAccount (accountId: AccountId) =
        let work = database.BeginWork ()

        match Transactions.create bus.send work.Database accountId SEK with
        | Ok() -> database.Commit ()
        | Error error ->
            database.Rollback ()
            failwithf "The account could not be created: %A" error

    /// Writes one deposit for the named account and commits it, so the account has activity.
    let applyDeposit (name: string) (amount: string) (date: string) =
        let accountId = names.AccountOf name
        createAccount accountId
        let work = database.BeginWork ()

        match Transactions.apply bus.send work.Database accountId [ Deposit(dateOf date, money amount) ] with
        | Ok _ -> database.Commit ()
        | Error error -> failwithf "The deposit could not be applied: %A" error

    /// Writes one buy for the named account and commits it, so cash starts negative.
    let applyBuy (name: string) (cost: string) (date: string) =
        let accountId = names.AccountOf name
        createAccount accountId
        let isin = Isin.parse "IE00B77D4428" |> Result.defaultWith (fun reason -> failwith reason)
        database.Resolve [ isin ]
        let work = database.BeginWork ()

        let price = Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
        let quantity = Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)

        match Transactions.apply bus.send work.Database accountId [ Buy(isin, dateOf date, price, money cost, None, quantity) ] with
        | Ok _ -> database.Commit ()
        | Error error -> failwithf "The buy could not be applied: %A" error

    [<Given("an account named \"([^\"]+)\" with a buy of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenAnAccountWithBuy(name: string, cost: string, date: string) =
        applyBuy name cost date

    [<Given("an account named \"([^\"]+)\" with a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenAnAccountWithDeposit(name: string, amount: string, date: string) =
        applyDeposit name amount date

    [<Given("an account named \"([^\"]+)\"")>]
    member _.GivenAnAccountNamed(name: string) =
        names.AccountOf name |> createAccount

    [<When("I list the accounts")>]
    member _.WhenIListTheAccounts() = ()

    [<Then("the account list holds \"([^\"]+)\"")>]
    member _.ThenTheAccountListHolds(name: string) =
        Waiting.eventually (fun () -> Assert.Contains(names.Stored name, listedNames ()))

    [<Then("the account list holds \"([^\"]+)\" before \"([^\"]+)\"")>]
    member _.ThenTheAccountListHoldsBefore(first: string, second: string) =
        Waiting.eventually (fun () ->
            let ofScenario = listedNames () |> List.filter (fun name -> name = names.Stored first || name = names.Stored second)
            Assert.Equal<string list>([ names.Stored first; names.Stored second ], ofScenario))

    [<Then("the account \"([^\"]+)\" is a Savings account")>]
    member _.ThenTheAccountIsSavings(name: string) =
        Waiting.eventually (fun () ->
            match listed name with
            | Account.Savings _ -> ()
            | Account.Current _ -> failwithf "Expected %s to be a savings account." name)

    [<Then("the account \"([^\"]+)\" has cash ([-\\d.]+) and (\\d+) securities")>]
    member _.ThenTheAccountHas(name: string, cash: string, securities: int) =
        let expectedCash = Decimal.Parse(cash, NumberStyles.Number, CultureInfo.InvariantCulture)

        Waiting.eventually (fun () ->
            let account = listed name
            Assert.Equal(expectedCash, Money.value (accountCash account))
            Assert.Equal(securities, List.length (accountSecurities account)))
