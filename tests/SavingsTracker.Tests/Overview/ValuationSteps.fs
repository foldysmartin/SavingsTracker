namespace SavingsTracker.Tests

open System
open System.Globalization
open System.IO
open global.Xunit
open TickSpec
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

    let sources =
        { OpenFigiUrl = securities.Url; YahooUrl = securities.Url }

    let openDatabase () =
        let path =
            Path.Combine(Path.GetTempPath(), sprintf "savingstracker-valuation-%s.db" (Guid.NewGuid().ToString "N"))

        let opened = Persistence.openConnection (ConnectionString path)
        let work = opened.beginTransaction ()

        for script in
            [ Transactions.schemaScript; Overview.schemaScript; Rates.schemaScript; Securities.schemaScript ] do
            work.Database.execute (script, []) |> ignore

        work.commit ()
        opened

    let connection = openDatabase ()
    let bus = InMemoryBus.create ()

    do
        bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
            Overview.updateSavings database written.AccountId written.Transactions)

        bus.subscribe<SavingsAccountCreated, OverviewError> (fun database created ->
            Overview.registerSavingsAccount database created.AccountId created.Currency)

    let query = Connection.readDatabase connection

    let accountId =
        AccountId.parse "Valuation" |> Result.defaultWith (fun reason -> failwith reason)

    let mutable accountCurrency = SEK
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

        match Transactions.create (fun message -> bus.send work.Database message) work.Database target currency with
        | Ok() -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The account could not be created: %A" error

    /// An export with one trade, on a day of its own so no two trades are merged.
    let exportOf (kind: string) (quantity: int) (isin: string) =
        let day = nextDay
        nextDay <- nextDay + 1
        let amount = if kind = "Köp" then "-100,00" else "100,00"

        sprintf
            "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n2025-07-%02d;%s;%d;10,00;%s;%s;;%s\n"
            day
            kind
            quantity
            amount
            (Currency.code accountCurrency)
            isin

    let import (target: AccountId) (text: string) =
        Import.parse sources bus connection target text

    let trade (kind: string) (quantity: int) (isin: string) =
        match import accountId (exportOf kind quantity isin) with
        | Ok 1 -> ()
        | other -> failwithf "Expected one imported trade but got %A" other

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

    [<When("the valuation account buys (\\d+) of (\\S+)")>]
    member _.WhenTheAccountBuys(quantity: int, isin: string) = trade "Köp" quantity isin

    [<When("the valuation account sells (\\d+) of (\\S+)")>]
    member _.WhenTheAccountSells(quantity: int, isin: string) = trade "Sälj" quantity isin

    [<When("the overview is given a buy of the unstored security (\\S+)")>]
    member _.WhenTheOverviewIsGivenAnUnstoredBuy(isin: string) =
        let buy =
            Buy(
                isinOf isin,
                DateOnly(2025, 7, 1),
                Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                Money.parse accountCurrency "1" |> Result.defaultWith (fun reason -> failwith reason),
                None,
                Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
            )

        let work = connection.beginTransaction ()
        refusal <- Some(Overview.updateSavings work.Database accountId [ buy ])
        work.rollback ()

    [<Then("the overview refuses the unstored security (\\S+)")>]
    member _.ThenTheOverviewRefuses(isin: string) =
        Assert.Equal(Some(Error(OverviewError.UnknownSecurity(isinOf isin))), refusal)

    [<Then("the position (\\S+) is named \"([^\"]+)\"")>]
    member _.ThenThePositionIsNamed(isin: string, name: string) =
        Assert.Equal(name, (positionOf accountId isin).Name)

    [<Then("the position (\\S+) is worth ([\\d.]+) (SEK|USD|EUR|GBP) locally and ([\\d.]+) (SEK|USD|EUR|GBP) to the account")>]
    member _.ThenThePositionIsWorth(isin: string, local: string, localCurrency: string, held: string, heldCurrency: string) =
        let value = (positionOf accountId isin).CurrentValue
        assertMoney local localCurrency value.InSecurityCurrency
        assertMoney held heldCurrency value.InAccountCurrency

    [<Then("no exchange rate snapshot is stored")>]
    member _.ThenNoSnapshotIsStored() =
        match Rates.exchangeRates query SEK with
        | Error NoSnapshot -> ()
        | other -> failwithf "Expected no snapshot but got %A" (Result.map (fun (rates: ExchangeRates) -> rates.OnDate) other)
