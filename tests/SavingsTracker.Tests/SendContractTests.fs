namespace SavingsTracker.Tests

open System
open global.Xunit
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Securities
open SavingsTracker.Rates
open SavingsTracker.Tests.Property

/// Contract checks for how a module sends a message: through the Database it wrote the change to,
/// so both are stored or neither is, and with an error of its own when the message is not stored
/// (ADR 0004).
///
/// Every fact has a database of its own: the stub bus stores its messages in a table no module
/// owns, and some facts change security prices, categories and exchange rates.
module SendContractTests =
    let private messageTable = "create table sent_message (type text not null)"

    /// Stores the type of each message through the Database it is given, then reports the outcome.
    type private StoringBus(outcome: Result<unit, DatabaseError>) =
        let mutable usedDatabases: Database list = []

        /// The Database each send was given, oldest first.
        member _.UsedDatabases = usedDatabases

        interface MessageBus with
            member _.send<'a> (database: Database) (_: 'a) : Result<unit, DatabaseError> =
                usedDatabases <- usedDatabases @ [ database ]

                database.execute ("insert into sent_message (type) values (@type)", [ "@type", typeof<'a>.Name :> obj ])
                |> ignore

                outcome

            member _.subscribe<'a, 'error>(_: Database -> 'a -> Result<unit, 'error>) : unit =
                invalidOp "the stub bus delivers nothing"

    let private storing () = StoringBus(Ok())

    let private diskFull = DatabaseError "disk full"

    let private failing () = StoringBus(Error diskFull)

    let private newDatabase () =
        new TemporaryDatabase(
            [
                Transactions.schemaScript
                Current.schemaScript
                Securities.schemaScript
                Rates.schemaScript
                messageTable
            ]
        )

    let private accountId = Valid.accountId "Send contract"

    let private apple =
        Isin.parse "US0378331005" |> Result.defaultWith (fun reason -> failwith reason)

    let private today = DateOnly.FromDateTime DateTime.Today

    let private deposit =
        Deposit(DateOnly(2025, 9, 1), Money.parse SEK "100" |> Result.defaultWith (fun reason -> failwith reason))

    let private sourcesOf (services: SecuritiesStub) : SecuritySources =
        { OpenFigiUrl = services.Url; YahooUrl = services.Url }

    let private rowsOf (connection: Connection) (table: string) : Row list =
        (Connection.readDatabase connection).query (sprintf "select * from %s order by rowid" table, [])

    let private sentMessages (connection: Connection) : string list =
        rowsOf connection "sent_message" |> List.map (fun row -> string row.["type"])

    /// Runs the write with a bus that stores its messages, and commits.
    let private commit (connection: Connection) (write: MessageBus -> Database -> Result<'value, 'error>) : unit =
        let work = connection.beginTransaction ()

        match write (storing ()) work.Database with
        | Ok _ -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "Expected the write to succeed but got %A" error

    /// Runs the write with a bus that cannot store its message and rolls back, as the owner of the
    /// unit of work does. The table and the stored messages must be as they were before.
    let private assertFailedSend
        (connection: Connection)
        (table: string)
        (expected: Result<'value, 'error>)
        (write: MessageBus -> Database -> Result<'value, 'error>)
        =
        let changesBefore = rowsOf connection table
        let messagesBefore = sentMessages connection
        let bus = failing ()
        let work = connection.beginTransaction ()

        let outcome = write bus work.Database
        work.rollback ()

        Assert.Equal(expected, outcome)
        Assert.Same(work.Database, Assert.Single bus.UsedDatabases)
        Assert.Equal<Row list>(changesBefore, rowsOf connection table)
        Assert.Equal<string list>(messagesBefore, sentMessages connection)

    let private createSavings (bus: MessageBus) (database: Database) =
        Transactions.create bus.send database accountId SEK

    let private createCurrent (bus: MessageBus) (database: Database) =
        Current.create bus.send database accountId SEK

    [<Fact>]
    let ``a savings account whose message is not stored is not created`` () =
        use file = newDatabase ()

        createSavings
        |> assertFailedSend file.Connection "tx_transaction" (Error(SavingsTracker.Savings.CreateError.MessageNotStored diskFull))

    [<Fact>]
    let ``transactions whose message is not stored are not written`` () =
        use file = newDatabase ()
        commit file.Connection createSavings

        (fun (bus: MessageBus) database -> Transactions.apply bus.send database accountId [ deposit ])
        |> assertFailedSend file.Connection "tx_transaction" (Error(TransactionError.MessageNotStored diskFull))

    [<Fact>]
    let ``a current account whose message is not stored is not created`` () =
        use file = newDatabase ()

        createCurrent
        |> assertFailedSend file.Connection "ca_cash" (Error(SavingsTracker.Accounts.CreateError.MessageNotStored diskFull))

    [<Fact>]
    let ``cash whose message is not stored is not updated`` () =
        use file = newDatabase ()
        commit file.Connection createCurrent

        (fun (bus: MessageBus) database -> Current.updateCashAccount bus.send database accountId 1 50m)
        |> assertFailedSend file.Connection "ca_cash" (Error(CashError.MessageNotStored diskFull))

    [<Fact>]
    let ``a category whose message is not stored is not changed`` () =
        use file = newDatabase ()
        let sources = sourcesOf (SecuritiesStub())
        Securities.resolve sources (storing ()) file.Connection apple |> Result.isOk |> Assert.True

        (fun (bus: MessageBus) database -> Securities.categorise bus.send database apple Gold)
        |> assertFailedSend file.Connection "se_security" (Error(CategoryError.MessageNotStored diskFull))

    [<Fact>]
    let ``a security whose message is not stored is not resolved`` () =
        use file = newDatabase ()
        let sources = sourcesOf (SecuritiesStub())

        let outcome = Securities.resolve sources (failing ()) file.Connection apple

        Assert.Equal(Error(SecurityError.StorageFailed(apple, "disk full")), outcome)
        Assert.Empty(rowsOf file.Connection "se_security")
        Assert.Empty(rowsOf file.Connection "se_price")
        Assert.Empty(sentMessages file.Connection)

    [<Fact>]
    let ``a price whose message is not stored is not refreshed`` () =
        use file = newDatabase ()
        let services = SecuritiesStub()
        let sources = sourcesOf services
        Securities.resolve sources (storing ()) file.Connection apple |> Result.isOk |> Assert.True
        services.Quotes(Isin.value apple, "120")
        let securitiesBefore = rowsOf file.Connection "se_security"
        let pricesBefore = rowsOf file.Connection "se_price"

        let report = Securities.refreshPrices sources (failing ()) file.Connection (today.AddDays 1) [ apple ]

        Assert.Equal<SecurityError list>([ SecurityError.StorageFailed(apple, "disk full") ], report.Failed)
        Assert.Empty report.Updated
        Assert.Equal<Row list>(securitiesBefore, rowsOf file.Connection "se_security")
        Assert.Equal<Row list>(pricesBefore, rowsOf file.Connection "se_price")
        Assert.Equal<string list>([ "PriceUpdated" ], sentMessages file.Connection)

    [<Fact>]
    let ``exchange rates whose message is not stored are not refreshed`` () =
        use file = newDatabase ()
        use feed = WireMockServer.Start()

        feed
            .Given(Request.Create().UsingGet())
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(200)
                    .WithBody(
                        """<Cube><Cube time="2026-11-27"><Cube currency="USD" rate="1.0850"/><Cube currency="SEK" rate="11.5000"/><Cube currency="GBP" rate="0.8500"/></Cube></Cube>"""
                    )
            )
        |> ignore

        let url = feed.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        let bus = failing ()
        let outcome = Rates.refreshExchangeRates url RatesDownload.generousTimeout (bus :> MessageBus).send file.Connection

        // ExchangeRates holds a function, so only the error can be compared.
        Assert.Equal(Error(RefreshError.StorageFailed "disk full"), Result.map ignore outcome)
        Assert.Single bus.UsedDatabases |> ignore
        Assert.Empty(rowsOf file.Connection "er_snapshot")
        Assert.Empty(sentMessages file.Connection)

    [<Fact>]
    let ``an import whose message is not stored writes no transactions`` () =
        use file = newDatabase ()
        commit file.Connection createSavings
        let transactionsBefore = rowsOf file.Connection "tx_transaction"
        let messagesBefore = sentMessages file.Connection

        let export =
            "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n2025-08-29;Insättning;;;1000;SEK;;"

        let outcome =
            SavingsTracker.Avanza.Import.Import.parse (sourcesOf (SecuritiesStub())) (failing ()) file.Connection accountId export

        Assert.Equal(Error [ SavingsTracker.Avanza.Import.ImportError.Storage "The import could not be saved." ], outcome)
        Assert.Equal<Row list>(transactionsBefore, rowsOf file.Connection "tx_transaction")
        Assert.Equal<string list>(messagesBefore, sentMessages file.Connection)
