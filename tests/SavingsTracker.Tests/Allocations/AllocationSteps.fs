namespace SavingsTracker.Tests

open System
open System.Globalization
open System.IO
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
open SavingsTracker.InMemoryBus
open SavingsTracker.Rates

module CurrentModule = SavingsTracker.Accounts.Current

/// Steps for the allocation read model. Allocations count every account, so every scenario gets a
/// database and a bus of its own rather than the database the other scenarios share.
type AllocationSteps() =
    let securities = SecuritiesStub()

    let sources = SecurityServices.sourcesAt securities.Url

    let path =
        Path.Combine(Path.GetTempPath(), sprintf "savingstracker-allocations-%s.db" (Guid.NewGuid().ToString "N"))

    let connection = Persistence.openConnection (ConnectionString path)
    let bus = InMemoryBus.create ()

    do
        let work = connection.beginTransaction ()

        for script in
            [
                Transactions.schemaScript
                CurrentModule.schemaScript
                Securities.schemaScript
                Rates.schemaScript
                Allocations.schemaScript
            ] do
            work.Database.execute (script, []) |> ignore

        work.commit ()

        bus.subscribe<TransactionsWritten, unit> (fun database written ->
            Allocations.updateSavings database written
            Ok())

        bus.subscribe<CashUpdate, unit> (fun database update ->
            Allocations.updateCurrent database update
            Ok())

        bus.subscribe<PriceUpdated, unit> (fun database update ->
            Allocations.updatePrice database update
            Ok())

        bus.subscribe<SecurityCategorised, unit> (fun database categorised ->
            Allocations.updateCategory database categorised
            Ok())

        bus.subscribe<ExchangeRatesRefreshed, unit> (fun database rates ->
            Allocations.updateRates database rates
            Ok())

    let query = Connection.readDatabase connection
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

    let accountOf (name: string) =
        AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason)

    let isinOf (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let currencyOf (text: string) =
        Currency.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let money (currency: Currency) (amount: string) =
        Money.parse currency amount |> Result.defaultWith (fun reason -> failwith reason)

    /// How many times the last unit of work read the stored exchange rate snapshots.
    let mutable rateLookups = 0

    /// Hands every statement to the real database and counts the lookups of the stored
    /// rates, each of which is one query on er_snapshot.
    let counting (inner: Database) : Database =
        let countLookup (sql: string) =
            if sql.Contains "er_snapshot" then
                rateLookups <- rateLookups + 1

        { new Database with
            member _.query(sql, parameters) =
                countLookup sql
                inner.query (sql, parameters)

            member _.querySingle(sql, parameters) =
                countLookup sql
                inner.querySingle (sql, parameters)

            member _.execute(sql, parameters) = inner.execute (sql, parameters) }

    /// Runs the action in a unit of work of its own, committing when it succeeds.
    let inWork (action: Database -> Result<'a, 'e>) : Result<'a, 'e> =
        let work = connection.beginTransaction ()
        rateLookups <- 0
        let outcome = action (counting work.Database)

        match outcome with
        | Ok _ -> work.commit ()
        | Error _ -> work.rollback ()

        outcome

    let succeeded (what: string) (outcome: Result<'a, 'e>) =
        match outcome with
        | Ok _ -> ()
        | Error error -> failwithf "%s failed: %A" what error

    /// Refreshes the rates from the feed and sends the message to this scenario's subscribers, which
    /// read the new rates from the same unit of work.
    let refreshRates (usd: string) (sek: string) =
        feed.ResetMappings()

        feed.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(feedOf usd sek))
        |> ignore

        let url =
            feed.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        let send (database: Database) (message: ExchangeRatesRefreshed) =
            rateLookups <- 0
            bus.send (counting database) message

        match Rates.refreshExchangeRates url RatesDownload.generousTimeout send connection with
        | Ok _ -> ()
        | Error error -> failwithf "The rates could not be refreshed: %A" error

    /// Moves the stored rates a day back. A day's rates are downloaded only once, so a scenario needs
    /// this before a second refresh.
    let letADayPass () =
        let work = connection.beginTransaction ()
        work.Database.execute ("update er_snapshot set on_date = date(on_date, '-1 day')", []) |> ignore
        work.commit ()

    let accountCurrencies = System.Collections.Generic.Dictionary<string, Currency>()

    /// The version each current account is at, which the next cash update has to name.
    let cashVersions = System.Collections.Generic.Dictionary<string, int>()

    let apply (name: string) (transactions: Transaction list) =
        let target = accountOf name

        inWork (fun database ->
            Transactions.apply bus.send database target transactions)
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
        let allocation = Allocations.read query

        [
            for category in [ Cash; Bonds; Stocks; Gold; Cta ] ->
                sprintf "%A" category, CategoryTable.get category allocation.Categories
            yield "Uncategorised", allocation.Uncategorised
        ]

    let holdingOf (bucket: string) : Holding =
        currentHoldings () |> List.find (fun (name, _) -> name = bucket) |> snd

    [<Given("an empty allocation tracker")>]
    member _.GivenAnEmptyTracker() = ()

    [<Given("an allocation savings account \"([^\"]+)\" in (SEK|USD|EUR|GBP)")>]
    member _.GivenASavingsAccount(name: string, currency: string) =
        accountCurrencies.[name] <- currencyOf currency

        inWork (fun database ->
            Transactions.create bus.send database (accountOf name) (currencyOf currency))
        |> succeeded "Creating the savings account"

    [<Given("an allocation current account \"([^\"]+)\" in (SEK|USD|EUR|GBP)")>]
    member _.GivenACurrentAccount(name: string, currency: string) =
        accountCurrencies.[name] <- currencyOf currency

        inWork (fun database ->
            CurrentModule.create
                bus.send
                database
                (accountOf name)
                (currencyOf currency))
        |> succeeded "Creating the current account"

        cashVersions.[name] <- 1

    [<Given("the allocation security (\\S+) is stored")>]
    member _.GivenTheSecurityIsStored(isin: string) =
        Securities.resolve sources bus connection (isinOf isin) |> succeeded "Resolving the security"

    [<Given("the allocation security (\\S+) has the security type \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasType(isin: string, securityType: string) =
        securities.HasSecurityType(isin, securityType)

    [<Given("the allocation security (\\S+) has the long name \"([^\"]*)\"")>]
    member _.GivenTheSecurityHasName(isin: string, longName: string) = securities.HasLongName(isin, longName)

    [<Given("the allocation security (\\S+) is quoted at ([\\d.]+) SEK")>]
    member _.GivenTheSecurityIsQuoted(isin: string, price: string) = securities.Quotes(isin, price)

    [<Given("the allocation security (\\S+) has no quote")>]
    member _.GivenTheSecurityHasNoQuote(isin: string) = securities.WithoutQuote isin

    [<Given("the allocation security (\\S+) is stored without allocations listening")>]
    member _.GivenTheSecurityIsStoredQuietly(isin: string) =
        Securities.resolve sources (InMemoryBus.create ()) connection (isinOf isin)
        |> succeeded "Resolving the security"

    /// Stores the security as text, as a database written earlier holds it.
    [<Given("the allocation database holds (\\S+) at ([\\d.]+) SEK with the category code \"([^\"]+)\"")>]
    member _.GivenTheDatabaseHolds(isin: string, price: string, code: string) =
        let work = connection.beginTransaction ()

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
            Securities.categorise bus.send database (isinOf isin) (categoryOf category))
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

        inWork (fun database -> bus.send database update) |> succeeded "Announcing the price"

        inWork (fun database -> bus.send database { Isin = isinOf isin; Category = categoryOf category })
        |> succeeded "Announcing the category"

    [<When("the price of the allocation security (\\S+) is refreshed to ([\\d.]+) the next day")>]
    member _.WhenThePriceIsRefreshed(isin: string, price: string) =
        securities.Quotes(isin, price)
        let tomorrow = DateOnly.FromDateTime(DateTime.Today).AddDays 1
        let report = Securities.refreshPrices sources bus connection tomorrow [ isinOf isin ]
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
    member _.ThenTheRatesWereReadTimes(count: int) = Assert.Equal(count, rateLookups)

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
                bus.send
                database
                (accountOf name)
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
        securities.Quotes(isin, price)
        securities.QuotesIn(isin, currency)

    [<When("a new price of ([\\d.]+) (USD|EUR|GBP) is published for the allocation security (\\S+)")>]
    member _.WhenANewPriceIsPublished(price: string, currency: string, isin: string) =
        let update: PriceUpdated =
            {
                Isin = isinOf isin
                Price = Price.parse price |> Result.defaultWith (fun reason -> failwith reason)
                Currency = currencyOf currency
                PricedOn = day
            }

        inWork (fun database -> bus.send database update) |> succeeded "Publishing the new price"

    [<When("the allocation is given no transactions for \"([^\"]+)\"")>]
    member _.WhenGivenNoTransactions(name: string) =
        let written: TransactionsWritten = { AccountId = accountOf name; Transactions = []; Version = 1 }
        inWork (fun database -> bus.send database written) |> succeeded "Publishing no transactions"

    [<Then("the allocation total is (-?[\\d.]+) SEK")>]
    member _.ThenTheTotalIs(amount: string) =
        Waiting.eventually (fun () -> assertSek amount (Allocations.read query).Total)

    [<Then("the allocation bucket (Cash|Bonds|Stocks|Gold|Cta|Uncategorised) is (-?[\\d.]+) SEK")>]
    member _.ThenTheBucketIs(bucket: string, amount: string) =
        Waiting.eventually (fun () -> assertSek amount (holdingOf bucket).Value)

    [<Then("the allocation share of (Cash|Bonds|Stocks|Gold|Cta|Uncategorised) is (-?[\\d.]+)")>]
    member _.ThenTheShareIs(bucket: string, share: string) =
        Waiting.eventually (fun () -> Assert.Equal(decimalOf share, (holdingOf bucket).Share))

    [<Then("the allocation shares add up to 1")>]
    member _.ThenTheSharesAddUpToOne() =
        Waiting.eventually (fun () ->
            Assert.Equal(1m, currentHoldings () |> List.sumBy (fun (_, holding) -> holding.Share)))

    [<Then("every allocation bucket is (-?[\\d.]+) SEK")>]
    member _.ThenEveryBucketIs(amount: string) =
        Waiting.eventually (fun () ->
            for _, holding in currentHoldings () do
                assertSek amount holding.Value)

    [<Then("every allocation share is (-?[\\d.]+)")>]
    member _.ThenEveryShareIs(share: string) =
        Waiting.eventually (fun () ->
            for _, holding in currentHoldings () do
                Assert.Equal(decimalOf share, holding.Share))
