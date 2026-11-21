namespace SavingsTracker.Tests.Import

open System
open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker
open SavingsTracker.Avanza.Import

type ImportSteps() =
    let mutable database: Database option = None
    let mutable lastTransaction: SavingsTracker.Persistence.Transaction option = None
    let mutable csv: string = ""
    let mutable outcome: Result<int, ImportError list> option = None
    let mutable stored: Transaction list = []

    let openDatabase () =
        match database with
        | Some value -> value
        | None -> failwith "The scenario has no database. Add a 'Given a fresh database' step."

    let refresh () =
        let _, transactions = Transactions.read (openDatabase ()) (BrokerId.Broker "AVANZA")
        stored <- transactions

    let parseErrors () =
        match outcome with
        | Some(Error errors) ->
            errors
            |> List.collect (function
                | ParseFailed failures -> failures
                | _ -> [])
        | Some(Ok inserted) -> failwithf "Expected a parse failure but the import inserted %d" inserted
        | None -> failwith "No import ran. Add a 'When I import the file' step."

    [<Given("a fresh database")>]
    member _.GivenAFreshDatabase() =
        match Persistence.openConnection (ConnectionString ":memory:") with
        | Connection(openedDatabase, openedTransaction) ->
            // The schema is created and committed before the scenario's import begins, so a
            // failed import rolls back only its own work. The in-memory database outlives the
            // first transaction because SQLite keeps it while the connection is open.
            openedDatabase.execute (Transactions.schemaScript, []) |> ignore
            openedDatabase.execute (Overview.schemaScript, []) |> ignore
            openedTransaction.commit ()
            database <- Some openedDatabase
            lastTransaction <- Some openedTransaction

    [<Given("the CSV")>]
    member _.GivenTheCsv(text: string) = csv <- text

    [<When("I import the file")>]
    member _.WhenIImportTheFile() =
        match (database, lastTransaction) with
        | Some openedDatabase, Some previous ->
            let openedTransaction = previous.beginTransaction ()

            match Import.parse (Connection(openedDatabase, openedTransaction)) csv with
            | Ok inserted ->
                openedTransaction.commit ()
                outcome <- Some(Ok inserted)
            | Error errors ->
                openedTransaction.rollback ()
                outcome <- Some(Error errors)
            lastTransaction <- Some openedTransaction
        | _ -> failwith "The scenario has no database. Add a 'Given a fresh database' step."

        refresh ()

    [<Then("the import reports (\\d+) inserted")>]
    member _.ThenTheImportReports(count: int) =
        match outcome with
        | Some(Ok inserted) -> Assert.Equal(count, inserted)
        | Some(Error errors) -> failwithf "Expected a successful import but got %A" errors
        | None -> failwith "No import ran. Add a 'When I import the file' step."

    [<Then("no transactions are stored")>]
    member _.ThenNoTransactionsAreStored() = Assert.Empty stored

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

    [<Then("there is one buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.ThenThereIsOneBuyOf(isin: string, date: string) =
        let expectedDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        Assert.Single stored |> ignore

        match stored with
        | [ Buy(rowIsin, rowDate, _, _, _, _) ] ->
            Assert.Equal(isin, Isin.value rowIsin)
            Assert.Equal(expectedDate, rowDate)
        | other -> failwithf "Expected one buy but stored %A" other

    [<Then("it has quantity (\\d+), price ([\\d.]+), cost ([\\d.]+) and fee ([\\d.]+)")>]
    member _.ThenItHas(quantity: int, price: string, cost: string, fee: string) =
        let decimalOf (text: string) =
            Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

        match stored with
        | [ Buy(_, _, rowPrice, rowCost, rowFee, rowQuantity) ] ->
            Assert.Equal(quantity, Quantity.value rowQuantity)
            Assert.Equal(decimalOf price, Price.value rowPrice)
            Assert.Equal(decimalOf cost, Money.value rowCost)
            Assert.Equal(Some(decimalOf fee), rowFee |> Option.map Money.value)
        | other -> failwithf "Expected one buy but stored %A" other
