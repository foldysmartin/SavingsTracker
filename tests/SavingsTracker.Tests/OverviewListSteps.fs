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

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let accountList () = Overview.list database.ReadDatabase

    let accountName account =
        match account with
        | Account.Current current -> current.AccountId
        | Account.Savings savings -> savings.AccountId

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

        match Transactions.create (fun message -> bus.send work.Database message) work.Database accountId SEK with
        | Ok() -> database.Commit ()
        | Error error ->
            database.Rollback ()
            failwithf "The account could not be created: %A" error

    /// Writes one deposit for the named account and commits it, so the account has activity.
    let applyDeposit (name: string) (amount: string) (date: string) =
        let accountId = AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason)
        createAccount accountId
        let work = database.BeginWork ()

        match Transactions.apply (fun message -> bus.send work.Database message) work.Database accountId [ Deposit(dateOf date, money amount) ] with
        | Ok _ -> database.Commit ()
        | Error error -> failwithf "The deposit could not be applied: %A" error

    /// Writes one buy for the named account and commits it, so cash starts negative.
    let applyBuy (name: string) (cost: string) (date: string) =
        let accountId = AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason)
        createAccount accountId
        let isin = Isin.parse "IE00B77D4428" |> Result.defaultWith (fun reason -> failwith reason)
        database.Resolve [ isin ]
        let work = database.BeginWork ()

        let price = Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
        let quantity = Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)

        match Transactions.apply (fun message -> bus.send work.Database message) work.Database accountId [ Buy(isin, dateOf date, price, money cost, None, quantity) ] with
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
        AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason) |> createAccount

    [<When("I list the accounts")>]
    member _.WhenIListTheAccounts() = ()

    [<Then("the account list is empty")>]
    member _.ThenTheAccountListIsEmpty() = Assert.Empty(accountList ())

    [<Then("the account list holds \"([^\"]+)\"")>]
    member _.ThenTheAccountListHolds(name: string) =
        let names = accountList () |> List.map (fun account -> AccountId.value (accountName account))
        Assert.Contains(name, names)

    [<Then("the account list does not hold \"([^\"]+)\"")>]
    member _.ThenTheAccountListDoesNotHold(name: string) =
        let names = accountList () |> List.map (fun account -> AccountId.value (accountName account))
        Assert.DoesNotContain(name, names)

    [<Then("the account list holds \"([^\"]+)\" before \"([^\"]+)\"")>]
    member _.ThenTheAccountListHoldsBefore(first: string, second: string) =
        let names = accountList () |> List.map (fun account -> AccountId.value (accountName account))

        let indexOf name =
            match List.tryFindIndex ((=) name) names with
            | Some index -> index
            | None -> failwithf "The account list does not hold %s. It holds %A" name names

        Assert.True(indexOf first < indexOf second, sprintf "%s must come before %s, but the list is %A" first second names)

    [<Then("the account \"([^\"]+)\" is a Savings account")>]
    member _.ThenTheAccountIsSavings(name: string) =
        match accountList () |> List.tryFind (fun account -> AccountId.value (accountName account) = name) with
        | Some(Account.Savings _) -> ()
        | Some(Account.Current _) -> failwithf "Expected %s to be a savings account." name
        | None -> failwithf "The account list does not hold %s. It holds %A" name (accountList ())

    [<Then("the account \"([^\"]+)\" has cash ([-\\d.]+) and (\\d+) securities")>]
    member _.ThenTheAccountHas(name: string, cash: string, securities: int) =
        let expectedCash = Decimal.Parse(cash, NumberStyles.Number, CultureInfo.InvariantCulture)

        match accountList () |> List.tryFind (fun account -> AccountId.value (accountName account) = name) with
        | Some account ->
            Assert.Equal(expectedCash, Money.value (accountCash account))
            Assert.Equal(securities, List.length (accountSecurities account))
        | None -> failwithf "The account list does not hold %s. It holds %A" name (accountList ())
