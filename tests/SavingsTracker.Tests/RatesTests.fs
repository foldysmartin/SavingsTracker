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

    let private defaultRates =
        [ "2000-01-01", "EUR", "1"; "2000-01-01", "GBP", "0.85"; "2000-01-01", "SEK", "11.00"; "2000-01-01", "USD", "1.10" ]

    /// Every stored rate as its date, currency and rate, ordered by date and currency.
    let private storedRates (connection: Connection) : (string * string * string) list =
        (Connection.readDatabase connection).query ("select on_date, quote, rate from er_snapshot order by on_date, quote", [])
        |> List.map (fun row ->
            let text name = row |> List.find (fun (column, _) -> column = name) |> snd |> string
            text "on_date", text "quote", text "rate")

    let private execute (connection: Connection) (sql: string) =
        let work = connection.beginTransaction ()
        work.Database.execute (sql, []) |> ignore
        work.commit ()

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
        refreshWith (fun _ -> Ok()) payload connection

    [<Fact>]
    let ``a new database has the default rates`` () =
        let connection, cleanup = tempDatabase ()

        try
            Assert.Equal<(string * string * string) list>(defaultRates, storedRates connection)
        finally
            cleanup ()

    [<Fact>]
    let ``running the schema script again changes nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            execute connection Rates.schemaScript
            Assert.Equal<(string * string * string) list>(defaultRates, storedRates connection)
        finally
            cleanup ()

    [<Fact>]
    let ``a database that already has rates gets no default rates`` () =
        let connection, cleanup = tempDatabase ()

        try
            execute connection "delete from er_snapshot"
            storeSnapshot connection (DateOnly(2026, 11, 27)) [ "EUR", "1"; "USD", "1.0850" ]

            execute connection Rates.schemaScript

            Assert.Equal<(string * string * string) list>(
                [ "2026-11-27", "EUR", "1"; "2026-11-27", "USD", "1.0850" ],
                storedRates connection
            )
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh stores today's snapshot with the feed's supported quotes`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshFrom eurofxref connection with
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok rates ->
                Assert.Equal(DateOnly.FromDateTime DateTime.Today, rates.OnDate)

                let database = Connection.readDatabase connection
                let stored = Rates.exchangeRates database EUR |> Result.defaultWith (fun error -> failwithf "Expected stored rates but got: %A" error)

                // 1.00 of each quote is worth its rate in EUR.
                for (currency, expected) in [ USD, 0.92m; SEK, 0.09m; GBP, 1.18m ] do
                    match stored.Convert(money currency "1.00") with
                    | Ok converted -> Assert.Equal(expected, Money.value converted)
                    | Error error -> failwithf "Expected %A to convert but got: %A" currency error
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh of a feed missing a supported currency fails and stores and sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            let sent = ref 0

            let outcome =
                refreshWith
                    (fun _ ->
                        sent.Value <- sent.Value + 1
                        Ok())
                    partialFeed
                    connection

            match outcome with
            | Ok _ -> failwith "Expected a partial feed to fail the refresh."
            | Error(ParseFailed reason) -> Assert.Equal("the feed does not quote SEK, GBP", reason)
            | Error error -> failwithf "Expected ParseFailed but got: %A" error

            Assert.Equal<(string * string * string) list>(defaultRates, storedRates connection)
            Assert.Equal(0, sent.Value)
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh of a feed without a dated cube fails and says so`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshFrom (eurofxref.Replace(" time=\"2026-11-27\"", "")) connection with
            | Ok _ -> failwith "Expected a feed without a date to fail the refresh."
            | Error error -> Assert.Equal(ParseFailed "the feed carries no dated cube", error)
        finally
            cleanup ()

    [<Fact>]
    let ``a refresh stores the euro next to the feed's supported quotes`` () =
        let connection, cleanup = tempDatabase ()

        try
            refreshFrom eurofxref connection |> Result.isOk |> Assert.True

            let stored =
                (Connection.readDatabase connection).query ("select quote, rate from er_snapshot order by quote", [])
                |> List.map (fun row -> string row.["quote"], string row.["rate"])

            Assert.Equal<(string * string) list>(
                [ "EUR", "1"; "GBP", "0.8500"; "SEK", "11.5000"; "USD", "1.0850" ],
                stored
            )
        finally
            cleanup ()

    /// Refreshes the full feed into the connection, collecting every message the refresh sends.
    let private refreshCollecting (connection: Connection) =
        let messages = System.Collections.Generic.List<ExchangeRatesRefreshed>()

        let outcome =
            refreshWith
                (fun message ->
                    messages.Add message
                    Ok())
                eurofxref
                connection

        outcome, List.ofSeq messages

    [<Fact>]
    let ``a refresh downloads when only the default rates are stored`` () =
        let connection, cleanup = tempDatabase ()

        try
            Assert.Equal<(string * string * string) list>(defaultRates, storedRates connection)

            match refreshCollecting connection with
            | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok rates, messages ->
                Assert.Equal(1, messages.Length)
                Assert.Equal(DateOnly.FromDateTime DateTime.Today, rates.OnDate)
                // The feed's 1.0850 USD to the euro, not the default 1.10.
                Assert.Equal(Ok(money EUR "92.17"), rates.Convert(money USD "100.00"))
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
                let database = Connection.readDatabase connection

                for amount, baseCurrency in [ money USD "10.00", SEK; money GBP "10.00", EUR; money SEK "10.00", GBP ] do
                    let stored =
                        Rates.exchangeRates database baseCurrency
                        |> Result.defaultWith (fun error -> failwithf "Expected stored rates but got: %A" error)

                    let expected = stored.Convert amount
                    Assert.True(Result.isOk expected)
                    Assert.Equal(expected, (CurrencyTable.get baseCurrency message.Rates).Convert amount)
            | Ok _, messages -> failwithf "Expected exactly one message but got %d" messages.Length
        finally
            cleanup ()

    [<Fact>]
    let ``a second refresh on the same day sends nothing`` () =
        let connection, cleanup = tempDatabase ()

        try
            refreshCollecting connection |> ignore

            match refreshCollecting connection with
            | Error error, _ -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok _, messages -> Assert.Empty messages
        finally
            cleanup ()

    [<Fact>]
    let ``converting a stored snapshot cross-rates through EUR`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) [
                "EUR", "1"
                "USD", "1.0850"
                "SEK", "11.5000"
                "GBP", "0.8500"
            ]

            let database = Connection.readDatabase connection

            match Rates.exchangeRates database EUR with
            | Error error -> failwithf "Expected rates but got: %A" error
            | Ok rates ->
                Assert.Equal(EUR, rates.BaseCurrency)

                // 100 SEK into EUR: 100 / 11.5 rounds to 8.70.
                match rates.Convert(money SEK "100") with
                | Ok converted ->
                    Assert.Equal(EUR, Money.currency converted)
                    Assert.Equal(8.70m, Money.value converted)
                | Error error -> failwithf "Expected the conversion to succeed but got: %A" error

                // 100 EUR stays 100 EUR.
                match rates.Convert(money EUR "100") with
                | Ok converted -> Assert.Equal(100.00m, Money.value converted)
                | Error error -> failwithf "Expected the conversion to succeed but got: %A" error
        finally
            cleanup ()

    [<Fact>]
    let ``a non-EUR base cross-rates an amount through EUR`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) [
                "EUR", "1"
                "USD", "1.0850"
                "SEK", "11.5000"
                "GBP", "0.8500"
            ]

            let database = Connection.readDatabase connection

            match Rates.exchangeRates database SEK with
            | Error error -> failwithf "Expected rates but got: %A" error
            | Ok rates ->
                Assert.Equal(SEK, rates.BaseCurrency)

                // 100 USD into SEK: 100 * 11.5 / 1.085 rounds to 1059.91.
                match rates.Convert(money USD "100") with
                | Ok converted ->
                    Assert.Equal(SEK, Money.currency converted)
                    Assert.Equal(1059.91m, Money.value converted)
                | Error error -> failwithf "Expected the conversion to succeed but got: %A" error
        finally
            cleanup ()

    [<Fact>]
    let ``a database with no rates reports NoSnapshot`` () =
        let connection, cleanup = tempDatabase ()

        try
            execute connection "delete from er_snapshot"
            let database = Connection.readDatabase connection
            Assert.Equal(Error NoSnapshot, Rates.exchangeRates database EUR)
        finally
            cleanup ()

    [<Fact>]
    let ``a base currency absent from the snapshot reports MissingRate`` () =
        let connection, cleanup = tempDatabase ()

        try
            // The snapshot carries a rate for EUR and USD but not for GBP.
            storeSnapshot connection (DateOnly(2026, 11, 27)) [ "EUR", "1"; "USD", "1.0850" ]

            let database = Connection.readDatabase connection

            match Rates.exchangeRates database GBP with
            | Ok _ -> failwith "Expected the base currency to be reported as missing."
            | Error error -> Assert.Equal(MissingRate GBP, error)
        finally
            cleanup ()

    [<Fact>]
    let ``an amount currency absent from the snapshot reports MissingRate`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 27)) [ "EUR", "1"; "SEK", "11.5000" ]

            let database = Connection.readDatabase connection

            match Rates.exchangeRates database EUR with
            | Error error -> failwithf "Expected rates but got: %A" error
            | Ok rates ->
                match rates.Convert(money GBP "10") with
                | Ok _ -> failwith "Expected the amount currency to be reported as missing."
                | Error error -> Assert.Equal(MissingRate GBP, error)
        finally
            cleanup ()

    [<Fact>]
    let ``exchangeRates reports the latest stored date`` () =
        let connection, cleanup = tempDatabase ()

        try
            storeSnapshot connection (DateOnly(2026, 11, 26)) [ "EUR", "1" ]
            storeSnapshot connection (DateOnly(2026, 11, 27)) [ "EUR", "1" ]

            let database = Connection.readDatabase connection

            match Rates.exchangeRates database EUR with
            | Ok rates -> Assert.Equal(DateOnly(2026, 11, 27), rates.OnDate)
            | Error error -> failwithf "Expected stored rates but got: %A" error
        finally
            cleanup ()
