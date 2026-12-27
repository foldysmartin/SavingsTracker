namespace SavingsTracker.Tests

open System
open System.Globalization
open System.IO
open System.Threading
open System.Threading.Tasks
open global.Xunit
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Rates

/// Contract checks for the rates library: parsing the ECB feed, reading a stored snapshot, and
/// converting between currencies (ADR 0004). Each fact gets a temporary SQLite file it applies the
/// rates schema to and deletes when it finishes: every test sharing a database sees the same latest
/// rates, so a stored snapshot would change the result of another test.
module RatesTests =
    let private eurofxref =
        """<?xml version="1.0" encoding="UTF-8"?>
<gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
  <gesmes:subject>Reference rates</gesmes:subject>
  <gesmes:Sender>
    <gesmes:name>European Central Bank</gesmes:name>
  </gesmes:Sender>
  <Cube>
    <Cube time="2026-11-27">
      <Cube currency="USD" rate="1.0850"/>
      <Cube currency="SEK" rate="11.5000"/>
      <Cube currency="GBP" rate="0.8500"/>
      <Cube currency="JPY" rate="160.00"/>
      <Cube currency="NOK" rate="11.8000"/>
    </Cube>
  </Cube>
</gesmes:Envelope>"""

    /// A feed that quotes only some of the currencies the tracker supports, so a fact can prove a
    /// refresh refuses it.
    let private partialFeed =
        """<?xml version="1.0" encoding="UTF-8"?>
<gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
  <Cube>
    <Cube time="2026-11-27">
      <Cube currency="USD" rate="1.0850"/>
      <Cube currency="JPY" rate="160.00"/>
    </Cube>
  </Cube>
</gesmes:Envelope>"""

    let private dateText (date: DateOnly) = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)

    /// Boxes a text parameter as a non-null obj, which is what the query surface expects.
    let private parameter (text: string) : obj = text :> obj

    /// Opens a temporary SQLite file with the rates schema applied, returning the connection and
    /// the cleanup that deletes its files.
    let private tempDatabase () =
        let path =
            Path.Combine(Path.GetTempPath(), sprintf "savings-rates-%s.db" (Guid.NewGuid().ToString("N")))

        let connection = Persistence.openConnection (ConnectionString path)
        let work = connection.beginTransaction ()
        work.Database.execute (Rates.schemaScript, []) |> ignore
        work.commit ()

        let cleanup () =
            for suffix in [ ""; "-wal"; "-shm" ] do
                let candidate = path + suffix
                if File.Exists candidate then File.Delete candidate

        connection, cleanup

    /// Stores one snapshot by inserting its rows directly, so a fact controls the exact rates.
    let private storeSnapshot (connection: Connection) (date: DateOnly) (quotes: (string * string) list) =
        let work = connection.beginTransaction ()

        for (quote, rate) in quotes do
            work.Database.execute (
                "insert into er_snapshot (on_date, quote, rate) values (@date, @quote, @rate)",
                [ "@date", parameter (dateText date); "@quote", parameter quote; "@rate", parameter rate ]
            )
            |> ignore

        work.commit ()

    /// Every stored rate as its date, currency and rate, ordered by date and currency.
    let private storedRates (connection: Connection) : (string * string * string) list =
        (Connection.readDatabase connection).query ("select on_date, quote, rate from er_snapshot order by on_date, quote", [])
        |> List.map (fun row -> string row.["on_date"], string row.["quote"], string row.["rate"])

    let private money (currency: Currency) (text: string) =
        Money.parse currency text |> Result.defaultWith (fun reason -> failwith reason)

    /// Starts a feed that answers every request with the payload.
    let private feedOf (payload: string) : WireMockServer =
        let feed = WireMockServer.Start()
        feed.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(payload)) |> ignore
        feed

    let private urlOf (feed: WireMockServer) : string =
        feed.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

    let private execute (connection: Connection) (sql: string) =
        let work = connection.beginTransaction ()
        work.Database.execute (sql, []) |> ignore
        work.commit ()

    /// Refreshes once from a feed answering with the payload.
    let private refreshWith send (payload: string) (connection: Connection) =
        use feed = feedOf payload
        Rates.refreshExchangeRates (urlOf feed) RatesDownload.generousTimeout send connection

    let private refreshFrom (payload: string) (connection: Connection) =
        refreshWith (fun _ _ -> Ok()) payload connection

    let private completeQuotes = [ "EUR", "1"; "USD", "1.0850"; "SEK", "11.5000"; "GBP", "0.8500" ]

    let private quotesWithout (missing: string) =
        completeQuotes |> List.filter (fun (quote, _) -> quote <> missing)

    let private ratesInto (baseCurrency: Currency) (connection: Connection) =
        Rates.exchangeRates (Connection.readDatabase connection) baseCurrency

    /// The default rates are EUR 1, USD 1.10, SEK 11.00 and GBP 0.85, dated 2000-01-01.
    let private assertDefaultRates (connection: Connection) =
        let rates = ratesInto EUR connection
        Assert.Equal(DateOnly(2000, 1, 1), rates.OnDate)

        for amount in [ money EUR "100.00"; money USD "110.00"; money SEK "1100.00"; money GBP "85.00" ] do
            Assert.Equal(money EUR "100.00", rates.Convert amount)

    [<Fact>]
    let ``a new database gives the default rates and their date`` () =
        let connection, cleanup = tempDatabase ()

        try
            assertDefaultRates connection
        finally
            cleanup ()

    [<Theory>]
    [<InlineData("EUR")>]
    [<InlineData("USD")>]
    [<InlineData("SEK")>]
    [<InlineData("GBP")>]
    let ``a database with only an incomplete snapshot gives the default rates`` (missing: string) =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) (quotesWithout missing)
            assertDefaultRates connection
        finally
            cleanup ()

    [<Theory>]
    [<InlineData("EUR")>]
    [<InlineData("USD")>]
    [<InlineData("SEK")>]
    [<InlineData("GBP")>]
    let ``an incomplete latest snapshot is passed over for the latest complete one`` (missing: string) =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 25)) [ "EUR", "1"; "USD", "2"; "SEK", "20"; "GBP", "2" ]
            storeSnapshot connection (DateOnly(2026, 11, 26)) completeQuotes
            storeSnapshot connection (DateOnly(2026, 11, 27)) (quotesWithout missing)

            let rates = ratesInto EUR connection
            Assert.Equal(DateOnly(2026, 11, 26), rates.OnDate)
            Assert.Equal(money EUR "100.00", rates.Convert(money USD "108.50"))
        finally
            cleanup ()

    [<Fact>]
    let ``running the schema script again keeps the stored rates`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) completeQuotes
            let stored = storedRates connection

            let work = connection.beginTransaction ()
            work.Database.execute (Rates.schemaScript, []) |> ignore
            work.commit ()

            Assert.Equal<(string * string * string) list>(stored, storedRates connection)
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh stores today's snapshot with the feed's supported quotes`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshFrom eurofxref connection with
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok rates ->
                let today = DateOnly.FromDateTime DateTime.Today
                Assert.Equal(today, rates.OnDate)

                Assert.Equal<(string * string * string) list>(
                    [ "EUR", "1"; "GBP", "0.8500"; "SEK", "11.5000"; "USD", "1.0850" ]
                    |> List.map (fun (quote, rate) -> dateText today, quote, rate),
                    storedRates connection
                )

                let stored = ratesInto EUR connection
                Assert.Equal(today, stored.OnDate)

                // 1.00 of each quote is worth its rate in EUR.
                for currency, expected in [ USD, "0.92"; SEK, "0.09"; GBP, "1.18" ] do
                    Assert.Equal(money EUR expected, stored.Convert(money currency "1.00"))
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh of a feed missing a supported currency fails and stores and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            let sent = ref 0

            let outcome =
                refreshWith
                    (fun _ _ ->
                        sent.Value <- sent.Value + 1
                        Ok())
                    partialFeed
                    connection

            match outcome with
            | Ok _ -> failwith "Expected a partial feed to fail the refresh."
            | Error(ParseFailed reason) -> Assert.Equal("the feed does not quote SEK, GBP", reason)
            | Error error -> failwithf "Expected ParseFailed but got: %A" error

            Assert.Empty(storedRates connection)
            Assert.Equal(0, sent.Value)
        finally
            cleanup ()

    let private feedAnswering (cubes: string) =
        sprintf "<Envelope><Cube>%s</Cube></Envelope>" cubes

    [<Theory>]
    [<InlineData("", "the feed does not quote USD, SEK, GBP")>]
    [<InlineData("""<Cube time="2026-11-27"><Cube currency="USD" rate="1.0850"/><Cube currency="SEK" rate="eleven"/><Cube currency="GBP" rate="0.85"/></Cube>""",
                 "the feed does not quote SEK")>]
    let ``a feed that cannot be read says why`` (cubes: string) (reason: string) =
        let connection, cleanup = tempDatabase ()

        try
            match refreshFrom (feedAnswering cubes) connection with
            | Error(ParseFailed actual) -> Assert.Equal(reason, actual)
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected ParseFailed but got: %A" error
        finally
            cleanup ()

    /// The snapshot is stored under the day of the refresh, so the feed's own date is not needed.
    [<Theory>]
    [<InlineData("")>]
    [<InlineData(""" time="27/11/2026" """)>]
    let ``a feed without a valid date is accepted when it quotes every currency`` (date: string) =
        let connection, cleanup = tempDatabase ()

        try
            let cubes =
                sprintf
                    """<Cube%s><Cube currency="USD" rate="1.0850"/><Cube currency="SEK" rate="11.5000"/><Cube currency="GBP" rate="0.8500"/></Cube>"""
                    date

            match refreshFrom (feedAnswering cubes) connection with
            | Ok rates -> Assert.Equal(DateOnly.FromDateTime DateTime.Today, rates.OnDate)
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
        finally
            cleanup ()

    [<Theory>]
    [<InlineData("0", "1.0850", "SEK 0")>]
    [<InlineData("0.0000", "1.0850", "SEK 0.0000")>]
    [<InlineData("-11.5", "1.0850", "SEK -11.5")>]
    [<InlineData("0", "-1", "USD -1, SEK 0")>]
    let ``a feed with a rate that is not above zero is refused and the stored rates stay in use``
        (sek: string)
        (usd: string)
        (refused: string)
        =
        let connection, cleanup = tempDatabase ()

        try
            let yesterday = (DateOnly.FromDateTime DateTime.Today).AddDays -1
            storeSnapshot connection yesterday completeQuotes
            let stored = storedRates connection
            let sent = ref 0

            let send _ _ =
                sent.Value <- sent.Value + 1
                Ok()

            let feed =
                sprintf
                    """<Cube currency="USD" rate="%s"/><Cube currency="SEK" rate="%s"/><Cube currency="GBP" rate="0.85"/>"""
                    usd
                    sek
                |> feedAnswering

            match refreshWith send feed connection with
            | Error(ParseFailed reason) ->
                Assert.Equal(sprintf "the feed quotes a rate that is not above zero: %s" refused, reason)
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected ParseFailed but got: %A" error

            Assert.Equal(0, sent.Value)
            Assert.Equal<(string * string * string) list>(stored, storedRates connection)
            Assert.Equal(yesterday, (ratesInto EUR connection).OnDate)
        finally
            cleanup ()

    [<Fact>]
    let ``a rate of zero for a currency the app does not support is ignored`` () =
        let connection, cleanup = tempDatabase ()

        try
            let feed =
                feedAnswering
                    """<Cube currency="JPY" rate="0"/><Cube currency="NOK" rate="-1"/><Cube currency="USD" rate="1.0850"/><Cube currency="SEK" rate="11.5"/><Cube currency="GBP" rate="0.85"/>"""

            match refreshFrom feed connection with
            | Ok rates -> Assert.Equal(money EUR "92.17", rates.Convert(money USD "100.00"))
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error

            Assert.Equal(4, (storedRates connection).Length)
        finally
            cleanup ()

    [<Fact>]
    let ``a feed that cannot be reached is a failed fetch`` () =
        let connection, cleanup = tempDatabase ()

        try
            match Rates.refreshExchangeRates "http://127.0.0.1:1/" RatesDownload.generousTimeout (fun _ _ -> Ok()) connection with
            | Error(FetchFailed reason) -> Assert.NotEmpty reason
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected FetchFailed but got: %A" error
        finally
            cleanup ()

    let private assertStorageFailed (expected: string) (outcome: Result<ExchangeRates, RefreshError>) =
        match outcome with
        | Error(StorageFailed reason) -> Assert.Contains(expected, reason)
        | Ok _ -> failwith "Expected the refresh to fail."
        | Error error -> failwithf "Expected StorageFailed but got: %A" error

    /// Checks that nothing was stored and that the refresh left no unit of work open: this one could
    /// not begin while another holds the write lock.
    let private assertRolledBack (connection: Connection) =
        Assert.Empty(storedRates connection)
        storeSnapshot connection (DateOnly(2026, 11, 27)) completeQuotes
        Assert.Equal(4, (storedRates connection).Length)

    [<Fact>]
    let ``a snapshot that cannot be saved is a failed store and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            // GBP is refused after other currencies were accepted, so those must be rolled back.
            execute
                connection
                """create trigger refuse_gbp before insert on er_snapshot when new.quote = 'GBP'
                   begin select raise(abort, 'The disk is full.'); end"""

            let sent = ref 0

            let send _ _ =
                sent.Value <- sent.Value + 1
                Ok()

            refreshWith send eurofxref connection |> assertStorageFailed "The disk is full."
            Assert.Equal(0, sent.Value)

            execute connection "drop trigger refuse_gbp"
            assertRolledBack connection
        finally
            cleanup ()

    [<Fact>]
    let ``a failed send is a failed store and stores nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            refreshWith (fun _ _ -> Error(DatabaseError "disk full")) eurofxref connection
            |> assertStorageFailed "disk full"

            assertRolledBack connection
        finally
            cleanup ()

    [<Fact>]
    let ``a send that throws is a failed store and stores nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            refreshWith (fun _ _ -> failwith "The send threw.") eurofxref connection
            |> assertStorageFailed "The send threw."

            assertRolledBack connection
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh that cannot be committed is a failed store and stores nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            execute connection "create table parent (id integer primary key)"

            execute
                connection
                "create table child (parent_id integer references parent (id) deferrable initially deferred)"

            // The missing parent is only found when the unit of work commits.
            let sendOrphan (database: Database) (_: ExchangeRatesRefreshed) =
                database.execute ("insert into child (parent_id) values (1)", []) |> ignore
                Ok()

            refreshWith sendOrphan eurofxref connection |> assertStorageFailed "FOREIGN KEY constraint failed"
            assertRolledBack connection
        finally
            cleanup ()

    [<Fact>]
    let ``stored rates that cannot be read are a failed store and nothing is requested`` () =
        let connection, cleanup = tempDatabase ()

        try
            execute connection "drop table er_snapshot"
            use feed = feedOf eurofxref

            Rates.refreshExchangeRates (urlOf feed) RatesDownload.generousTimeout (fun _ _ -> Ok()) connection
            |> assertStorageFailed "no such table: er_snapshot"

            Assert.Empty feed.LogEntries
        finally
            cleanup ()

    /// How long a test waits for a signal before it fails.
    let private patience = TimeSpan.FromSeconds 20.0

    /// A feed that holds every response back until it is released. Each request is answered with its own
    /// rate for USD, the first with 2, the second with 3 and so on, so a test can tell whose rates were
    /// stored.
    type private HeldFeed(expectedRequests: int) =
        let arrived = new CountdownEvent(expectedRequests)
        let released = new ManualResetEventSlim(false)
        let requests = ref 1

        let respond () =
            let usd = Interlocked.Increment requests
            arrived.Signal() |> ignore
            released.Wait patience |> ignore

            sprintf
                """<Cube><Cube time="2026-11-27"><Cube currency="USD" rate="%d"/><Cube currency="SEK" rate="11.5"/><Cube currency="GBP" rate="0.85"/></Cube></Cube>"""
                usd

        let server = WireMockServer.Start()

        do
            server
                .Given(Request.Create().UsingGet())
                .RespondWith(Response.Create().WithStatusCode(200).WithBody(fun _ -> respond ()))
            |> ignore

        member _.Url = urlOf server

        /// Waits until every expected request has arrived.
        member _.WaitForRequests() =
            Assert.True(arrived.Wait patience, "The feed did not receive the expected requests.")

        member _.Release() = released.Set()

        interface IDisposable with
            member _.Dispose() =
                released.Set()
                server.Stop()
                server.Dispose()
                arrived.Dispose()
                released.Dispose()

    let private finished (refresh: Task<'a>) : 'a =
        Assert.True(refresh.Wait patience, "The refresh did not finish.")
        refresh.Result

    [<Fact>]
    let ``another unit of work commits while the feed's response is held back`` () =
        let connection, cleanup = tempDatabase ()

        try
            use feed = new HeldFeed(1)
            let yesterday = (DateOnly.FromDateTime DateTime.Today).AddDays -1

            let refresh =
                Task.Run(fun () -> Rates.refreshExchangeRates feed.Url RatesDownload.generousTimeout (fun _ _ -> Ok()) connection)

            feed.WaitForRequests()
            storeSnapshot connection yesterday completeQuotes
            Assert.Equal(yesterday, (ratesInto EUR connection).OnDate)
            Assert.False(refresh.IsCompleted, "The refresh finished before the feed answered.")

            feed.Release()

            match finished refresh with
            | Ok rates -> Assert.Equal(DateOnly.FromDateTime DateTime.Today, rates.OnDate)
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
        finally
            cleanup ()

    [<Fact>]
    let ``a feed that does not answer within the timeout is a failed fetch and stores and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            use feed = new HeldFeed(1)
            let sent = ref 0

            let send _ _ =
                sent.Value <- sent.Value + 1
                Ok()

            let shortTimeout = TimeSpan.FromMilliseconds 200.0

            let refresh =
                Task.Run(fun () -> Rates.refreshExchangeRates feed.Url shortTimeout send connection)

            // Far more than the timeout, and far less than the feed holds its response back.
            Assert.True(refresh.Wait(TimeSpan.FromSeconds 5.0), "The refresh ignored the timeout.")

            match refresh.Result with
            | Error(FetchFailed reason) -> Assert.NotEmpty reason
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected FetchFailed but got: %A" error

            Assert.Empty(storedRates connection)
            Assert.Equal(0, sent.Value)
        finally
            cleanup ()

    [<Fact>]
    let ``two refreshes at once store one snapshot, send one message and return the same rates`` () =
        let connection, cleanup = tempDatabase ()

        try
            use feed = new HeldFeed(2)
            let sent = System.Collections.Concurrent.ConcurrentQueue<ExchangeRatesRefreshed>()

            let send _ message =
                sent.Enqueue message
                Ok()

            let refreshes =
                [ for _ in 1..2 -> Task.Run(fun () -> Rates.refreshExchangeRates feed.Url RatesDownload.generousTimeout send connection) ]

            // Both have found no rates for today and are downloading.
            feed.WaitForRequests()
            feed.Release()

            let today = DateOnly.FromDateTime DateTime.Today
            let sample = money USD "100.00"

            let converted =
                refreshes
                |> List.map (fun refresh ->
                    match finished refresh with
                    | Ok rates ->
                        Assert.Equal(today, rates.OnDate)
                        rates.Convert sample
                    | Error error -> failwithf "Expected the refresh to succeed but got: %A" error)

            Assert.Equal({ OnDate = today }, Assert.Single sent)
            Assert.Equal(4, (storedRates connection).Length)
            Assert.Equal<Money list>(List.replicate 2 ((ratesInto EUR connection).Convert sample), converted)

            // The refresh that found the other's rates left no unit of work open.
            execute connection "delete from er_snapshot"
        finally
            cleanup ()

    /// Refreshes the full feed into the connection, collecting every message the refresh sends.
    let private refreshCollecting (connection: Connection) =
        let messages = System.Collections.Generic.List<ExchangeRatesRefreshed>()

        let outcome =
            refreshWith
                (fun _ message ->
                    messages.Add message
                    Ok())
                eurofxref
                connection

        outcome, List.ofSeq messages

    /// Refreshes and checks that the feed was downloaded: its 1.0850 USD to the euro is used and sent.
    let private assertDownloads (connection: Connection) =
        match refreshCollecting connection with
        | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
        | Ok rates, messages ->
            Assert.Equal(1, messages.Length)
            Assert.Equal(DateOnly.FromDateTime DateTime.Today, rates.OnDate)
            Assert.Equal(money EUR "92.17", rates.Convert(money USD "100.00"))
            Assert.Equal(money EUR "92.17", (ratesInto EUR connection).Convert(money USD "100.00"))

    [<Fact>]
    let ``a refresh downloads while only the default rates are known`` () =
        let connection, cleanup = tempDatabase ()

        try
            assertDefaultRates connection
            assertDownloads connection
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh downloads when today's stored snapshot is incomplete`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly.FromDateTime DateTime.Today) [ "EUR", "1"; "USD", "2"; "SEK", "20" ]
            assertDownloads connection
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh downloads when the latest stored snapshot is from an earlier day`` () =
        let connection, cleanup = tempDatabase ()

        try
            let yesterday = (DateOnly.FromDateTime DateTime.Today).AddDays(-1)
            storeSnapshot connection yesterday [ "EUR", "1"; "USD", "2"; "SEK", "20"; "GBP", "2" ]
            assertDownloads connection
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh sends its day once the new rates can be read through the same database`` () =
        let connection, cleanup = tempDatabase ()

        try
            let received = System.Collections.Generic.List<ExchangeRatesRefreshed * Money>()

            let send (database: Database) (message: ExchangeRatesRefreshed) =
                received.Add(message, (Rates.exchangeRates database EUR).Convert(money USD "100.00"))
                Ok()

            refreshWith send eurofxref connection |> Result.isOk |> Assert.True

            Assert.Equal(
                ({ OnDate = DateOnly.FromDateTime DateTime.Today }, money EUR "92.17"),
                Assert.Single received
            )
        finally
            cleanup ()

    [<Fact>]
    let ``today's stored rates are returned without a request, a message or the write lock`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly.FromDateTime DateTime.Today) [ "EUR", "1"; "USD", "2"; "SEK", "20"; "GBP", "2" ]
            use feed = feedOf eurofxref
            let sent = ref 0

            let send _ _ =
                sent.Value <- sent.Value + 1
                Ok()

            let writing = connection.beginTransaction ()
            let outcome = Rates.refreshExchangeRates (urlOf feed) RatesDownload.generousTimeout send connection
            writing.rollback ()

            match outcome with
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok rates ->
                Assert.Equal(EUR, rates.BaseCurrency)
                Assert.Equal(money EUR "50.00", rates.Convert(money USD "100.00"))

            Assert.Empty feed.LogEntries
            Assert.Equal(0, sent.Value)
        finally
            cleanup ()

    [<Fact>]
    let ``converting a stored snapshot cross-rates through EUR`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) completeQuotes
            let rates = ratesInto EUR connection
            Assert.Equal(EUR, rates.BaseCurrency)

            // 100 / 11.5 rounds to 8.70.
            Assert.Equal(money EUR "8.70", rates.Convert(money SEK "100"))
            Assert.Equal(money EUR "100.00", rates.Convert(money EUR "100"))
        finally
            cleanup ()

    [<Fact>]
    let ``a non-EUR base cross-rates an amount through EUR`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) completeQuotes
            let rates = ratesInto SEK connection
            Assert.Equal(SEK, rates.BaseCurrency)

            // 100 * 11.5 / 1.085 rounds to 1059.91.
            Assert.Equal(money SEK "1059.91", rates.Convert(money USD "100"))
        finally
            cleanup ()
