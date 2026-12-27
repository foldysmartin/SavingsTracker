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
open SavingsTracker.InMemoryBus
open SavingsTracker.Securities
open SavingsTracker.Rates
open SavingsTracker.Avanza.Import

/// Steps for position valuation. Every scenario gets a database of its own, because a stored rate
/// snapshot or a changed price would otherwise reach every scenario sharing the database.
type ValuationSteps() =
    let securities = SecuritiesStub()

    let sources = SecurityServices.sourcesAt securities.Url

    let connection =
        let path =
            Path.Combine(Path.GetTempPath(), sprintf "savingstracker-valuation-%s.db" (Guid.NewGuid().ToString "N"))

        let opened = Persistence.openConnection (ConnectionString path)
        let work = opened.beginTransaction ()

        for script in
            [ Transactions.schemaScript; Overview.schemaScript; Rates.schemaScript; Securities.schemaScript ] do
            work.Database.execute (script, []) |> ignore

        work.commit ()
        opened

    let bus = InMemoryBus.create ()

    do
        bus.subscribe<TransactionsWritten, OverviewError> Overview.updateSavings
        bus.subscribe<SavingsAccountCreated, OverviewError> Overview.registerSavingsAccount

        bus.subscribe<PriceUpdated, unit> (fun database update ->
            Overview.updatePrice database update
            Ok())

        bus.subscribe<ExchangeRatesRefreshed, unit> (fun database rates ->
            Overview.updateRates database rates
            Ok())

    let query = Connection.readDatabase connection
    let mutable rateLookups = 0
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

    /// Hands every statement to the real database and counts the lookups of the stored rates, each of
    /// which is one query on er_snapshot. Starts the count again.
    let counting (inner: Database) : Database =
        rateLookups <- 0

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

    /// Refreshes the rates from the feed and sends the message to this scenario's subscribers, which
    /// read the new rates from the same unit of work.
    let refreshRates (usd: string) (sek: string) =
        feed.ResetMappings()

        feed.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(feedOf usd sek))
        |> ignore

        let url =
            feed.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        let send (database: Database) (message: ExchangeRatesRefreshed) =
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

    let accountId =
        AccountId.parse "Valuation" |> Result.defaultWith (fun reason -> failwith reason)

    let secondAccountId =
        AccountId.parse "Second Valuation" |> Result.defaultWith (fun reason -> failwith reason)

    let mutable accountCurrency = SEK
    let mutable secondAccountCurrency = SEK
    let mutable nextDay = 1
    let mutable refusal: Result<unit, OverviewError> option = None

    let isinOf (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let currencyOf (text: string) =
        Currency.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let decimalOf (text: string) =
        Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

    let createAccount (target: AccountId) (currency: Currency) =
        let work = connection.beginTransaction ()

        match Transactions.create bus.send work.Database target currency with
        | Ok() ->
            work.commit ()
            OverviewReading.waitFor query target
        | Error error ->
            work.rollback ()
            failwithf "The account could not be created: %A" error

    /// An export with one trade, on a day of its own so no two trades are merged.
    let exportOf (currency: Currency) (kind: string) (quantity: int) (isin: string) =
        let day = nextDay
        nextDay <- nextDay + 1
        let amount = if kind = "Köp" then "-100,00" else "100,00"

        sprintf
            "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n2025-07-%02d;%s;%d;10,00;%s;%s;;%s\n"
            day
            kind
            quantity
            amount
            (Currency.code currency)
            isin

    let oneIn (currency: Currency) =
        Money.parse currency "1" |> Result.defaultWith (fun reason -> failwith reason)

    let buyOf (isin: string) =
        Buy(
            isinOf isin,
            DateOnly(2025, 7, 1),
            Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
            oneIn accountCurrency,
            None,
            Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
        )

    let import (target: AccountId) (text: string) =
        Import.parse sources bus connection target text

    let tradeFor (target: AccountId) (currency: Currency) (kind: string) (quantity: int) (isin: string) =
        match import target (exportOf currency kind quantity isin) with
        | Ok 1 -> ()
        | other -> failwithf "Expected one imported trade but got %A" other

    let trade (kind: string) (quantity: int) (isin: string) =
        tradeFor accountId accountCurrency kind quantity isin

    let positionOf (target: AccountId) (isin: string) : SavingsTracker.Accounts.Security =
        match Overview.read query target with
        | Some(Account.Savings savings) ->
            savings.Securities
            |> List.tryFind (fun security -> Isin.value security.Isin = isin)
            |> Option.defaultWith (fun () -> failwithf "The overview has no position in %s." isin)
        | other -> failwithf "Expected a savings account but the overview reports %A" other

    let assertMoney (amount: string) (currency: string) (money: Money) =
        Assert.Equal(currencyOf currency, Money.currency money)
        Assert.Equal(decimalOf amount, Money.value money)

    [<Given("a valuation account in (SEK|USD|EUR|GBP)")>]
    member _.GivenAValuationAccount(currency: string) =
        accountCurrency <- currencyOf currency
        createAccount accountId accountCurrency

    [<Given("the valuation security (\\S+) is quoted at ([\\d.]+) SEK")>]
    member _.GivenTheSecurityIsQuoted(isin: string, price: string) = securities.Quotes(isin, price)

    [<Given("the valuation security (\\S+) has no quote")>]
    member _.GivenTheSecurityHasNoQuote(isin: string) = securities.WithoutQuote isin

    [<Given("the valuation security (\\S+) is quoted at ([\\d.]+) (USD|EUR|GBP)")>]
    member _.GivenTheSecurityIsQuotedIn(isin: string, price: string, currency: string) =
        securities.Quotes(isin, price)
        securities.QuotesIn(isin, currency)

    [<Given("the valuation rates are refreshed with USD ([\\d.]+) and SEK ([\\d.]+) to the euro")>]
    member _.GivenTheRatesAreRefreshed(usd: string, sek: string) = refreshRates usd sek

    [<When("a later rate refresh quotes USD ([\\d.]+) and SEK ([\\d.]+) to the euro")>]
    member _.WhenALaterRefreshQuotes(usd: string, sek: string) =
        letADayPass ()
        refreshRates usd sek

    [<Then("the account value of (\\S+) is the stored SEK rates' conversion of its local value")>]
    member _.ThenTheAccountValueIsTheConversion(isin: string) =
        Waiting.eventually (fun () ->
            let value = (positionOf accountId isin).CurrentValue
            let converted = (Rates.exchangeRates query SEK).Convert value.InSecurityCurrency
            Assert.Equal(value.InAccountCurrency, converted))

    [<Given("a second valuation account in (SEK|USD|EUR|GBP)")>]
    member _.GivenASecondValuationAccount(currency: string) =
        secondAccountCurrency <- currencyOf currency
        createAccount secondAccountId secondAccountCurrency

    [<When("the second valuation account buys (\\d+) of (\\S+)")>]
    member _.WhenTheSecondAccountBuys(quantity: int, isin: string) =
        tradeFor secondAccountId secondAccountCurrency "Köp" quantity isin

    /// Refreshes one price as the next day's run would, so the security is due again.
    [<When("the price of (\\S+) is refreshed to ([\\d.]+) the next day")>]
    member _.WhenThePriceIsRefreshed(isin: string, price: string) =
        securities.Quotes(isin, price)
        let tomorrow = DateOnly.FromDateTime(DateTime.Today).AddDays 1
        let report = Securities.refreshPrices sources bus connection tomorrow [ isinOf isin ]
        Assert.Equal<Isin list>([ isinOf isin ], report.Updated)

    [<When("a new price of ([\\d.]+) (SEK|USD|EUR|GBP) is published for (\\S+)")>]
    member _.WhenANewPriceIsPublished(price: string, currency: string, isin: string) =
        let update: PriceUpdated =
            {
                Isin = isinOf isin
                Price = Price.parse price |> Result.defaultWith (fun reason -> failwith reason)
                Currency = currencyOf currency
                PricedOn = DateOnly(2025, 7, 1)
            }

        let work = connection.beginTransaction ()

        match bus.send (counting work.Database) update with
        | Ok() -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The price could not be published: %A" error

    [<Then("the exchange rates were read (\\d+) times? by the last (?:price publication|rate refresh)")>]
    member _.ThenTheRatesWereReadTimes(count: int) = Assert.Equal(count, rateLookups)

    [<Then("the second account's position (\\S+) is worth ([\\d.]+) (SEK|USD|EUR|GBP)")>]
    member _.ThenTheSecondPositionIsWorth(isin: string, amount: string, currency: string) =
        Waiting.eventually (fun () ->
            assertMoney amount currency (positionOf secondAccountId isin).CurrentValue.InAccountCurrency)

    [<Then("the valuation account holds (\\d+) position")>]
    member _.ThenTheAccountHoldsPositions(count: int) =
        Waiting.eventually (fun () ->
            match Overview.read query accountId with
            | Some(Account.Savings savings) -> Assert.Equal(count, savings.Securities.Length)
            | other -> failwithf "Expected a savings account but the overview reports %A" other)

    [<When("the valuation account buys (\\d+) of (\\S+)")>]
    member _.WhenTheAccountBuys(quantity: int, isin: string) = trade "Köp" quantity isin

    [<When("the valuation account sells (\\d+) of (\\S+)")>]
    member _.WhenTheAccountSells(quantity: int, isin: string) = trade "Sälj" quantity isin

    /// Gives the overview the transactions directly, keeps its answer and rolls back.
    member private _.GiveTheOverview(transactions: Transaction list) =
        let work = connection.beginTransaction ()
        let written: TransactionsWritten = { AccountId = accountId; Transactions = transactions; Version = 2 }
        refusal <- Some(Overview.updateSavings work.Database written)
        work.rollback ()

    [<When("the overview is given a buy of the unstored security (\\S+)")>]
    member this.WhenTheOverviewIsGivenAnUnstoredBuy(isin: string) = this.GiveTheOverview [ buyOf isin ]

    [<When("the overview is given buys of the unstored securities (\\S+) and (\\S+)")>]
    member this.WhenTheOverviewIsGivenUnstoredBuys(first: string, second: string) =
        this.GiveTheOverview [ buyOf first; buyOf second ]

    [<When("the overview is given deposits in ([A-Z]{3}), ([A-Z]{3}) and ([A-Z]{3})")>]
    member this.WhenTheOverviewIsGivenDeposits(first: string, second: string, third: string) =
        this.GiveTheOverview
            [
                for currency in [ first; second; third ] ->
                    Deposit(DateOnly(2025, 7, 1), oneIn (currencyOf currency))
            ]

    [<Then("the overview refuses ([A-Z]{3}) because the account is in ([A-Z]{3})")>]
    member _.ThenTheOverviewRefusesTheCurrency(refused: string, held: string) =
        let mismatch = MoneyError.CurrencyMismatch(currencyOf held, currencyOf refused)
        Assert.Equal(Some(Error(OverviewError.CurrencyMismatch mismatch)), refusal)

    [<Then("the valuation account is stored with the kind \"([^\"]+)\"")>]
    member _.ThenTheAccountIsStoredWithTheKind(kind: string) =
        Waiting.eventually (fun () ->
            let stored =
                query.query ("select kind from ov_cash where account_id = @id", [ "@id", AccountId.value accountId :> obj ])
                |> List.map (fun row -> string row.["kind"])

            Assert.Equal<string list>([ kind ], stored))

    /// The overview schema had this column until nothing read it any more.
    [<Given("a valuation database whose positions have a price date column")>]
    member _.GivenPositionsWithAPriceDateColumn() =
        let work = connection.beginTransaction ()
        work.Database.execute ("alter table ov_security add column priced_on text", []) |> ignore
        work.commit ()

    [<Then("the overview refuses the unstored security (\\S+)")>]
    member _.ThenTheOverviewRefuses(isin: string) =
        Assert.Equal(Some(Error(OverviewError.UnknownSecurity(isinOf isin))), refusal)

    [<Then("the position (\\S+) is named \"([^\"]+)\"")>]
    member _.ThenThePositionIsNamed(isin: string, name: string) =
        Waiting.eventually (fun () -> Assert.Equal(name, (positionOf accountId isin).Name))

    [<Then("the position (\\S+) is worth ([\\d.]+) (SEK|USD|EUR|GBP) locally and ([\\d.]+) (SEK|USD|EUR|GBP) to the account")>]
    member _.ThenThePositionIsWorth(isin: string, local: string, localCurrency: string, held: string, heldCurrency: string) =
        Waiting.eventually (fun () ->
            let value = (positionOf accountId isin).CurrentValue
            assertMoney local localCurrency value.InSecurityCurrency
            assertMoney held heldCurrency value.InAccountCurrency)
