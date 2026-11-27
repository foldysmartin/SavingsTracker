namespace SavingsTracker.Tests

open System
open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker
open SavingsTracker.Messaging
open SavingsTracker.Avanza.Import
open SavingsTracker.InMemoryBus

/// The step definitions for every feature. TickSpec resolves steps across the whole assembly,
/// so a step text may be declared only once; the scenario state lives here and each scenario
/// gets a fresh instance.
type ScenarioSteps() =
    let database = new DatabaseFixture()
    let testBroker =
        BrokerId.parse "AVANZA" |> Result.defaultWith (fun reason -> failwith reason)

    // One bus per scenario, subscribed before any scenario step runs.
    let bus = InMemoryBus.create ()

    do
        bus.subscribe<TransactionsWritten, OverviewError> (fun writtenTo written ->
            Overview.update writtenTo written.BrokerId written.Transactions)

    let mutable csv: string = ""
    let mutable importOutcome: Result<int, ImportError list> option = None
    let mutable applyOutcome: Result<int, TransactionError> option = None

    let storedTransactions () =
        let _, transactions = Transactions.read database.Database testBroker
        transactions

    let brokerVersion () =
        let current, _ = Transactions.read database.Database testBroker
        current

    let parseErrors () =
        match importOutcome with
        | Some(Error errors) ->
            errors
            |> List.collect (function
                | ParseFailed failures -> failures
                | _ -> [])
        | Some(Ok inserted) -> failwithf "Expected a parse failure but the import inserted %d" inserted
        | None -> failwith "No import ran. Add a 'When I import the file' step."

    let mutable nextDay = 1

    let sampleBuy () =
        let day = nextDay
        nextDay <- nextDay + 1

        match (Isin.parse "IE00B77D4428", Money.parse SEK "100", Price.parse "10", Quantity.parse "1") with
        | Ok isin, Ok cost, Ok price, Ok quantity ->
            Buy(isin, DateOnly(2025, 7, day), price, cost, None, quantity)
        | _ -> failwith "The sample transaction could not be built."

    let applyMany count =
        // A unit of work: begin, apply, and leave the caller to commit or roll back.
        database.BeginWork () |> ignore
        let transactions = [ for _ in 1 .. count -> sampleBuy () ]

        applyOutcome <-
            Some(Transactions.apply (fun _ -> Ok()) database.Database testBroker transactions)

    // Shared setup

    [<Given("a fresh database")>]
    member _.GivenAFreshDatabase() = database.Open ()

    // Import feature

    [<Given("the CSV")>]
    member _.GivenTheCsv(text: string) = csv <- text

    [<When("I import the file")>]
    member this.WhenIImportTheFile() =
        // Import.parse begins its own transaction on the connection's root handle.
        let pending = database.CurrentTransaction

        // Import.parse owns the commit or rollback of the transaction it is handed, so the
        // fixture needs a fresh one for whatever runs next.
        importOutcome <- Some(Import.parse bus (Connection(database.Database, pending)) testBroker csv)

    [<When("I import the CSV")>]
    member this.WhenIImportTheCsv(text: string) =
        csv <- text
        this.WhenIImportTheFile()

    [<When("I import the file again")>]
    member this.WhenIImportAgain() = this.WhenIImportTheFile()

    [<Then("the security (\\S+) has dividends ([-\\d.]+)")>]
    member _.ThenTheSecurityHasDividends(isin: string, dividends: string) =
        let expected = Decimal.Parse(dividends, NumberStyles.Number, CultureInfo.InvariantCulture)
        let overview = Overview.read database.Database testBroker

        match
            overview.Securities
            |> List.tryFind (fun security -> Isin.value security.Isin = isin)
        with
        | Some security -> Assert.Equal(expected, Money.value security.Dividends)
        | None -> failwithf "The overview has no security %s. Stored: %A" isin overview.Securities

    [<Then("the security (\\S+) has owned (\\d+), cost ([\\d.]+) and sold ([\\d.]+)")>]
    member _.ThenTheSecurityHas(isin: string, owned: int, cost: string, sold: string) =
        let expectedCost = Decimal.Parse(cost, NumberStyles.Number, CultureInfo.InvariantCulture)
        let expectedSold = Decimal.Parse(sold, NumberStyles.Number, CultureInfo.InvariantCulture)
        let overview = Overview.read database.Database testBroker

        match
            overview.Securities
            |> List.tryFind (fun security -> Isin.value security.Isin = isin)
        with
        | Some security ->
            Assert.Equal(owned, Quantity.value security.Owned)
            Assert.Equal(expectedCost, Money.value security.TotalCost)
            Assert.Equal(expectedSold, Money.value security.TotalSold)
        | None -> failwithf "The overview has no security %s. Stored: %A" isin overview.Securities

    [<Then("the overview cash is ([-\\d.]+)")>]
    member _.ThenTheOverviewCashIs(amount: string) =
        let expected = Decimal.Parse(amount, NumberStyles.Number, CultureInfo.InvariantCulture)
        let overview = Overview.read database.Database testBroker
        Assert.Equal(expected, Money.value overview.Cash)

    [<Then("there are (\\d+) stored transactions")>]
    member _.ThenThereAreStoredTransactions(count: int) =
        Assert.Equal(count, storedTransactions () |> List.length)

    [<Then("the import reports (\\d+) inserted")>]
    member _.ThenTheImportReports(count: int) =
        match importOutcome with
        | Some(Ok inserted) -> Assert.Equal(count, inserted)
        | Some(Error errors) -> failwithf "Expected a successful import but got %A" errors
        | None -> failwith "No import ran. Add a 'When I import the file' step."

    [<Then("no transactions are stored")>]
    member _.ThenNoTransactionsAreStored() = Assert.Empty(storedTransactions ())

    [<Then("the import fails with a parse error on line (\\d+)")>]
    member _.ThenTheImportFailsOnLine(line: int) =
        let failures = parseErrors ()
        Assert.NotEmpty failures
        Assert.Contains(failures, fun failure -> failure.Line = line)

    [<Then("the reason names \"([^\"]+)\"")>]
    member _.ThenTheReasonNames(text: string) =
        let failures = parseErrors ()
        Assert.NotEmpty failures
        Assert.Contains(failures, fun failure -> failure.Reason.Contains text)

    [<Then("the import fails with (\\d+) parse errors")>]
    member _.ThenTheImportFailsWith(count: int) = Assert.Equal(count, parseErrors () |> List.length)

    [<Then("the parse errors are on lines ([\\d and]+)")>]
    member _.ThenTheParseErrorsAreOn(lines: string) =
        let expected =
            lines.Split([| " and " |], StringSplitOptions.None)
            |> Array.map (fun line -> Int32.Parse(line.Trim(), CultureInfo.InvariantCulture))
            |> List.ofArray

        let actual = parseErrors () |> List.map (fun failure -> failure.Line) |> List.sort
        Assert.Equal<int list>(List.sort expected, actual)

    [<Then("the import fails with a redemption disagreement on (\\S+)")>]
    member _.ThenRedemptionDisagreement(field: string) =
        let matches =
            match importOutcome with
            | Some(Error errors) ->
                errors
                |> List.exists (function
                    | RedemptionDisagreement(_, _, name) -> name = field
                    | _ -> false)
            | _ -> false

        Assert.True(matches, sprintf "Expected a redemption disagreement on %s, got %A" field importOutcome)

    [<Then("the sell has quantity (\\d+), price ([\\d.]+) and proceeds ([\\d.]+)")>]
    member _.ThenTheSellHas(quantity: int, price: string, proceeds: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match storedTransactions () with
        | [ Sell(_, _, rowPrice, rowProceeds, _, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf proceeds, Money.value rowProceeds)
        | other -> failwithf "Expected one sell but stored %A" other

    [<Then("the dividend on (\\d{4}-\\d{2}-\\d{2}) has an adr fee of ([\\d.]+)")>]
    member _.ThenTheDividendHasAdrFee(date: string, adrFee: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let expectedFee = Decimal.Parse(adrFee, NumberStyles.Number, CultureInfo.InvariantCulture)

        match
            storedTransactions ()
            |> List.tryFind (function
                | Dividend(_, rowDate, _, _, _, _) -> rowDate = expectedDate
                | _ -> false)
        with
        | Some(Dividend(_, _, _, _, _, rowAdrFee)) -> Assert.Equal(expectedFee, Money.value rowAdrFee)
        | _ -> failwithf "No dividend on %s was stored" date

    [<Then("the import fails with an unattachable adr fee for ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenUnattachableAdr(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)

        let matches =
            match importOutcome with
            | Some(Error errors) ->
                errors
                |> List.exists (function
                    | UnattachableAdr(rowIsin, rowDate) ->
                        Isin.value rowIsin = isin && rowDate = expectedDate
                    | _ -> false)
            | _ -> false

        Assert.True(matches, sprintf "Expected an unattachable ADR fee for %s on %s, got %A" isin date importOutcome)

    [<Then("there is one dividend of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneDividendOf(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let stored = storedTransactions ()
        Assert.Single stored |> ignore

        match stored with
        | [ Dividend(rowIsin, rowDate, _, _, _, _) ] ->
            Assert.Equal(isin, Isin.value rowIsin)
            Assert.Equal(expectedDate, rowDate)
        | other -> failwithf "Expected one dividend but stored %A" other

    [<Then("it has quantity (\\d+), amount ([\\d.]+), tax ([\\d.]+) and adr fee ([\\d.]+)")>]
    member _.ThenItHasDividendFigures(quantity: int, amount: string, tax: string, adrFee: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match storedTransactions () with
        | [ Dividend(_, _, rowQuantity, rowAmount, rowTax, rowAdrFee) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf amount, Money.value rowAmount)
            Assert.Equal(decimalOf tax, Money.value rowTax)
            Assert.Equal(decimalOf adrFee, Money.value rowAdrFee)
        | other -> failwithf "Expected one dividend but stored %A" other

    [<Then("there is one lending interest stored")>]
    member _.ThenOneLendingInterest() =
        let count =
            storedTransactions ()
            |> List.filter (function
                | LendingInterest _ -> true
                | _ -> false)
            |> List.length

        Assert.Equal(1, count)

    [<Then("there is one deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneDepositOf(amount: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let expectedAmount = Decimal.Parse(amount, NumberStyles.Number, CultureInfo.InvariantCulture)

        let deposits =
            storedTransactions ()
            |> List.choose (function
                | Deposit(rowDate, rowAmount) -> Some(rowDate, rowAmount)
                | _ -> None)

        Assert.Single deposits |> ignore

        match deposits with
        | [ (rowDate, rowAmount) ] ->
            Assert.Equal(expectedDate, rowDate)
            Assert.Equal(expectedAmount, Money.value rowAmount)
        | other -> failwithf "Expected one deposit but stored %A" other

    [<Then("there is one dividend and one lending interest stored")>]
    member _.ThenOneDividendAndOneLendingInterest() =
        let stored = storedTransactions ()

        Assert.Contains(stored, function
            | Dividend _ -> true
            | _ -> false)

        Assert.Contains(stored, function
            | LendingInterest _ -> true
            | _ -> false)

        Assert.Equal(2, List.length stored)

    [<Then("there is one sell of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneSellOf(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let stored = storedTransactions ()
        Assert.Single stored |> ignore

        match stored with
        | [ Sell(rowIsin, rowDate, _, _, _, _) ] ->
            Assert.Equal(isin, Isin.value rowIsin)
            Assert.Equal(expectedDate, rowDate)
        | other -> failwithf "Expected one sell but stored %A" other

    [<Then("it has quantity (\\d+), price ([\\d.]+), proceeds ([\\d.]+) and fee ([\\d.]+)")>]
    member _.ThenItHasSellFigures(quantity: int, price: string, proceeds: string, fee: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match storedTransactions () with
        | [ Sell(_, _, rowPrice, rowProceeds, rowFee, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf proceeds, Money.value rowProceeds)
            Assert.Equal(Some(decimalOf fee), rowFee |> Option.map Money.value)
        | other -> failwithf "Expected one sell but stored %A" other

    [<Then("there is one buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneBuyOf(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let stored = storedTransactions ()
        Assert.Single stored |> ignore

        match stored with
        | [ Buy(rowIsin, rowDate, _, _, _, _) ] ->
            Assert.Equal(isin, Isin.value rowIsin)
            Assert.Equal(expectedDate, rowDate)
        | other -> failwithf "Expected one buy but stored %A" other

    [<Then("it has quantity (\\d+), price ([\\d.]+) and cost ([\\d.]+)")>]
    member _.ThenItHasQuantityPriceCost(quantity: int, price: string, cost: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match storedTransactions () with
        | [ Buy(_, _, rowPrice, rowCost, _, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf cost, Money.value rowCost)
        | other -> failwithf "Expected one buy but stored %A" other

    [<Then("it has quantity (\\d+), price ([\\d.]+), cost ([\\d.]+) and fee ([\\d.]+)")>]
    member _.ThenItHas(quantity: int, price: string, cost: string, fee: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match storedTransactions () with
        | [ Buy(_, _, rowPrice, rowCost, rowFee, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf cost, Money.value rowCost)
            Assert.Equal(Some(decimalOf fee), rowFee |> Option.map Money.value)
        | other -> failwithf "Expected one buy but stored %A" other

    // Versioning feature

    [<When("I apply (\\d+) transactions")>]
    member _.WhenIApply(count: int) =
        applyMany count
        database.Commit ()

    [<When("I apply (\\d+) more transactions")>]
    member _.WhenIApplyMore(count: int) =
        applyMany count
        database.Commit ()

    [<When("I apply (\\d+) transaction and roll back")>]
    member _.WhenIApplyAndRollBack(count: int) =
        applyMany count
        database.Rollback ()

    [<When("I apply (\\d+) transaction without committing")>]
    member _.WhenIApplyWithoutCommitting(count: int) =
        applyMany count

    [<When("I apply (\\d+) transaction and commit")>]
    member _.WhenIApplyAndCommit(count: int) =
        applyMany count
        database.Commit ()

    [<Then("apply reports (\\d+) written")>]
    member _.ThenApplyReports(count: int) =
        match applyOutcome with
        | Some(Ok written) -> Assert.Equal(count, written)
        | Some(Error error) -> failwithf "Expected a successful apply but got %A" error
        | None -> failwith "No apply ran. Add a 'When I apply ...' step."

    [<Then("the broker version is (\\d+)")>]
    member _.ThenTheBrokerVersionIs(expected: int) = Assert.Equal(expected, brokerVersion ())

    [<Then("the stored transaction list is empty")>]
    member _.ThenTheStoredListIsEmpty() = Assert.Empty(storedTransactions ())

    [<Then("the stored transaction list has (\\d+) transaction")>]
    member _.ThenTheStoredListHas(count: int) =
        Assert.Equal(count, storedTransactions () |> List.length)
