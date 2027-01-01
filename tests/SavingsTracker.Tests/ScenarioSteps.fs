namespace SavingsTracker.Tests

open System
open System.Globalization
open global.Xunit
open Microsoft.Data.Sqlite
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Avanza.Import

/// The step definitions for every feature. TickSpec resolves steps across the whole assembly,
/// so a step text may be declared only once; the scenario state lives here and each scenario
/// gets a fresh instance.
type ScenarioSteps(scenario: ScenarioDatabase) =
    let database = DatabaseFixture(lazy scenario.Tracker)

    // Every scenario gets an account of its own, so parallel scenarios sharing one database and one
    // bus never see each other's rows.
    let newAccountId () = TestAccount.named (Guid.NewGuid().ToString "N")

    let mutable accountId = newAccountId ()

    let mutable accountCreated = false

    // Each scenario that imports gets services of its own, so it sees only its own requests.
    let securities = lazy (SecuritiesStub())
    let mutable listedBefore = 0
    let mutable quotedBefore = 0

    let mutable csv: string = ""
    let mutable importOutcome: Result<int, ImportError list> option = None
    let mutable applyOutcome: Result<int, TransactionError> option = None
    let mutable applyFailure: exn option = None

    // The transactions a scenario has described but not yet written, in the order it described them.
    let mutable planned: Transaction list = []

    let mutable announced: TransactionsWritten list = []

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let currencyOf (text: string) =
        Currency.parse text |> Result.defaultWith (fun reason -> failwith reason)

    /// One unit of the currency, for a fee or tax whose currency is what matters.
    let oneIn (currency: string) =
        Money.parse (currencyOf currency) "1" |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    /// The scenario's account as the overview reports it once it has followed every save.
    let overviewOf accountId =
        match OverviewReading.caughtUp database.ReadDatabase accountId with
        | Account.Savings savings -> savings
        | Account.Current _ -> failwith "Expected a savings account but the overview reports a current one."

    let storedTransactions () =
        let _, transactions = database.ReadTransactions accountId
        transactions

    let accountVersion () =
        let current, _ = database.ReadTransactions accountId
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

    /// The stored sells, so a scenario that also holds a buy can still assert on its one sell.
    let storedSells () =
        storedTransactions ()
        |> List.choose (function
            | Sell _ as sell -> Some sell
            | _ -> None)

    /// The stored buys, so a scenario that also holds a sell can still assert on its one buy.
    let storedBuys () =
        storedTransactions ()
        |> List.choose (function
            | Buy _ as buy -> Some buy
            | _ -> None)

    let isinOf (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    let oneShare =
        Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)

    let unitPrice =
        Price.parse "10" |> Result.defaultWith (fun reason -> failwith reason)

    let sampleBuy () =
        let day = nextDay
        nextDay <- nextDay + 1

        match (Isin.parse "IE00B77D4428", Money.parse SEK "100", Price.parse "10", Quantity.parse "1") with
        | Ok isin, Ok cost, Ok price, Ok quantity ->
            Buy(isin, DateOnly(2025, 7, day), price, cost, None, quantity)
        | _ -> failwith "The sample transaction could not be built."

    let createFreshAccount currency =
        accountId <- newAccountId ()

        database.CreateAccount(accountId, currency)
        accountCreated <- true

    let ensureAccount () =
        if not accountCreated then
            database.CreateAccount(accountId, SEK)
            accountCreated <- true

    let applyMany count =
        // A unit of work: begin, apply, and leave the caller to commit or roll back.
        ensureAccount ()
        // Stored before the unit of work begins, which would otherwise hold the write lock.
        database.Resolve [ isinOf "IE00B77D4428" ]
        let work = database.BeginWork ()
        let transactions = [ for _ in 1 .. count -> sampleBuy () ]

        applyOutcome <-
            Some(Transactions.apply (fun _ _ -> Ok()) work.Database accountId transactions)

    let importCsv () =
        listedBefore <- securities.Value.ListedIsins.Length
        quotedBefore <- securities.Value.QuotedIsins.Length

        let sources = SecurityServices.sourcesAt securities.Value.Url

        // Import.parse opens, commits and rolls back its own units of work on the connection.
        importOutcome <- Some(Import.parse sources database.Bus database.Connection accountId csv)

    // Shared setup

    [<Given("a fresh account")>]
    member _.GivenAFreshAccount() = createFreshAccount SEK

    // Import feature

    [<Given("the CSV")>]
    member _.GivenTheCsv(text: string) = csv <- text

    [<When("I import the file")>]
    member this.WhenIImportTheFile() =
        ensureAccount ()
        importCsv ()

    [<When("I import the file into it")>]
    member _.WhenIImportTheFileIntoIt() = importCsv ()

    [<When("I import the file with (CRLF|CR) line endings")>]
    member this.WhenIImportTheFileWithLineEndings(name: string) =
        let ending = if name = "CRLF" then "\r\n" else "\r"
        this.WhenIImportTheCsv(csv.ReplaceLineEndings ending)

    [<When("I import the CSV")>]
    member this.WhenIImportTheCsv(text: string) =
        csv <- text
        this.WhenIImportTheFile()

    [<When("I import the file again")>]
    member this.WhenIImportAgain() = this.WhenIImportTheFile()

    [<Then("the security (\\S+) has dividends ([-\\d.]+)")>]
    member _.ThenTheSecurityHasDividends(isin: string, dividends: string) =
        let expected = Decimal.Parse(dividends, NumberStyles.Number, CultureInfo.InvariantCulture)
        let overview = overviewOf accountId

        match overview.Securities |> List.tryFind (fun security -> Isin.value security.Isin = isin) with
        | Some security -> Assert.Equal(expected, Money.value security.Dividends)
        | None -> failwithf "The overview has no security %s. Stored: %A" isin overview.Securities

    [<Then("the security (\\S+) has owned (\\d+), cost ([\\d.]+) and sold ([\\d.]+)")>]
    member _.ThenTheSecurityHas(isin: string, owned: int, cost: string, sold: string) =
        let expectedCost = Decimal.Parse(cost, NumberStyles.Number, CultureInfo.InvariantCulture)
        let expectedSold = Decimal.Parse(sold, NumberStyles.Number, CultureInfo.InvariantCulture)
        let overview = overviewOf accountId

        match overview.Securities |> List.tryFind (fun security -> Isin.value security.Isin = isin) with
        | Some security ->
            Assert.Equal(owned, Quantity.value security.Owned)
            Assert.Equal(expectedCost, Money.value security.TotalCost)
            Assert.Equal(expectedSold, Money.value security.TotalSold)
        | None -> failwithf "The overview has no security %s. Stored: %A" isin overview.Securities

    [<Then("the overview cash is ([-\\d.]+)")>]
    member _.ThenTheOverviewCashIs(amount: string) =
        let expected = Decimal.Parse(amount, NumberStyles.Number, CultureInfo.InvariantCulture)
        Assert.Equal(expected, Money.value (overviewOf accountId).Cash)

    [<Then("the overview has no securities")>]
    member _.ThenTheOverviewHasNoSecurities() =
        Assert.Empty (overviewOf accountId).Securities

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

        match storedSells () with
        | [ Sell(_, _, rowPrice, rowProceeds, _, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf proceeds, Money.value rowProceeds)
        | other -> failwithf "Expected one sell but stored %A" other

    [<Then("the sell has a fee of ([\\d.]+)")>]
    member _.ThenTheSellHasAFeeOf(fee: string) =
        match storedSells () with
        | [ Sell(_, _, _, _, rowFee, _) ] -> Assert.Equal(Some(money fee), rowFee)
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
        let stored = storedSells ()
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

        match storedSells () with
        | [ Sell(_, _, rowPrice, rowProceeds, rowFee, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf proceeds, Money.value rowProceeds)
            Assert.Equal(Some(decimalOf fee), rowFee |> Option.map Money.value)
        | other -> failwithf "Expected one sell but stored %A" other

    [<Then("there is one buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneBuyOf(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        let stored = storedBuys ()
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

    // Interest and capital gains tax feature

    [<Given("a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenADepositOf(amount: string, date: string) =
        planned <- planned @ [ Deposit(dateOf date, money amount) ]

    [<Given("an interest payment of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenAnInterestPayment(amount: string, date: string) =
        planned <- planned @ [ InterestPayment(dateOf date, money amount) ]

    [<Given("a capital gains tax of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenACapitalGainsTax(amount: string, date: string) =
        planned <- planned @ [ CapitalGainsTax(dateOf date, money amount) ]

    [<When("I apply them and commit")>]
    member _.WhenIApplyThemAndCommit() =
        // A unit of work: begin, apply the planned transactions through the shared bus so the
        // overview handler runs inside it, then keep both by committing.
        let work = database.BeginWork ()
        applyOutcome <- Some(Transactions.apply database.Bus.send work.Database accountId planned)
        database.Commit ()

    [<Then("the stored transaction is an interest payment of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenStoredIsInterestPayment(amount: string, date: string) =
        match storedTransactions () with
        | [ InterestPayment(rowDate, rowAmount) ] ->
            Assert.Equal(dateOf date, rowDate)
            Assert.Equal(money amount, rowAmount)
        | other -> failwithf "Expected one interest payment but stored %A" other

    [<Then("the stored transaction is a capital gains tax of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenStoredIsCapitalGainsTax(amount: string, date: string) =
        match storedTransactions () with
        | [ CapitalGainsTax(rowDate, rowAmount) ] ->
            Assert.Equal(dateOf date, rowDate)
            Assert.Equal(money amount, rowAmount)
        | other -> failwithf "Expected one capital gains tax but stored %A" other

    // Securities an import resolves

    [<Given("the listing service does not know (\\S+)")>]
    member _.GivenTheListingServiceDoesNotKnow(isin: string) = securities.Value.CannotFind isin

    [<When("the listing service now knows (\\S+)")>]
    member _.WhenTheListingServiceNowKnows(isin: string) = securities.Value.CanFind isin

    [<Given("the quote service has no price for (\\S+)")>]
    member _.GivenTheQuoteServiceHasNoPrice(isin: string) = securities.Value.WithoutQuote isin

    [<Then("the last import fetched only (.+)")>]
    member _.ThenTheLastImportFetchedOnly(isins: string) =
        let expected = isins.Split([| " and " |], StringSplitOptions.None) |> List.ofArray |> List.sort
        let listed = securities.Value.ListedIsins |> List.skip listedBefore |> List.sort
        let quoted = securities.Value.QuotedIsins |> List.skip quotedBefore |> List.sort
        Assert.Equal<string list>(expected, listed)
        Assert.Equal<string list>(expected, quoted)

    [<Then("the last import made no requests")>]
    member _.ThenTheLastImportMadeNoRequests() =
        Assert.Empty(securities.Value.ListedIsins |> List.skip listedBefore)
        Assert.Empty(securities.Value.QuotedIsins |> List.skip quotedBefore)

    [<Then("the import reports that the user's account has not been created")>]
    member _.ThenTheImportReportsTheUncreatedAccount() =
        let reason =
            sprintf "account %s of user %s has not been created" (NormalizedName.value accountId.Account) (NormalizedName.value accountId.User)

        Assert.Equal(Some(Error [ ImportError.Storage reason ]), importOutcome)

    [<Then("the import reports only that (\\S+) could not be resolved")>]
    member _.ThenTheImportReportsUnresolved(isin: string) =
        match importOutcome with
        | Some(Error [ UnresolvedSecurity(unresolved, SavingsTracker.Securities.SecurityError.NotFound _) ]) ->
            Assert.Equal(isin, Isin.value unresolved)
        | other -> failwithf "Expected %s alone to be unresolved but got %A" isin other

    [<Then("the security (\\S+) is stored")>]
    member _.ThenTheSecurityIsStored(isin: string) =
        Assert.True((SavingsTracker.Securities.Securities.read database.ReadDatabase (isinOf isin)).IsSome)

    [<Then("the security (\\S+) is not stored")>]
    member _.ThenTheSecurityIsNotStored(isin: string) =
        Assert.True((SavingsTracker.Securities.Securities.read database.ReadDatabase (isinOf isin)).IsNone)

    [<Then("the security (\\S+) is stored without a quote")>]
    member _.ThenTheSecurityIsStoredWithoutAQuote(isin: string) =
        match SavingsTracker.Securities.Securities.read database.ReadDatabase (isinOf isin) with
        | Some security -> Assert.Equal(SavingsTracker.Securities.Quote.Unquoted, security.Quote)
        | None -> failwithf "The security %s is not stored." isin

    // Unknown security feature

    [<Given("a buy of the security (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenABuyOfTheSecurity(isin: string, date: string) =
        planned <- planned @ [ Buy(isinOf isin, dateOf date, unitPrice, money "10", None, oneShare) ]

    [<Given("a sell of the security (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenASellOfTheSecurity(isin: string, date: string) =
        planned <- planned @ [ Sell(isinOf isin, dateOf date, unitPrice, money "10", None, oneShare) ]

    [<Given("a dividend of the security (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenADividendOfTheSecurity(isin: string, date: string) =
        planned <- planned @ [ Dividend(isinOf isin, dateOf date, oneShare, money "10", money "0", money "0") ]

    [<Then("apply reports the unknown security (\\S+)")>]
    member _.ThenApplyReportsTheUnknownSecurity(isin: string) =
        match applyOutcome with
        | Some(Error(TransactionError.UnknownSecurity unknown)) -> Assert.Equal(isin, Isin.value unknown)
        | other -> failwithf "Expected an unknown-security failure but got %A" other

    // Account currency feature

    [<Given("a fresh account in ([A-Z]{3})")>]
    member _.GivenAFreshAccountIn(currency: string) = createFreshAccount (currencyOf currency)

    [<Given("a deposit of ([\\d.]+) ([A-Z]{3}) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenADepositInCurrency(amount: string, currency: string, date: string) =
        let deposited =
            Money.parse (currencyOf currency) amount |> Result.defaultWith (fun reason -> failwith reason)

        planned <- planned @ [ Deposit(dateOf date, deposited) ]

    [<Given("the security (\\S+) is already stored")>]
    member _.GivenTheSecurityIsAlreadyStored(isin: string) = database.Resolve [ isinOf isin ]

    [<Given("a buy of (\\S+) with a fee in ([A-Z]{3}) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenABuyWithAFeeIn(isin: string, currency: string, date: string) =
        planned <- planned @ [ Buy(isinOf isin, dateOf date, unitPrice, money "10", Some(oneIn currency), oneShare) ]

    [<Given("a sell of (\\S+) with a fee in ([A-Z]{3}) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenASellWithAFeeIn(isin: string, currency: string, date: string) =
        planned <- planned @ [ Sell(isinOf isin, dateOf date, unitPrice, money "10", Some(oneIn currency), oneShare) ]

    [<Given("a dividend of (\\S+) with tax in ([A-Z]{3}) and an ADR fee in ([A-Z]{3}) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenADividendWithTaxAndAdrFeeIn(isin: string, taxCurrency: string, adrFeeCurrency: string, date: string) =
        planned <-
            planned
            @ [ Dividend(isinOf isin, dateOf date, oneShare, money "10", oneIn taxCurrency, oneIn adrFeeCurrency) ]

    [<When("I apply them and record what is announced")>]
    member _.WhenIApplyThemAndRecordWhatIsAnnounced() =
        let work = database.BeginWork ()

        let record (_: Database) message =
            announced <- announced @ [ message ]
            Ok()

        applyOutcome <- Some(Transactions.apply record work.Database accountId planned)
        database.Commit ()

    [<Then("apply reports that the account holds ([A-Z]{3}) and not ([A-Z]{3})")>]
    member _.ThenApplyReportsTheCurrencyMismatch(held: string, refused: string) =
        let expected = TransactionError.CurrencyMismatch(MoneyError.CurrencyMismatch(currencyOf held, currencyOf refused))
        Assert.Equal(Some(Error expected), applyOutcome)

    [<Then("nothing was announced")>]
    member _.ThenNothingWasAnnounced() = Assert.Empty announced

    [<Then("the import fails because the account holds ([A-Z]{3}) and not ([A-Z]{3})")>]
    member _.ThenTheImportFailsWithACurrencyMismatch(held: string, refused: string) =
        let expected = ImportError.CurrencyMismatch(MoneyError.CurrencyMismatch(currencyOf held, currencyOf refused))
        Assert.Equal(Some(Error [ expected ]), importOutcome)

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

    /// Applies the planned transactions through a database that runs the action before each write,
    /// then rolls back.
    member private _.ApplyWithEachWritePrecededBy(beforeWrite: Database -> unit) =
        let work = database.BeginWork ()

        let intercepted =
            { new Database with
                member _.query(sql, parameters) = work.Database.query (sql, parameters)
                member _.querySingle(sql, parameters) = work.Database.querySingle (sql, parameters)

                member _.execute(sql, parameters) =
                    beforeWrite work.Database
                    work.Database.execute (sql, parameters) }

        try
            try
                applyOutcome <- Some(Transactions.apply (fun _ _ -> Ok()) intercepted accountId planned)
            with error ->
                applyFailure <- Some error
        finally
            database.Rollback ()

    [<When("I apply them while another writer stores a deposit first")>]
    member this.WhenIApplyThemWhileAnotherWriterIsFirst() =
        this.ApplyWithEachWritePrecededBy(fun other ->
            match Transactions.apply (fun _ _ -> Ok()) other accountId [ Deposit(DateOnly(2025, 1, 1), money "5") ] with
            | Ok 1 -> ()
            | outcome -> failwithf "The other writer could not store its deposit: %A" outcome)

    [<When("I apply them while the disk is full")>]
    member this.WhenIApplyThemWhileTheDiskIsFull() =
        let sqliteFull = 13
        this.ApplyWithEachWritePrecededBy(fun _ -> raise (SqliteException("The disk is full.", sqliteFull)))

    [<Then("apply reports a version conflict between (\\d+) and (\\d+)")>]
    member _.ThenApplyReportsAVersionConflict(expected: int, actual: int) =
        Assert.Equal(Some(Error(TransactionError.VersionConflict(expected, actual))), applyOutcome)

    [<Then("apply fails with the database's own error")>]
    member _.ThenApplyFailsWithTheDatabaseError() =
        Assert.Equal(None, applyOutcome)
        Assert.Equal(Some "The disk is full.", applyFailure |> Option.map (fun error -> error.Message))

    /// Stores the creation row as text, as a database written earlier holds it.
    [<Given("an account in ([A-Z]{3}) whose creation row has the kind \"([^\"]+)\"")>]
    member _.GivenAnAccountWhoseCreationRowHasTheKind(currency: string, kind: string) =
        accountId <- newAccountId ()

        let work = database.BeginWork ()

        work.Database.execute (
            """insert into tx_transaction (user_name, account_name, occurred_on, kind, amount, currency, version)
               values (@user, @account, '2025-01-01', @kind, 0, @currency, 1)""",
            TestAccount.parameters accountId @ [ "@kind", kind :> obj; "@currency", currency :> obj ]
        )
        |> ignore

        database.Commit ()
        accountCreated <- true

    [<Then("apply reports (\\d+) written")>]
    member _.ThenApplyReports(count: int) =
        match applyOutcome with
        | Some(Ok written) -> Assert.Equal(count, written)
        | Some(Error error) -> failwithf "Expected a successful apply but got %A" error
        | None -> failwith "No apply ran. Add a 'When I apply ...' step."

    [<Given("an account that was never created")>]
    member _.GivenAnAccountThatWasNeverCreated() =
        accountId <- newAccountId ()
        accountCreated <- false

    [<When("I apply a deposit to it")>]
    member _.WhenIApplyADepositToIt() =
        let work = database.BeginWork ()
        applyOutcome <- Some(Transactions.apply (fun _ _ -> Ok()) work.Database accountId [ Deposit(DateOnly(2025, 9, 1), money "100") ])
        database.Rollback ()

    [<Then("apply reports an unknown account")>]
    member _.ThenApplyReportsAnUnknownAccount() =
        match applyOutcome with
        | Some(Error(TransactionError.UnknownAccount _)) -> ()
        | other -> failwithf "Expected an unknown-account failure but got %A" other

    [<Then("the account version is (\\d+)")>]
    member _.ThenTheAccountVersionIs(expected: int) = Assert.Equal(expected, accountVersion ())

    [<Then("the stored transaction list is empty")>]
    member _.ThenTheStoredListIsEmpty() = Assert.Empty(storedTransactions ())

    [<Then("the stored transaction list has (\\d+) transaction")>]
    member _.ThenTheStoredListHas(count: int) =
        Assert.Equal(count, storedTransactions () |> List.length)

    // Overselling feature

    [<Then("the import fails with an oversell of (\\d+) shares of (\\S+)")>]
    member _.ThenTheImportFailsWithOversell(shortfall: int, isin: string) =
        let matches =
            match importOutcome with
            | Some(Error errors) ->
                errors
                |> List.exists (function
                    | Oversell(rowIsin, _, shortBy) -> Isin.value rowIsin = isin && shortBy = shortfall
                    | _ -> false)
            | _ -> false

        Assert.True(matches, sprintf "Expected an oversell of %d shares of %s, got %A" shortfall isin importOutcome)

    [<When("a second import of")>]
    member this.WhenASecondImportOf(text: string) =
        csv <- text
        this.WhenIImportTheFile()
