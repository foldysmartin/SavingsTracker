namespace SavingsTracker.Tests.Import

open System
open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker
open SavingsTracker.Avanza.Import

type private PendingTransaction = SavingsTracker.Persistence.Transaction

type ImportSteps() =
    let mutable database: Database option = None
    let mutable transaction: PendingTransaction option = None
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

    [<Given("a fresh database")>]
    member _.GivenAFreshDatabase() =
        match Persistence.openConnection (ConnectionString ":memory:") with
        | Connection(openedDatabase, openedTransaction) ->
            openedDatabase.execute (Transactions.schemaScript, []) |> ignore
            openedDatabase.execute (Overview.schemaScript, []) |> ignore
            database <- Some openedDatabase
            transaction <- Some openedTransaction

    [<Given("the CSV")>]
    member _.GivenTheCsv(text: string) = csv <- text

    [<When("I import the file")>]
    member _.WhenIImportTheFile() =
        match (database, transaction) with
        | Some openedDatabase, Some openedTransaction ->
            match Import.parse (Connection(openedDatabase, openedTransaction)) csv with
            | Ok inserted ->
                openedTransaction.commit ()
                outcome <- Some(Ok inserted)
            | Error errors ->
                openedTransaction.rollback ()
                outcome <- Some(Error errors)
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
