namespace SavingsTracker.Tests

open System
open System.Globalization
open global.Xunit
open TickSpec
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.Messaging
open SavingsTracker.SqliteBus
open SavingsTracker.Rates
open SavingsTracker.Tests.Property

module CurrentModule = SavingsTracker.Accounts.Current

/// A database for one scenario. Only the allocations follow its messages, so the rate lookups counted are
/// theirs.
type private AllocationDatabase(lookups: RateLookups) =
    let file =
        new TemporaryDatabase(
            [
                Transactions.schemaScript
                CurrentModule.schemaScript
                Securities.schemaScript
                Rates.schemaScript
                Allocations.schemaScript
                SqliteBus.schemaScript
            ]
        )

    let bus = SqliteBus.create file.Connection

    do
        /// Subscribes an update of the allocations and counts the rate lookups of each message.
        let follow (update: Database -> 'message -> unit) =
            bus.subscribe<'message, unit> (fun database message ->
                update (lookups.Counting database) message
                Ok())

        follow Allocations.updateSavings
        follow Allocations.updateCurrent
        follow Allocations.updatePrice
        follow Allocations.updateCategory
        follow Allocations.updateRates

        // The app tells the overview about new accounts; the allocations do not follow them.
        bus.subscribe<SavingsAccountCreated, unit> (fun _ _ -> Ok())
        bus.subscribe<CurrentAccountCreated, unit> (fun _ _ -> Ok())

    let delivery = new RunningBus(bus)

    member _.Connection = file.Connection

    member _.Bus = bus

    member _.UntilHandled() = delivery.UntilHandled file.Connection

    interface IDisposable with
        member _.Dispose() =
            (delivery :> IDisposable).Dispose()
            (file :> IDisposable).Dispose()

/// Steps for the allocation read model. They run on the database every scenario shares, unless the scenario
/// starts by asking for its own.
type AllocationSteps() =
    let securities = SecuritiesStub()

    let sources = SecurityServices.sourcesAt securities.Url

    let names = AccountNames()
    let lookups = RateLookups()
    let shared = DatabaseFixture()
    let mutable own: AllocationDatabase option = None

    /// The user whose allocation the scenario checks.
    let mutable reader = TestAccount.defaultUser

    let connection () =
        match own with
        | Some database -> database.Connection
        | None -> shared.Connection

    let bus () =
        match own with
        | Some database -> database.Bus
        | None -> shared.Bus

    /// The scenario's own database, for a step that would change the results of other tests on the shared one.
    let isolated () =
        own
        |> Option.defaultWith (fun () ->
            failwith "This step could change the result of another test. Start the scenario with 'Given an allocation database of its own'.")

    /// The services securities are looked up in, for a step that changes what they answer. A security keeps
    /// what it was stored with, so the change would reach the other tests on the shared database.
    let changedSecurities () =
        isolated () |> ignore
        securities

    let readAllocation () =
        Allocations.read (Connection.readDatabase (connection ())) (names.UserOf reader)

    let feed = WireMockServer.Start()

    /// The ECB daily feed quoting the given rates against the euro.
    let feedOf (usd: string) (sek: string) =
        sprintf
            """<?xml version="1.0" encoding="UTF-8"?>
<gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
  <Cube>
    <Cube time="2026-11-27">
      <Cube currency="USD" rate="%s"/>
      <Cube currency="SEK" rate="%s"/>
      <Cube currency="GBP" rate="0.8500"/>
    </Cube>
  </Cube>
</gesmes:Envelope>"""
            usd
            sek

    let decimalOf (text: string) =
        Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

    let isinOf (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let currencyOf (text: string) =
        Currency.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let money (currency: Currency) (amount: string) =
        Money.parse currency amount |> Result.defaultWith (fun reason -> failwith reason)

    /// Runs the action in a unit of work of its own, committing when it succeeds.
    let inWork (action: Database -> Result<'a, 'e>) : Result<'a, 'e> =
        let work = (connection ()).beginTransaction ()
        let outcome = action work.Database

        match outcome with
        | Ok _ -> work.commit ()
        | Error _ -> work.rollback ()

        outcome

    let succeeded (what: string) (outcome: Result<'a, 'e>) =
        match outcome with
        | Ok _ -> ()
        | Error error -> failwithf "%s failed: %A" what error

    /// Refreshes the rates from the feed.
    let refreshRates (usd: string) (sek: string) =
        feed.ResetMappings()

        feed.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(feedOf usd sek))
        |> ignore

        let url =
            feed.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        match Rates.refreshExchangeRates url RatesDownload.generousTimeout (isolated ()).Bus.send (isolated ()).Connection with
        | Ok _ -> ()
        | Error error -> failwithf "The rates could not be refreshed: %A" error

    /// Moves the stored rates a day back. A day's rates are downloaded only once, so a scenario needs
    /// this before a second refresh.
    let letADayPass () =
        let work = (isolated ()).Connection.beginTransaction ()
        work.Database.execute ("update er_snapshot set on_date = date(on_date, '-1 day')", []) |> ignore
        work.commit ()

    let accountCurrencies = System.Collections.Generic.Dictionary<string, Currency>()

    /// The version each current account is at, which the next cash update has to name.
    let cashVersions = System.Collections.Generic.Dictionary<string, int>()

    let apply (name: string) (transactions: Transaction list) =
        let target = names.AccountOf name

        inWork (fun database ->
            Transactions.apply (bus ()).send database target transactions)
        |> succeeded "Writing the transactions"

    let day = DateOnly(2025, 9, 1)

    let categoryOf (name: string) =
        match name with
        | "Cash" -> Cash
        | "Bonds" -> Bonds
        | "Stocks" -> Stocks
        | "Gold" -> Gold
        | _ -> Cta

    let assertSek (expected: string) (amount: Money) =
        Assert.Equal(SEK, Money.currency amount)
        Assert.Equal(decimalOf expected, Money.value amount)

    let currentHoldings () : (string * Holding) list =
        let allocation = readAllocation ()

        [
            for category in [ Cash; Bonds; Stocks; Gold; Cta ] ->
                sprintf "%A" category, CategoryTable.get category allocation.Categories
            yield "Uncategorised", allocation.Uncategorised
        ]

    let holdingOf (bucket: string) : Holding =
        currentHoldings () |> List.find (fun (name, _) -> name = bucket) |> snd

    /// The scenario or its feature says why in a comment.
    [<Given("an allocation database of its own")>]
    member _.GivenADatabaseOfItsOwn() = own <- Some(new AllocationDatabase(lookups))

    /// Makes the steps that follow check this user's allocation instead of the default user's.
    [<When("I read the allocation of \"([^\"]+)\"")>]
    member _.WhenIReadTheAllocationOf(user: string) = reader <- user

    [<Given("an allocation savings account \"([^\"]+)\" in (SEK|USD|EUR|GBP)")>]
    member _.GivenASavingsAccount(name: string, currency: string) =
        accountCurrencies.[name] <- currencyOf currency

        inWork (fun database ->
            Transactions.create (bus ()).send database (names.AccountOf name) (currencyOf currency))
        |> succeeded "Creating the savings account"

    [<Given("an allocation current account \"([^\"]+)\" in (SEK|USD|EUR|GBP)")>]
    member _.GivenACurrentAccount(name: string, currency: string) =
        accountCurrencies.[name] <- currencyOf currency

        inWork (fun database ->
            CurrentModule.create
                (bus ()).send
                database
                (names.AccountOf name)
                (currencyOf currency))
        |> succeeded "Creating the current account"

        cashVersions.[name] <- 1

    [<Given("the allocation security (\\S+) is stored")>]
    member _.GivenTheSecurityIsStored(isin: string) =
        Securities.resolve sources (bus ()) (connection ()) (isinOf isin) |> succeeded "Resolving the security"

    [<Given("the allocation security (\\S+) has the security type \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasType(isin: string, securityType: string) =
        (changedSecurities ()).HasSecurityType(isin, securityType)

    [<Given("the allocation security (\\S+) has the long name \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasName(isin: string, longName: string) = (changedSecurities ()).HasLongName(isin, longName)

    [<Given("the allocation security (\\S+) is quoted at ([\\d.]+) SEK")>]
    member _.GivenTheSecurityIsQuoted(isin: string, price: string) = (changedSecurities ()).Quotes(isin, price)

    [<Given("the allocation security (\\S+) has no quote")>]
    member _.GivenTheSecurityHasNoQuote(isin: string) = (changedSecurities ()).WithoutQuote isin

    [<Given("the allocation security (\\S+) is stored without allocations listening")>]
    member _.GivenTheSecurityIsStoredQuietly(isin: string) =
        let silent =
            { new MessageBus with
                member _.send<'a> (_: Database) (_: 'a) = Ok()
                member _.subscribe<'a, 'error>(_: Database -> 'a -> Result<unit, 'error>) = () }

        Securities.resolve sources silent (isolated ()).Connection (isinOf isin) |> succeeded "Resolving the security"

    /// Stores the security as text, as a database written earlier holds it.
    [<Given("the allocation database holds (\\S+) at ([\\d.]+) SEK with the category code \"([^\"]+)\"")>]
    member _.GivenTheDatabaseHolds(isin: string, price: string, code: string) =
        let work = (isolated ()).Connection.beginTransaction ()

        work.Database.execute (
            "insert into al_security (isin, category, price, price_currency) values (@isin, @category, @price, 'SEK')",
            [ "@isin", isin :> obj; "@category", code :> obj; "@price", price :> obj ]
        )
        |> ignore

        work.commit ()

    [<When("the allocation security (\\S+) is categorised as (Cash|Bonds|Stocks|Gold|Cta)")>]
    [<Given("the allocation security (\\S+) is categorised as (Cash|Bonds|Stocks|Gold|Cta)")>]
    member _.WhenTheSecurityIsCategorised(isin: string, category: string) =
        inWork (fun database ->
            Securities.categorise (isolated ()).Bus.send database (isinOf isin) (categoryOf category))
        |> succeeded "Categorising the security"

    [<When("the allocation security (\\S+) is announced at ([\\d.]+) SEK in the category (Cash|Bonds|Stocks|Gold|Cta)")>]
    member _.WhenTheSecurityIsAnnounced(isin: string, price: string, category: string) =
        let update: PriceUpdated =
            {
                Isin = isinOf isin
                Price = Price.parse price |> Result.defaultWith (fun reason -> failwith reason)
                Currency = SEK
                PricedOn = day
            }

        inWork (fun database -> (isolated ()).Bus.send database update) |> succeeded "Announcing the price"

        inWork (fun database -> (isolated ()).Bus.send database { Isin = isinOf isin; Category = categoryOf category })
        |> succeeded "Announcing the category"

    [<When("the price of the allocation security (\\S+) is refreshed to ([\\d.]+) the next day")>]
    member _.WhenThePriceIsRefreshed(isin: string, price: string) =
        (changedSecurities ()).Quotes(isin, price)
        let tomorrow = DateOnly.FromDateTime(DateTime.Today).AddDays 1
        let report = Securities.refreshPrices sources (isolated ()).Bus (isolated ()).Connection tomorrow [ isinOf isin ]
        Assert.Equal<Isin list>([ isinOf isin ], report.Updated)

    [<When("the allocation account \"([^\"]+)\" deposits ([\\d.]+)")>]
    [<Given("the allocation account \"([^\"]+)\" deposits ([\\d.]+)")>]
    member _.WhenTheAccountDeposits(name: string, amount: string) =
        apply name [ Deposit(day, money accountCurrencies.[name] amount) ]

    [<When("the allocation account \"([^\"]+)\" is paid interest of ([\\d.]+)")>]
    member _.WhenTheAccountIsPaidInterest(name: string, amount: string) =
        apply name [ InterestPayment(day, money accountCurrencies.[name] amount) ]

    [<When("the allocation account \"([^\"]+)\" pays capital gains tax of ([\\d.]+)")>]
    member _.WhenTheAccountPaysTax(name: string, amount: string) =
        apply name [ CapitalGainsTax(day, money accountCurrencies.[name] amount) ]

    [<When("the allocation account \"([^\"]+)\" records lending interest of ([\\d.]+)")>]
    member _.WhenTheAccountRecordsLendingInterest(name: string, amount: string) =
        apply name [ LendingInterest(day, money accountCurrencies.[name] amount) ]

    [<When("the allocation account \"([^\"]+)\" receives a dividend of ([\\d.]+) on (\\S+) with tax ([\\d.]+) and fee ([\\d.]+)")>]
    member _.WhenTheAccountReceivesADividend(name: string, amount: string, isin: string, tax: string, fee: string) =
        let currency = accountCurrencies.[name]

        apply
            name
            [
                Dividend(
                    isinOf isin,
                    day,
                    Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                    money currency amount,
                    money currency tax,
                    money currency fee
                )
            ]

    [<When("the allocation account \"([^\"]+)\" buys (\\d+) of (\\S+) for ([\\d.]+)")>]
    [<Given("the allocation account \"([^\"]+)\" buys (\\d+) of (\\S+) for ([\\d.]+)")>]
    member _.WhenTheAccountBuys(name: string, quantity: string, isin: string, cost: string) =
        let currency = accountCurrencies.[name]

        apply
            name
            [
                Buy(
                    isinOf isin,
                    day,
                    Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                    money currency cost,
                    None,
                    Quantity.parse quantity |> Result.defaultWith (fun reason -> failwith reason)
                )
            ]

    [<When("the allocation account \"([^\"]+)\" buys (\\d+) of (\\S+) and (\\d+) of (\\S+) in one write for ([\\d.]+) each")>]
    member _.WhenTheAccountBuysTwo(name: string, firstQuantity: string, firstIsin: string, secondQuantity: string, secondIsin: string, cost: string) =
        let currency = accountCurrencies.[name]

        let buy (isin: string) (quantity: string) =
            Buy(
                isinOf isin,
                day,
                Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                money currency cost,
                None,
                Quantity.parse quantity |> Result.defaultWith (fun reason -> failwith reason)
            )

        apply name [ buy firstIsin firstQuantity; buy secondIsin secondQuantity ]

    [<When("the allocation account \"([^\"]+)\" buys and sells (\\d+) of (\\S+) in one write for ([\\d.]+) each")>]
    member _.WhenTheAccountBuysAndSells(name: string, count: string, isin: string, amount: string) =
        let total = money accountCurrencies.[name] amount
        let price = Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
        let quantity = Quantity.parse count |> Result.defaultWith (fun reason -> failwith reason)

        apply name [ Buy(isinOf isin, day, price, total, None, quantity); Sell(isinOf isin, day, price, total, None, quantity) ]

    [<Then("the exchange rates were read (\\d+) times? by the last allocation update")>]
    member _.ThenTheRatesWereReadTimes(count: int) =
        (isolated ()).UntilHandled()
        Assert.Equal(count, lookups.OfLastMessage)

    [<When("the allocation account \"([^\"]+)\" sells (\\d+) of (\\S+) for ([\\d.]+)")>]
    [<Given("the allocation account \"([^\"]+)\" sells (\\d+) of (\\S+) for ([\\d.]+)")>]
    member _.WhenTheAccountSells(name: string, quantity: string, isin: string, proceeds: string) =
        let currency = accountCurrencies.[name]

        apply
            name
            [
                Sell(
                    isinOf isin,
                    day,
                    Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                    money currency proceeds,
                    None,
                    Quantity.parse quantity |> Result.defaultWith (fun reason -> failwith reason)
                )
            ]

    [<When("the cash of the allocation account \"([^\"]+)\" is set to (-?[\\d.]+)")>]
    [<Given("the cash of the allocation account \"([^\"]+)\" is set to (-?[\\d.]+)")>]
    member _.WhenTheCashIsSet(name: string, amount: string) =
        inWork (fun database ->
            CurrentModule.updateCashAccount
                (bus ()).send
                database
                (names.AccountOf name)
                cashVersions.[name]
                (decimalOf amount))
        |> succeeded "Setting the cash"

        cashVersions.[name] <- cashVersions.[name] + 1

    [<When("the allocation rates are refreshed with USD ([\\d.]+) and SEK ([\\d.]+) to the euro")>]
    [<Given("the allocation rates are refreshed with USD ([\\d.]+) and SEK ([\\d.]+) to the euro")>]
    member _.GivenTheRatesAreRefreshed(usd: string, sek: string) = refreshRates usd sek

    [<When("a later allocation rate refresh quotes USD ([\\d.]+) and SEK ([\\d.]+) to the euro")>]
    member _.WhenALaterRefreshQuotes(usd: string, sek: string) =
        letADayPass ()
        refreshRates usd sek

    [<Given("the allocation security (\\S+) is quoted at ([\\d.]+) (USD|EUR|GBP)")>]
    member _.GivenTheSecurityIsQuotedIn(isin: string, price: string, currency: string) =
        (changedSecurities ()).Quotes(isin, price)
        (changedSecurities ()).QuotesIn(isin, currency)

    [<When("a new price of ([\\d.]+) (USD|EUR|GBP) is published for the allocation security (\\S+)")>]
    member _.WhenANewPriceIsPublished(price: string, currency: string, isin: string) =
        let update: PriceUpdated =
            {
                Isin = isinOf isin
                Price = Price.parse price |> Result.defaultWith (fun reason -> failwith reason)
                Currency = currencyOf currency
                PricedOn = day
            }

        inWork (fun database -> (isolated ()).Bus.send database update) |> succeeded "Publishing the new price"

    [<When("the allocation is given no transactions for \"([^\"]+)\"")>]
    member _.WhenGivenNoTransactions(name: string) =
        let written: TransactionsWritten = { AccountId = names.AccountOf name; Transactions = []; Version = 1 }
        inWork (fun database -> (bus ()).send database written) |> succeeded "Publishing no transactions"

    [<Then("the allocation total is (-?[\\d.]+) SEK")>]
    member _.ThenTheTotalIs(amount: string) =
        Waiting.eventually (fun () -> assertSek amount (readAllocation ()).Total)

    [<Then("the allocation bucket (Cash|Bonds|Stocks|Gold|Cta|Uncategorised) is (-?[\\d.]+) SEK")>]
    member _.ThenTheBucketIs(bucket: string, amount: string) =
        Waiting.eventually (fun () -> assertSek amount (holdingOf bucket).Value)

    [<Then("the allocation share of (Cash|Bonds|Stocks|Gold|Cta|Uncategorised) is (-?[\\d.]+)")>]
    member _.ThenTheShareIs(bucket: string, share: string) =
        Waiting.eventually (fun () -> Assert.Equal(decimalOf share, Percentage.fraction (holdingOf bucket).Share))

    [<Then("the allocation shares add up to 1")>]
    member _.ThenTheSharesAddUpToOne() =
        Waiting.eventually (fun () ->
            Assert.Equal(1m, currentHoldings () |> List.sumBy (fun (_, holding) -> Percentage.fraction holding.Share)))

    [<Then("every allocation bucket is (-?[\\d.]+) SEK")>]
    member _.ThenEveryBucketIs(amount: string) =
        Waiting.eventually (fun () ->
            for _, holding in currentHoldings () do
                assertSek amount holding.Value)

    [<Then("every allocation share is (-?[\\d.]+)")>]
    member _.ThenEveryShareIs(share: string) =
        Waiting.eventually (fun () ->
            for _, holding in currentHoldings () do
                Assert.Equal(decimalOf share, Percentage.fraction holding.Share))

    interface IDisposable with
        member _.Dispose() =
            own |> Option.iter (fun database -> (database :> IDisposable).Dispose())
