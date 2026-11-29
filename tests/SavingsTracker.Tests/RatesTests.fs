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

    /// A feed that quotes only some of the currencies the tracker supports, so a fact can prove an
    /// absent supported currency stays missing rather than being invented.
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

    let private money (currency: Currency) (text: string) =
        Money.parse currency text |> Result.defaultWith (fun reason -> failwith reason)

    /// Serves the canned feed on a stub the refresh reads from, and refreshes once into the given
    /// database. Returns the stored rates.
    let private refreshFrom (payload: string) (connection: Connection) =
        use stub = WireMockServer.Start()
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(payload: string)) |> ignore

        let work = connection.beginTransaction ()

        let url =
            stub.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        let outcome = Rates.refreshExchangeRates url (fun _ -> Ok()) work.Database

        work.commit ()
        outcome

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
    let ``a refresh stores only the supported currencies the feed quotes`` () =
        let connection, cleanup = tempDatabase ()

        try
            match refreshFrom partialFeed connection with
            | Error error -> failwithf "Expected the refresh to succeed but got: %A" error
            | Ok _ ->
                let database = Connection.readDatabase connection
                let stored = Rates.exchangeRates database EUR |> Result.defaultWith (fun error -> failwithf "Expected stored rates but got: %A" error)

                // USD was quoted and converts; GBP was not, so it stays missing. JPY in the feed is
                // not a supported currency and is skipped.
                match stored.Convert(money USD "1.00") with
                | Ok converted -> Assert.Equal(0.92m, Money.value converted)
                | Error error -> failwithf "Expected USD to convert but got: %A" error

                match stored.Convert(money GBP "1.00") with
                | Ok _ -> failwith "Expected an unquoted currency to be reported as missing."
                | Error error -> Assert.Equal(MissingRate GBP, error)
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
    let ``a snapshot with no rows reports NoSnapshot`` () =
        let connection, cleanup = tempDatabase ()

        try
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
