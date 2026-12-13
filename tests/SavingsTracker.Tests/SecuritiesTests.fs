namespace SavingsTracker.Tests

open System
open System.IO
open System.Collections.Generic
open global.Xunit
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging
open SavingsTracker.InMemoryBus
open SavingsTracker.Securities

/// Contract checks for the securities library (ADR 0004). Each fact gets a temporary SQLite file
/// it applies the securities schema to and deletes when it finishes.
module SecuritiesTests =
    let private isin (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    /// Opens a temporary SQLite file with the securities schema applied, returning the connection
    /// and the cleanup that deletes its files.
    let private tempDatabase () =
        let path =
            Path.Combine(Path.GetTempPath(), sprintf "savings-securities-%s.db" (Guid.NewGuid().ToString("N")))

        let connection = Persistence.openConnection (ConnectionString path)
        let work = connection.beginTransaction ()
        work.Database.execute (Securities.schemaScript, []) |> ignore
        work.commit ()

        let cleanup () =
            for suffix in [ ""; "-wal"; "-shm" ] do
                let candidate = path + suffix
                if File.Exists candidate then File.Delete candidate

        connection, cleanup

    [<Fact>]
    let ``the schema script can be applied twice`` () =
        let connection, cleanup = tempDatabase ()

        try
            let work = connection.beginTransaction ()
            work.Database.execute (Securities.schemaScript, []) |> ignore
            work.commit ()
        finally
            cleanup ()

    [<Fact>]
    let ``read returns nothing for an unknown ISIN`` () =
        let connection, cleanup = tempDatabase ()

        try
            let database = Connection.readDatabase connection
            Assert.Equal(None, Securities.read database (isin "US0378331005"))
        finally
            cleanup ()

    [<Fact>]
    let ``readMany returns an empty map for unknown ISINs`` () =
        let connection, cleanup = tempDatabase ()

        try
            let database = Connection.readDatabase connection
            let found = Securities.readMany database [ isin "US0378331005"; isin "SE0000115446" ]
            Assert.True(Map.isEmpty found)
        finally
            cleanup ()

    // ----- resolve -----

    let private apple = "US0378331005"
    let private today = DateOnly.FromDateTime DateTime.Today

    /// One OpenFIGI listing: name, ticker and exchange code.
    let private listingJson (name: string, ticker: string, exchCode: string) =
        sprintf """{ "figi": "BBG000000000", "name": "%s", "ticker": "%s", "exchCode": "%s", "securityType": "Common Stock" }""" name ticker exchCode

    let private mappingRequest (isinText: string) =
        Request.Create().WithPath("/v3/mapping").UsingPost().WithBody(Func<string | null, bool>(fun body -> match body with null -> false | text -> text.Contains isinText))

    /// Serves the listings for one ISIN on the OpenFIGI mapping endpoint.
    let private stubListings (stub: WireMockServer) (isinText: string) (listings: (string * string * string) list) =
        let body = sprintf """[{ "data": [ %s ] }]""" (listings |> List.map listingJson |> String.concat ",")

        stub.Given(mappingRequest isinText).RespondWith(Response.Create().WithStatusCode(200).WithBody(body: string))
        |> ignore

    /// Serves a raw status and body for one ISIN on the OpenFIGI mapping endpoint.
    let private stubListingsRaw (stub: WireMockServer) (isinText: string) (status: int) (body: string) =
        stub.Given(mappingRequest isinText).RespondWith(Response.Create().WithStatusCode(status).WithBody(body))
        |> ignore

    /// Serves a Yahoo chart answer for one symbol.
    let private stubQuote (stub: WireMockServer) (symbol: string) (currency: string) (price: string) =
        let body =
            sprintf """{ "chart": { "result": [ { "meta": { "currency": "%s", "symbol": "%s", "regularMarketPrice": %s } } ], "error": null } }""" currency symbol price

        stub
            .Given(Request.Create().WithPath(sprintf "/v8/finance/chart/%s" symbol).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(body: string))
        |> ignore

    /// Serves a raw status and body for one Yahoo symbol.
    let private stubQuoteRaw (stub: WireMockServer) (symbol: string) (status: int) (body: string) =
        stub
            .Given(Request.Create().WithPath(sprintf "/v8/finance/chart/%s" symbol).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body))
        |> ignore

    let private requestPaths (stub: WireMockServer) =
        stub.LogEntries |> Seq.map (fun entry -> (match Option.ofObj entry.RequestMessage with Some message -> message.Path | None -> "")) |> List.ofSeq

    let private yahooPaths (stub: WireMockServer) =
        requestPaths stub |> List.filter (fun path -> path.StartsWith "/v8/finance/chart/")

    let private sourcesOf (stub: WireMockServer) : SecuritySources =
        let url = stub.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The stub has no URL.")
        { OpenFigiUrl = url; YahooUrl = url }

    /// A bus that records every PriceUpdated it delivers.
    let private recordingBus () =
        let bus = InMemoryBus.create ()
        let received = List<PriceUpdated>()

        bus.subscribe<PriceUpdated, string> (fun _ update ->
            received.Add update
            Ok())

        bus, received

    let private resolved (outcome: Result<Security, SecurityError>) =
        match outcome with
        | Ok security -> security
        | Error error -> failwithf "Expected the security to resolve but got: %A" error

    /// Runs one fact against a fresh stub, bus and database.
    let private withServices (body: WireMockServer -> MessageBus -> List<PriceUpdated> -> Connection -> unit) =
        let connection, cleanup = tempDatabase ()
        use stub = WireMockServer.Start()
        let bus, received = recordingBus ()

        try
            body stub bus received connection
        finally
            cleanup ()

    [<Fact>]
    let ``resolve fetches the primary listing, stores it and sends one price update`` () =
        withServices (fun stub bus received connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "UW"; "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"

            let security = Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved

            Assert.Equal("APPLE INC", security.Name)
            Assert.Equal(USD, security.Currency)
            Assert.Equal(Price.parse "231.45", Ok security.Price)
            Assert.Equal(today, security.PricedOn)
            Assert.Equal(Some security, Securities.read (Connection.readDatabase connection) (isin apple))
            Assert.Equal(1, received.Count)
            Assert.Equal<string list>([ "/v8/finance/chart/AAPL" ], yahooPaths stub))

    [<Fact>]
    let ``a second resolve of a stored ISIN makes no request and sends no event`` () =
        withServices (fun stub bus received connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"

            let first = Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved
            let requestsBefore = stub.LogEntries |> Seq.length

            let second = Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved

            Assert.Equal(first, second)
            Assert.Equal(requestsBefore, stub.LogEntries |> Seq.length)
            Assert.Equal(1, received.Count))

    [<Fact>]
    let ``a Swedish share class is quoted under its Stockholm symbol`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub "SE0000115446" [ "VOLVO AB-B SHS", "VOLV/B", "SS" ]
            stubQuote stub "VOLV-B.ST" "SEK" "250.5"

            let security = Securities.resolve (sourcesOf stub) bus connection (isin "SE0000115446") |> resolved

            Assert.Equal(SEK, security.Currency)
            Assert.Equal<string list>([ "/v8/finance/chart/VOLV-B.ST" ], yahooPaths stub))

    [<Fact>]
    let ``a pence quote is converted to pounds`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub "GB0002634946" [ "BAE SYSTEMS PLC", "BA/", "LN" ]
            stubQuote stub "BA-.L" "GBp" "1234.5"

            let security = Securities.resolve (sourcesOf stub) bus connection (isin "GB0002634946") |> resolved

            Assert.Equal(GBP, security.Currency)
            Assert.Equal(Price.parse "12.345", Ok security.Price))

    [<Fact>]
    let ``an unsupported quote currency stores nothing`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "NOK" "231.45"

            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin apple)

            Assert.Equal(Error(UnsupportedCurrency(isin apple, "NOK")), outcome)
            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple)))

    [<Fact>]
    let ``an identifier the listing service does not know is not found`` () =
        withServices (fun stub bus _ connection ->
            stubListingsRaw stub apple 200 """[{ "warning": "No identifier found." }]"""

            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin apple)

            Assert.Equal(Error(NotFound(isin apple)), outcome))

    [<Fact>]
    let ``an ISIN prefix without a home exchange is not found and calls no service`` () =
        withServices (fun stub bus _ connection ->
            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin "IE00B4L5Y983")

            Assert.Equal(Error(NotFound(isin "IE00B4L5Y983")), outcome)
            Assert.Empty(yahooPaths stub))

    [<Fact>]
    let ``a listing without the home exchange is not found`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "UW" ]

            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin apple)

            Assert.Equal(Error(NotFound(isin apple)), outcome)
            Assert.Empty(yahooPaths stub))

    [<Fact>]
    let ``a failing listing service reports FetchFailed and stores nothing`` () =
        withServices (fun stub bus _ connection ->
            stubListingsRaw stub apple 500 "boom"

            match Securities.resolve (sourcesOf stub) bus connection (isin apple) with
            | Error(FetchFailed(failed, _)) -> Assert.Equal(isin apple, failed)
            | other -> failwithf "Expected FetchFailed but got: %A" other

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple)))

    [<Fact>]
    let ``a throttled quote service reports Throttled`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuoteRaw stub "AAPL" 429 "slow down"

            Assert.Equal(Error(Throttled(isin apple)), Securities.resolve (sourcesOf stub) bus connection (isin apple))
            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple)))

    [<Fact>]
    let ``a quote without a price reports ParseFailed`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuoteRaw stub "AAPL" 200 "{}"

            match Securities.resolve (sourcesOf stub) bus connection (isin apple) with
            | Error(ParseFailed(failed, _)) -> Assert.Equal(isin apple, failed)
            | other -> failwithf "Expected ParseFailed but got: %A" other

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple)))

    [<Fact>]
    let ``a failing price subscriber rolls the security back`` () =
        withServices (fun stub _ _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"

            let bus = InMemoryBus.create ()
            bus.subscribe<PriceUpdated, string> (fun _ _ -> Error "refused")

            match Securities.resolve (sourcesOf stub) bus connection (isin apple) with
            | Error(BusFailed(messageType, _)) -> Assert.Equal(typeof<PriceUpdated>, messageType)
            | other -> failwithf "Expected BusFailed but got: %A" other

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple)))
