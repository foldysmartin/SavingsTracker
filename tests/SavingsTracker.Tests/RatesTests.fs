namespace SavingsTracker.Tests

open System
open System.Globalization
open System.IO
open global.Xunit
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Rates

/// Contract checks for the rates library: parsing the ECB feed, reading a stored snapshot, and
/// converting between currencies (ADR 0004). Each fact gets a temporary SQLite file it applies the
/// rates schema to and deletes when it finishes.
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

    /// Serves the canned feed on a stub the refresh reads from, and refreshes once into the given
    /// database. Returns the stored rates.
    let private refreshWith send (payload: string) (connection: Connection) =
        use stub = WireMockServer.Start()
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(payload: string)) |> ignore

        let work = connection.beginTransaction ()

        let url =
            stub.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        let outcome = Rates.refreshExchangeRates url send work.Database

        work.commit ()
        outcome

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
    [<InlineData("""<Cube currency="USD" rate="1.0850"/>""", "the feed carries no dated cube")>]
    [<InlineData("""<Cube time="27/11/2026"/>""", "the feed date is not yyyy-MM-dd: 27/11/2026")>]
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

    [<Fact>]
    let ``a feed that cannot be reached is a failed fetch`` () =
        let connection, cleanup = tempDatabase ()

        try
            let work = connection.beginTransaction ()
            let outcome = Rates.refreshExchangeRates "http://127.0.0.1:1/" (fun _ _ -> Ok()) work.Database
            work.rollback ()

            match outcome with
            | Error(FetchFailed reason) -> Assert.NotEmpty reason
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected FetchFailed but got: %A" error
        finally
            cleanup ()

    [<Fact>]
    let ``a snapshot that cannot be saved is a failed store and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            use stub = WireMockServer.Start()
            stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(eurofxref)) |> ignore
            let url = stub.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

            let work = connection.beginTransaction ()

            let readOnly =
                { new Database with
                    member _.query(sql, parameters) = work.Database.query (sql, parameters)
                    member _.querySingle(sql, parameters) = work.Database.querySingle (sql, parameters)
                    member _.execute(_, _) = failwith "The disk is full." }

            let sent = ref 0

            let send _ _ =
                sent.Value <- sent.Value + 1
                Ok()

            let outcome = Rates.refreshExchangeRates url send readOnly
            work.rollback ()

            match outcome with
            | Error(StorageFailed reason) -> Assert.Equal("The disk is full.", reason)
            | Ok _ -> failwith "Expected the refresh to fail."
            | Error error -> failwithf "Expected StorageFailed but got: %A" error

            Assert.Equal(0, sent.Value)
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
    let ``a refresh sends one converter into every currency`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshCollecting connection with
            | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok _, [ message ] ->
                Assert.Equal(DateOnly.FromDateTime DateTime.Today, message.OnDate)

                for currency in [ SEK; USD; EUR; GBP ] do
                    let rates = CurrencyTable.get currency message.Rates
                    Assert.Equal(currency, rates.BaseCurrency)
                    Assert.Equal(message.OnDate, rates.OnDate)
            | Ok _, messages -> failwithf "Expected exactly one message but got %d" messages.Length
        finally
            cleanup ()

    [<Fact>]
    let ``the sent converters agree with the stored snapshot`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshCollecting connection with
            | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok _, [ message ] ->
                for amount, baseCurrency in [ money USD "10.00", SEK; money GBP "10.00", EUR; money SEK "10.00", GBP ] do
                    let expected = (ratesInto baseCurrency connection).Convert amount
                    Assert.Equal(expected, (CurrencyTable.get baseCurrency message.Rates).Convert amount)
            | Ok _, messages -> failwithf "Expected exactly one message but got %d" messages.Length
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh returns today's stored snapshot and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly.FromDateTime DateTime.Today) [ "EUR", "1"; "USD", "2"; "SEK", "20"; "GBP", "2" ]

            match refreshCollecting connection with
            | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok rates, messages ->
                Assert.Empty messages
                Assert.Equal(EUR, rates.BaseCurrency)
                Assert.Equal(money EUR "50.00", rates.Convert(money USD "100.00"))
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
