namespace SavingsTracker.Tests

open System
open System.IO
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading.Tasks
open global.Xunit
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging
open SavingsTracker.Avanza.Import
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

    /// Serves one batched mapping request: the stub answers any request that names the first ISIN
    /// with one result per entry, in order.
    let private stubListingBatch (stub: WireMockServer) (entries: (string * (string * string * string) list) list) =
        let body =
            entries
            |> List.map (fun (_, listings) ->
                sprintf """{ "data": [ %s ] }""" (listings |> List.map listingJson |> String.concat ","))
            |> String.concat ","
            |> sprintf "[%s]"

        stub
            .Given(mappingRequest (fst (List.head entries)))
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(body: string))
        |> ignore

    /// Serves the listings for one ISIN on the OpenFIGI mapping endpoint.
    let private stubListings (stub: WireMockServer) (isinText: string) (listings: (string * string * string) list) =
        stubListingBatch stub [ isinText, listings ]

    /// Serves a raw status and body for one ISIN on the OpenFIGI mapping endpoint.
    let private stubListingsRaw (stub: WireMockServer) (isinText: string) (status: int) (body: string) =
        stub.Given(mappingRequest isinText).RespondWith(Response.Create().WithStatusCode(status).WithBody(body))
        |> ignore

    /// Serves a Yahoo chart answer for one symbol.
    let private stubQuote (stub: WireMockServer) (symbol: string) (currency: string) (price: string) =
        let body =
            SecurityServices.chartAnswer (sprintf """{ "currency": "%s", "symbol": "%s" }""" currency symbol) price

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
        SecurityServices.sourcesAt url

    /// A bus that answers each send with the function and delivers nothing.
    let private busAnswering (answer: objnull -> Result<unit, DatabaseError>) : MessageBus =
        { new MessageBus with
            member _.send<'a> (_: Database) (message: 'a) = answer (box message)
            member _.subscribe<'a, 'error>(_: Database -> 'a -> Result<unit, 'error>) : unit = invalidOp "the stub bus delivers nothing" }

    /// A bus that records every PriceUpdated it is sent.
    let private recordingBus () =
        let received = List<PriceUpdated>()

        let bus =
            busAnswering (fun message ->
                match message with
                | :? PriceUpdated as update -> received.Add update
                | _ -> ()

                Ok())

        bus, received

    let private resolved (outcome: Result<Security, SecurityError>) =
        match outcome with
        | Ok security -> security
        | Error error -> failwithf "Expected the security to resolve but got: %A" error

    /// The price, currency and price day of a security that has a quote.
    let private priced (security: Security) =
        match security.Quote with
        | Priced(price, currency, pricedOn) -> price, currency, pricedOn
        | Unquoted -> failwithf "Expected %A to have a price" security.Isin

    let private priceOf security = let price, _, _ = priced security in price
    let private currencyOf security = let _, currency, _ = priced security in currency
    let private pricedOnOf security = let _, _, pricedOn = priced security in pricedOn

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
            Assert.Equal(USD, currencyOf security)
            Assert.Equal(Price.parse "231.45", Ok(priceOf security))
            Assert.Equal(today, pricedOnOf security)
            Assert.Equal(Some security, Securities.read (Connection.readDatabase connection) (isin apple))
            Assert.Equal(1, received.Count)
            Assert.Equal<string list>([ "/v8/finance/chart/AAPL" ], yahooPaths stub)

            let storedPrices = (Connection.readDatabase connection).query ("select price from se_price", [])
            Assert.Equal<string list>([ "231.450000" ], storedPrices |> List.map (fun row -> string row.["price"])))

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

            Assert.Equal(SEK, currencyOf security)
            Assert.Equal<string list>([ "/v8/finance/chart/VOLV-B.ST" ], yahooPaths stub))

    [<Fact>]
    let ``a pence quote is converted to pounds`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub "GB0002634946" [ "BAE SYSTEMS PLC", "BA/", "LN" ]
            stubQuote stub "BA-.L" "GBp" "1234.5"

            let security = Securities.resolve (sourcesOf stub) bus connection (isin "GB0002634946") |> resolved

            Assert.Equal(GBP, currencyOf security)
            Assert.Equal(Price.parse "12.345", Ok(priceOf security)))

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
    let ``an ISIN prefix without an exchange list is not found and calls no service`` () =
        withServices (fun stub bus _ connection ->
            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin "JP3633400001")

            Assert.Equal(Error(NotFound(isin "JP3633400001")), outcome)
            Assert.Empty(stub.LogEntries))

    [<Fact>]
    let ``a listing on none of the listed exchanges is not found`` () =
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

    /// Resolves Apple with a short timeout while the service holds back its answer to the request, and
    /// checks that the resolve fails in time and leaves nothing behind.
    let private assertTimesOut (heldRequest: IRequestBuilder) (stub: WireMockServer) (connection: Connection) =
        let arrived = TaskCompletionSource()
        let released = TaskCompletionSource()

        let holdBack () =
            arrived.TrySetResult() |> ignore
            released.Task.Wait(TimeSpan.FromSeconds 30.0) |> ignore
            ""

        stub.Given(heldRequest).RespondWith(Response.Create().WithStatusCode(200).WithBody(fun _ -> holdBack ()))
        |> ignore

        let sent = List<objnull>()

        let bus =
            busAnswering (fun message ->
                sent.Add message
                Ok())

        let sources = { sourcesOf stub with Timeout = TimeSpan.FromSeconds 1.0 }

        try
            let resolve = Task.Run(fun () -> Securities.resolve sources bus connection (isin apple))

            // Far more than the timeout, and far less than the service holds its answer back.
            Assert.True(resolve.Wait(TimeSpan.FromSeconds 10.0), "The resolve ignored the timeout.")
            Assert.True(arrived.Task.IsCompleted, "The service did not receive the request it holds back.")

            match resolve.Result with
            | Error(FetchFailed(failed, reason)) ->
                Assert.Equal(isin apple, failed)
                Assert.NotEmpty reason
            | other -> failwithf "Expected FetchFailed but got: %A" other

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin apple))
            Assert.Empty sent
        finally
            released.SetResult()

    [<Fact>]
    let ``a listing service that does not answer within the timeout is a failed fetch and stores and sends nothing`` () =
        withServices (fun stub _ _ connection -> assertTimesOut (mappingRequest apple) stub connection)

    [<Fact>]
    let ``a quote service that does not answer within the timeout is a failed fetch and stores and sends nothing`` () =
        withServices (fun stub _ _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            assertTimesOut (Request.Create().WithPath("/v8/finance/chart/AAPL").UsingGet()) stub connection)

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

    [<Theory>]
    [<InlineData("{}")>]
    [<InlineData("[]")>]
    let ``a listing answer that does not hold one entry per ISIN says so`` (answer: string) =
        withServices (fun stub bus _ connection ->
            stubListingsRaw stub apple 200 answer

            let outcome = Securities.resolve (sourcesOf stub) bus connection (isin apple)

            Assert.Equal(Error(ParseFailed(isin apple, "the listing answer does not match the request")), outcome))

    [<Fact>]
    let ``the listing service is asked for the ISIN`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore

            let bodies =
                stub.LogEntries
                |> Seq.choose (fun entry -> Option.ofObj entry.RequestMessage)
                |> Seq.filter (fun message -> message.Path = "/v3/mapping")
                |> Seq.map (fun message -> string message.Body)

            Assert.Equal<string>("""[{"idType":"ID_ISIN","idValue":"US0378331005"}]""", Assert.Single bodies))

    [<Fact>]
    let ``an entry without a listing array is not found`` () =
        withServices (fun stub bus _ connection ->
            stubListingsRaw stub apple 200 """[{ "data": null }]"""

            Assert.Equal(Error(NotFound(isin apple)), Securities.resolve (sourcesOf stub) bus connection (isin apple)))

    [<Fact>]
    let ``a security type and long name that are not text are left out`` () =
        withServices (fun stub bus _ connection ->
            stubListingsRaw stub apple 200 """[{ "data": [ { "name": "APPLE INC", "ticker": "AAPL", "exchCode": "US", "securityType": 7 } ] }]"""
            stubQuoteRaw stub "AAPL" 200 (SecurityServices.chartAnswer """{ "currency": "USD", "longName": 7 }""" "231.45")

            let security = Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved

            Assert.Equal("APPLE INC", security.Name)
            Assert.Equal(None, security.Category))

    /// A bus that answers the first send as given and accepts every later one.
    let private busAnsweringFirst (first: unit -> Result<unit, DatabaseError>) =
        let mutable answered = false

        busAnswering (fun _ ->
            if answered then
                Ok()
            else
                answered <- true
                first ())

    /// Resolves twice: the failed attempt must leave nothing open that keeps the next one from writing.
    let private assertResolvesAfterFailure (reason: string) (bus: MessageBus) =
        withServices (fun stub _ _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            let resolve () = Securities.resolve (sourcesOf stub) bus connection (isin apple)

            match resolve () with
            | Error error -> Assert.Contains(reason, sprintf "%A" error)
            | Ok security -> failwithf "Expected the first resolve to fail but got: %A" security

            Assert.Equal(Price.parse "231.45", Ok(resolve () |> resolved |> priceOf)))

    [<Fact>]
    let ``a security resolves after its price update was refused`` () =
        busAnsweringFirst (fun () -> Error(DatabaseError "refused")) |> assertResolvesAfterFailure "refused"

    [<Fact>]
    let ``a security resolves after a send threw`` () =
        busAnsweringFirst (fun () -> failwith "broken bus") |> assertResolvesAfterFailure "broken bus"

    [<Fact>]
    let ``a security that cannot be looked up is a failed store and calls no service`` () =
        withServices (fun stub bus _ connection ->
            let work = connection.beginTransaction ()
            work.Database.execute ("drop table se_price; drop table se_security", []) |> ignore
            work.commit ()

            let assertStorageFailed (error: SecurityError) =
                match error with
                | StorageFailed(failed, reason) ->
                    Assert.Equal(isin apple, failed)
                    Assert.Contains("se_security", reason)
                | other -> failwithf "Expected StorageFailed but got: %A" other

            match Securities.resolve (sourcesOf stub) bus connection (isin apple) with
            | Error error -> assertStorageFailed error
            | Ok security -> failwithf "Expected the resolve to fail but got: %A" security

            let report = Securities.refreshPrices (sourcesOf stub) bus connection today [ isin apple ]
            Assert.Single report.Failed |> assertStorageFailed
            Assert.Empty(stub.LogEntries))

    // ----- listing rule -----

    let private irishFund = "IE00B4L5Y983"

    /// Resolves an ISIN whose listing answer holds the given (ticker, exchange code) entries, with
    /// a quote for the expected symbol, and asserts that only that symbol was quoted.
    let private assertQuotedSymbol (isinText: string) (listings: (string * string) list) (symbol: string) =
        withServices (fun stub bus _ connection ->
            stubListings stub isinText [ for ticker, exchangeCode in listings -> "SOME FUND", ticker, exchangeCode ]
            stubQuote stub symbol "EUR" "100.00"

            Securities.resolve (sourcesOf stub) bus connection (isin isinText) |> resolved |> ignore

            Assert.Equal<string list>([ "/v8/finance/chart/" + symbol ], yahooPaths stub))

    /// The answer lists the least preferred exchange first, so taking its first entry would fail.
    [<Theory>]
    [<InlineData("US0378331005", "US", "AIR")>]
    [<InlineData("CA82509L1076", "US", "AIR")>]
    [<InlineData("KYG875721634", "US", "AIR")>]
    [<InlineData("IE00B4L5Y983", "IM GR LN", "AIR.L")>]
    [<InlineData("IE00B4L5Y983", "IM GR", "AIR.DE")>]
    [<InlineData("IE00B4L5Y983", "IM", "AIR.MI")>]
    [<InlineData("LU0290358497", "IM GR LN", "AIR.L")>]
    [<InlineData("LU0290358497", "IM GR", "AIR.DE")>]
    [<InlineData("LU0290358497", "IM", "AIR.MI")>]
    [<InlineData("XS2115336336", "IM GR LN", "AIR.L")>]
    [<InlineData("XS2115336336", "IM GR", "AIR.DE")>]
    [<InlineData("XS2115336336", "IM", "AIR.MI")>]
    [<InlineData("NL0000235190", "SM NA", "AIR.AS")>]
    [<InlineData("NL0000235190", "SM", "AIR.MC")>]
    [<InlineData("SE0000115446", "SS", "AIR.ST")>]
    [<InlineData("GB0002634946", "LN", "AIR.L")>]
    [<InlineData("DE0007164600", "GY", "AIR.DE")>]
    [<InlineData("FR0000120271", "FP", "AIR.PA")>]
    [<InlineData("FI0009000681", "FH", "AIR.HE")>]
    let ``the most preferred exchange for the ISIN's prefix decides the symbol`` (isinText: string) (exchangeCodes: string) (symbol: string) =
        assertQuotedSymbol isinText [ for exchangeCode in exchangeCodes.Split ' ' -> "AIR", exchangeCode ] symbol

    [<Fact>]
    let ``the first of several listings on one exchange is taken`` () =
        assertQuotedSymbol apple [ "AAPL", "US"; "AAPL2", "US" ] "AAPL"

    [<Fact>]
    let ``slashes and spaces in a ticker become dashes in the symbol`` () =
        assertQuotedSymbol "SE0000115446" [ "AB/C D", "SS" ] "AB-C-D.ST"

    [<Fact>]
    let ``a service address may end with a slash`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            let sources = sourcesOf stub

            Securities.resolve
                { sources with OpenFigiUrl = sources.OpenFigiUrl.TrimEnd '/' + "/"; YahooUrl = sources.YahooUrl.TrimEnd '/' + "/" }
                bus
                connection
                (isin apple)
            |> resolved
            |> ignore

            Assert.Equal<string list>([ "/v3/mapping"; "/v8/finance/chart/AAPL" ], requestPaths stub))

    [<Fact>]
    let ``a Canadian ISIN picks the US listing even when others come first`` () =
        assertQuotedSymbol "CA82509L1076" [ "SHOP", "CN"; "SHOP", "UW"; "SHOP", "US" ] "SHOP"

    [<Fact>]
    let ``a failing quote for the chosen listing does not try the next one`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub irishFund [ "SOME FUND", "SWDA", "LN"; "SOME FUND", "EUNL", "GR" ]
            stubQuoteRaw stub "SWDA.L" 404 "unknown symbol"
            stubQuote stub "EUNL.DE" "EUR" "100.00"

            match Securities.resolve (sourcesOf stub) bus connection (isin irishFund) with
            | Error(FetchFailed(failed, _)) -> Assert.Equal(isin irishFund, failed)
            | other -> failwithf "Expected FetchFailed but got: %A" other

            Assert.Equal<string list>([ "/v8/finance/chart/SWDA.L" ], yahooPaths stub))

    [<Fact>]
    let ``a refresh quotes the same symbol as the resolve`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub irishFund [ "SOME FUND", "EUNL", "GR" ]
            stubQuote stub "EUNL.DE" "EUR" "100.00"
            Securities.resolve (sourcesOf stub) bus connection (isin irishFund) |> resolved |> ignore
            stub.ResetLogEntries()

            let report = Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 1) [ isin irishFund ]

            Assert.Equal<Isin list>([ isin irishFund ], report.Unchanged)
            Assert.Equal<string list>([ "/v8/finance/chart/EUNL.DE" ], requestPaths stub))

    // ----- request headers -----

    [<Fact>]
    let ``every request names the client in its User-Agent`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"

            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore

            let userAgents =
                [
                    for entry in stub.LogEntries do
                        match Option.ofObj entry.RequestMessage with
                        | Some message ->
                            let values =
                                match Option.ofObj message.Headers with
                                | Some headers when headers.ContainsKey "User-Agent" -> String.concat " " headers["User-Agent"]
                                | _ -> ""

                            yield message.Path, values
                        | None -> ()
                ]

            Assert.Equal<(string * string) list>(
                [ "/v3/mapping", "price-client/1.0"; "/v8/finance/chart/AAPL", "price-client/1.0" ],
                userAgents
            ))

    // ----- resolveMany -----

    let private microsoft = "US5949181045"

    let private mappingPosts (stub: WireMockServer) =
        stub.LogEntries
        |> Seq.filter (fun entry ->
            match Option.ofObj entry.RequestMessage with
            | Some message -> message.Path = "/v3/mapping"
            | None -> false)
        |> List.ofSeq

    let private resolvedMany (outcome: Result<Security list, SecurityError list>) =
        match outcome with
        | Ok securities -> securities
        | Error errors -> failwithf "Expected every security to resolve but got: %A" errors

    /// Serves an Apple and a Microsoft listing as one batch, with a quote each.
    let private stubAppleAndMicrosoft (stub: WireMockServer) (first: string) (second: string) =
        let listingOf isinText =
            if isinText = apple then "APPLE INC", "AAPL", "US" else "MICROSOFT CORP", "MSFT", "US"

        stubListingBatch stub [ first, [ listingOf first ]; second, [ listingOf second ] ]
        stubQuote stub "AAPL" "USD" "231.45"
        stubQuote stub "MSFT" "USD" "410.10"

    [<Fact>]
    let ``resolveMany resolves a repeated ISIN once and keeps first-appearance order`` () =
        withServices (fun stub bus received connection ->
            stubAppleAndMicrosoft stub microsoft apple

            let securities =
                Securities.resolveMany (sourcesOf stub) bus connection [ isin microsoft; isin apple; isin microsoft ]
                |> resolvedMany

            Assert.Equal<Isin list>([ isin microsoft; isin apple ], securities |> List.map (fun security -> security.Isin))
            Assert.Equal(2, yahooPaths stub |> List.length)
            Assert.Equal(1, mappingPosts stub |> List.length)
            Assert.Equal(2, received.Count))

    [<Fact>]
    let ``resolveMany sends eleven unstored ISINs as two listing requests`` () =
        withServices (fun stub bus _ connection ->
            let isins = [ for index in 1..11 -> sprintf "US%09d0" index ]
            let tickerOf (isinText: string) = sprintf "T%s" (isinText.Substring(2, 9))

            let batches = List.chunkBySize 10 isins

            for batch in batches do
                stubListingBatch stub [ for isinText in batch -> isinText, [ "SOME CORP", tickerOf isinText, "US" ] ]

            for isinText in isins do
                stubQuote stub (tickerOf isinText) "USD" "10.00"

            let securities = Securities.resolveMany (sourcesOf stub) bus connection (isins |> List.map isin) |> resolvedMany

            Assert.Equal(11, securities.Length)
            Assert.Equal(2, mappingPosts stub |> List.length))

    [<Fact>]
    let ``resolveMany does not send stored ISINs to the listing service`` () =
        withServices (fun stub bus _ connection ->
            stubAppleAndMicrosoft stub apple microsoft
            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore

            // The earlier request named both ISINs; a stub for the remaining one alone is needed.
            stub.Reset()
            stubListings stub microsoft [ "MICROSOFT CORP", "MSFT", "US" ]
            stubQuote stub "MSFT" "USD" "410.10"

            Securities.resolveMany (sourcesOf stub) bus connection [ isin apple; isin microsoft ] |> resolvedMany |> ignore

            let posts = mappingPosts stub
            Assert.Equal(1, posts.Length)

            let body = posts |> List.head |> fun entry -> (match Option.ofObj entry.RequestMessage with Some message -> string message.Body | None -> "")
            Assert.DoesNotContain(apple, body)
            Assert.Contains(microsoft, body))

    [<Fact>]
    let ``resolveMany reports a failing ISIN and keeps the others`` () =
        withServices (fun stub bus received connection ->
            stubListingBatch stub [ apple, [ "APPLE INC", "AAPL", "US" ]; microsoft, [ "MICROSOFT CORP", "MSFT", "US" ] ]
            stubQuote stub "AAPL" "USD" "231.45"
            stubQuoteRaw stub "MSFT" 500 "boom"

            match Securities.resolveMany (sourcesOf stub) bus connection [ isin apple; isin microsoft ] with
            | Error [ FetchFailed(failed, _) ] -> Assert.Equal(isin microsoft, failed)
            | other -> failwithf "Expected a single FetchFailed but got: %A" other

            let database = Connection.readDatabase connection
            Assert.True((Securities.read database (isin apple)).IsSome)
            Assert.Equal(None, Securities.read database (isin microsoft))
            Assert.Equal(1, received.Count))

    // ----- refreshPrices -----

    let private tomorrow = today.AddDays 1

    let private emptyReport =
        { Updated = []; Unchanged = []; AlreadyChecked = []; Unquoted = []; NotAttempted = []; Failed = [] }

    let private priceRows (connection: Connection) =
        Connection.readDatabase connection
        |> fun database -> database.querySingle ("select count(*) as n from se_price", [])
        |> Option.map (fun row -> int (string row.["n"]))
        |> Option.defaultValue 0

    let private resetQuote (stub: WireMockServer) (symbol: string) (price: string) =
        stub.Reset()
        stubQuote stub symbol "USD" price

    [<Fact>]
    let ``refresh reports an unresolved ISIN as not found without any request`` () =
        withServices (fun stub bus _ connection ->
            let report = Securities.refreshPrices (sourcesOf stub) bus connection today [ isin apple ]

            Assert.Equal({ emptyReport with Failed = [ NotFound(isin apple) ] }, report)
            Assert.Empty(stub.LogEntries))

    [<Fact>]
    let ``refresh skips a security already checked on the day`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore
            let requestsBefore = stub.LogEntries |> Seq.length

            let report = Securities.refreshPrices (sourcesOf stub) bus connection today [ isin apple ]

            Assert.Equal({ emptyReport with AlreadyChecked = [ isin apple ] }, report)
            Assert.Equal(requestsBefore, stub.LogEntries |> Seq.length))

    [<Fact>]
    let ``an unchanged price only advances the check date`` () =
        withServices (fun stub bus received connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore

            let first = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin apple ]
            let second = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin apple ]

            Assert.Equal({ emptyReport with Unchanged = [ isin apple ] }, first)
            Assert.Equal({ emptyReport with AlreadyChecked = [ isin apple ] }, second)
            Assert.Equal(1, priceRows connection)
            Assert.Equal(1, received.Count)

            let stored = Securities.read (Connection.readDatabase connection) (isin apple) |> Option.get
            Assert.Equal(today, pricedOnOf stored))

    [<Fact>]
    let ``a changed price is stored for the day and announced once`` () =
        withServices (fun stub bus received connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved |> ignore
            resetQuote stub "AAPL" "240.00"

            let report = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin apple ]

            Assert.Equal({ emptyReport with Updated = [ isin apple ] }, report)
            Assert.Equal<string list>([ "/v8/finance/chart/AAPL" ], requestPaths stub)

            let stored = Securities.read (Connection.readDatabase connection) (isin apple) |> Option.get
            Assert.Equal(Price.parse "240.00", Ok(priceOf stored))
            Assert.Equal(tomorrow, pricedOnOf stored)
            Assert.Equal(2, received.Count)
            Assert.Equal(tomorrow, received[1].PricedOn)
            Assert.Equal(2, priceRows connection))

    [<Fact>]
    let ``a price refreshes after its update was refused`` () =
        withServices (fun stub accepting _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            Securities.resolve (sourcesOf stub) accepting connection (isin apple) |> resolved |> ignore
            resetQuote stub "AAPL" "240.00"

            let bus = busAnsweringFirst (fun () -> Error(DatabaseError "refused"))
            let refresh () = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin apple ]

            Assert.Single((refresh ()).Failed) |> ignore
            Assert.Equal({ emptyReport with Updated = [ isin apple ] }, refresh ()))

    // ----- refresh order and throttling -----

    /// Stubs a listing and a quote for each numbered US security and resolves them all at the
    /// given price, returning their ISINs in ascending order.
    let private resolveNumbered (stub: WireMockServer) bus connection (count: int) (price: string) =
        let isins = [ for index in 1..count -> sprintf "US%09d0" index ]
        stubListingBatch stub [ for isinText in isins -> isinText, [ "SOME CORP", sprintf "T%s" (isinText.Substring(2, 9)), "US" ] ]

        for isinText in isins do
            stubQuote stub (sprintf "T%s" (isinText.Substring(2, 9))) "USD" price

        Securities.resolveMany (sourcesOf stub) bus connection (isins |> List.map isin) |> resolvedMany |> ignore

        isins |> List.map isin

    let private symbolOf (isinValue: Isin) = sprintf "/v8/finance/chart/T%s" ((Isin.value isinValue).Substring(2, 9))

    [<Fact>]
    let ``refresh fetches the securities checked longest ago first`` () =
        withServices (fun stub bus _ connection ->
            let isins = resolveNumbered stub bus connection 3 "10.00"
            let first, second, third = isins[0], isins[1], isins[2]

            // Check the securities on different days so their check dates differ.
            Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 1) [ first ] |> ignore
            Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 2) [ second ] |> ignore
            stub.ResetLogEntries()

            Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 3) [ first; second; third ] |> ignore

            // The third was never refreshed, so it is oldest, then the first, then the second.
            Assert.Equal<string list>([ symbolOf third; symbolOf first; symbolOf second ], requestPaths stub))

    [<Fact>]
    let ``a throttled quote service stops the run and the next run starts with the rest`` () =
        withServices (fun stub bus _ connection ->
            let isins = resolveNumbered stub bus connection 5 "10.00"
            let first, second, third, fourth, fifth = isins[0], isins[1], isins[2], isins[3], isins[4]

            stub.Reset()

            for isinValue in [ first; second; fourth; fifth ] do
                stubQuote stub ((symbolOf isinValue).Replace("/v8/finance/chart/", "")) "USD" "11.00"

            stubQuoteRaw stub ((symbolOf third).Replace("/v8/finance/chart/", "")) 429 "slow down"

            let report = Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 1) isins

            Assert.Equal({ emptyReport with Updated = [ first; second ]; Failed = [ Throttled third ]; NotAttempted = [ fourth; fifth ] }, report)

            let database = Connection.readDatabase connection
            Assert.Equal(Price.parse "11.00", Ok(Securities.read database first |> Option.get |> priceOf))
            Assert.Equal(Price.parse "11.00", Ok(Securities.read database second |> Option.get |> priceOf))
            Assert.Equal(Price.parse "10.00", Ok(Securities.read database third |> Option.get |> priceOf))

            // The next run's first three requests are the three that were left over.
            stub.Reset()

            for isinValue in isins do
                stubQuote stub ((symbolOf isinValue).Replace("/v8/finance/chart/", "")) "USD" "12.00"

            Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 2) isins |> ignore

            Assert.Equal<string list>([ symbolOf third; symbolOf fourth; symbolOf fifth ], requestPaths stub |> List.take 3))

    [<Fact>]
    let ``a failing quote does not stop the run`` () =
        withServices (fun stub bus _ connection ->
            let isins = resolveNumbered stub bus connection 3 "10.00"
            let first, second, third = isins[0], isins[1], isins[2]

            stub.Reset()
            stubQuote stub ((symbolOf first).Replace("/v8/finance/chart/", "")) "USD" "11.00"
            stubQuoteRaw stub ((symbolOf second).Replace("/v8/finance/chart/", "")) 500 "boom"
            stubQuote stub ((symbolOf third).Replace("/v8/finance/chart/", "")) "USD" "11.00"

            let report = Securities.refreshPrices (sourcesOf stub) bus connection (today.AddDays 1) isins

            Assert.Equal<Isin list>([ first; third ], report.Updated)

            match report.Failed with
            | [ FetchFailed(failed, _) ] -> Assert.Equal(second, failed)
            | other -> failwithf "Expected a single FetchFailed but got: %A" other)

    // ----- securities without a quote -----

    let private delisted = "US87901J1051"

    /// What the quote service answers for a symbol it knows but has no price for.
    let private noQuoteBody =
        """{ "chart": { "result": [ { "meta": { "currency": null, "symbol": "TGNA" } } ], "error": null } }"""

    let private stubDelisted (stub: WireMockServer) (quoteBody: string) =
        stubListings stub delisted [ "TEGNA INC", "TGNA", "US" ]
        stubQuoteRaw stub "TGNA" 200 quoteBody

    let private unquotedSecurity = { Isin = isin delisted; Name = "TEGNA INC"; Quote = Unquoted; Category = Some Stocks }

    [<Theory>]
    [<InlineData("""{ "currency": null, "symbol": "TGNA" }""")>]
    [<InlineData("""{ "symbol": "TGNA" }""")>]
    [<InlineData("""{ "currency": null, "regularMarketPrice": null }""")>]
    [<InlineData("""{ "regularMarketPrice": null }""")>]
    let ``a quote with neither price nor currency is stored as unquoted`` (meta: string) =
        withServices (fun stub bus received connection ->
            stubDelisted stub (sprintf """{ "chart": { "result": [ { "meta": %s } ], "error": null } }""" meta)

            let security = Securities.resolve (sourcesOf stub) bus connection (isin delisted) |> resolved

            let database = Connection.readDatabase connection
            Assert.Equal(unquotedSecurity, security)
            Assert.Equal(Some unquotedSecurity, Securities.read database (isin delisted))
            Assert.Equal<Security list>(
                [ unquotedSecurity ],
                Securities.readMany database [ isin delisted ] |> Map.toList |> List.map snd
            )
            Assert.Equal(0, priceRows connection)
            Assert.Empty(received))

    [<Theory>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD", "regularMarketPrice": 12.5 } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": null }, "indicators": { "quote": [ { "close": [ 12.5 ] } ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": [ { "close": [ "12.5" ] } ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": [ { "close": [ null ] } ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": [ {} ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": [] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": {} } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": [ { "close": null } ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": "USD" }, "indicators": { "quote": null } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": { "currency": 7 }, "indicators": { "quote": [ { "close": [ null ] } ] } } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ { "meta": null } ] } }""")>]
    [<InlineData("""{ "chart": { "result": [ {} ] } }""")>]
    [<InlineData("""{ "chart": { "result": [] } }""")>]
    [<InlineData("""{ "chart": { "result": null } }""")>]
    let ``an incomplete quote answer is not taken as unquoted`` (body: string) =
        withServices (fun stub bus _ connection ->
            stubDelisted stub body

            Assert.Equal(
                Error(ParseFailed(isin delisted, "the quote has no currency or price")),
                Securities.resolve (sourcesOf stub) bus connection (isin delisted)
            )

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin delisted)))

    [<Fact>]
    let ``a failing quote answer is not taken as unquoted`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub delisted [ "TEGNA INC", "TGNA", "US" ]
            stubQuoteRaw stub "TGNA" 404 noQuoteBody

            match Securities.resolve (sourcesOf stub) bus connection (isin delisted) with
            | Error(FetchFailed(failed, _)) -> Assert.Equal(isin delisted, failed)
            | other -> failwithf "Expected FetchFailed but got: %A" other

            Assert.Equal(None, Securities.read (Connection.readDatabase connection) (isin delisted)))

    [<Fact>]
    let ``a second resolve of an unquoted security makes no request`` () =
        withServices (fun stub bus _ connection ->
            stubDelisted stub noQuoteBody
            Securities.resolve (sourcesOf stub) bus connection (isin delisted) |> resolved |> ignore
            stub.ResetLogEntries()

            let second = Securities.resolve (sourcesOf stub) bus connection (isin delisted) |> resolved

            Assert.Equal(unquotedSecurity, second)
            Assert.Empty(stub.LogEntries))

    [<Fact>]
    let ``resolveMany returns unquoted securities as resolved`` () =
        withServices (fun stub bus received connection ->
            stubListingBatch stub [ apple, [ "APPLE INC", "AAPL", "US" ]; delisted, [ "TEGNA INC", "TGNA", "US" ] ]
            stubQuote stub "AAPL" "USD" "231.45"
            stubQuoteRaw stub "TGNA" 200 noQuoteBody

            let securities =
                Securities.resolveMany (sourcesOf stub) bus connection [ isin apple; isin delisted ] |> resolvedMany

            Assert.Equal<Isin list>([ isin apple; isin delisted ], securities |> List.map (fun security -> security.Isin))
            Assert.Equal(Unquoted, securities[1].Quote)
            Assert.Equal(1, received.Count))

    [<Fact>]
    let ``refresh never fetches an unquoted security`` () =
        withServices (fun stub bus received connection ->
            stubDelisted stub noQuoteBody
            Securities.resolve (sourcesOf stub) bus connection (isin delisted) |> resolved |> ignore
            stub.ResetLogEntries()

            let sameDay = Securities.refreshPrices (sourcesOf stub) bus connection today [ isin delisted ]
            let nextDay = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin delisted ]

            Assert.Equal({ emptyReport with Unquoted = [ isin delisted ] }, sameDay)
            Assert.Equal({ emptyReport with Unquoted = [ isin delisted ] }, nextDay)
            Assert.Empty(stub.LogEntries)
            Assert.Empty(received))

    [<Fact>]
    let ``a priced security keeps its price when a refresh finds no quote`` () =
        withServices (fun stub bus _ connection ->
            stubListings stub apple [ "APPLE INC", "AAPL", "US" ]
            stubQuote stub "AAPL" "USD" "231.45"
            let security = Securities.resolve (sourcesOf stub) bus connection (isin apple) |> resolved
            stub.Reset()
            stubQuoteRaw stub "AAPL" 200 noQuoteBody

            let report = Securities.refreshPrices (sourcesOf stub) bus connection tomorrow [ isin apple ]

            Assert.Equal<SecurityError list>([ ParseFailed(isin apple, "the quote has no currency or price") ], report.Failed)

            Assert.Equal(Some security, Securities.read (Connection.readDatabase connection) (isin apple)))

    // ----- simultaneous work -----

    let private volvo = "SE0000115446"

    let private volvoCsv =
        """Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
2025-07-15;Köp;8;45,25;-362,00;SEK;;SE0000115446"""

    /// Serves Volvo's listing.
    let private stubVolvo (stub: WireMockServer) =
        stubListings stub volvo [ "VOLVO AB-B SHS", "VOLV/B", "SS" ]

    /// Serves Volvo's quotes once they are released, each in SEK at the price for the request's number.
    let private stubHeldVolvoQuote (stub: WireMockServer) (requests: HeldRequests) (priceFor: int -> int) =
        let answer () =
            SecurityServices.chartAnswer """{ "currency": "SEK" }""" (string (requests.Hold() |> priceFor))

        stub
            .Given(Request.Create().WithPath("/v8/finance/chart/VOLV-B.ST").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(fun _ -> answer ()))
        |> ignore

    /// A price of its own for each request, so a test can tell whose price was stored.
    let private distinctPrice (request: int) = 100 + request

    let private finished (action: Task<'a>) : 'a =
        Assert.True(action.Wait Waiting.limit, "The action did not finish.")
        action.Result

    /// Runs both actions at once and gives back their results. Neither gets its quote before both have
    /// asked for one, so both have read what is stored before either writes.
    let private overlapping (requests: HeldRequests) (first: unit -> 'a) (second: unit -> 'a) : 'a list =
        let running = [ Task.Run first; Task.Run second ]
        requests.WaitForAll()
        requests.Release()
        List.map finished running

    let private countOf (connection: Connection) (table: string) : int =
        (Connection.readDatabase connection).query (sprintf "select 1 from %s" table, []) |> List.length

    [<Fact>]
    let ``two callers resolving one new ISIN at once both get the security, which is stored and announced once`` () =
        withServices (fun stub _ _ connection ->
            use requests = new HeldRequests(2)
            stubVolvo stub
            stubHeldVolvoQuote stub requests distinctPrice
            let sent = ConcurrentQueue<objnull>()

            let bus =
                busAnswering (fun message ->
                    sent.Enqueue message
                    Ok())

            let resolve () = Securities.resolve (sourcesOf stub) bus connection (isin volvo)
            let securities = overlapping requests resolve resolve |> List.map resolved

            let stored = Securities.read (Connection.readDatabase connection) (isin volvo) |> Option.get
            Assert.Equal<Security list>([ stored; stored ], securities)
            Assert.Equal(1, countOf connection "se_security")
            Assert.Equal(1, countOf connection "se_price")

            let price, currency, pricedOn = priced stored

            let expected: objnull list =
                [
                    ({ Isin = isin volvo; Price = price; Currency = currency; PricedOn = pricedOn }: PriceUpdated)
                    ({ Isin = isin volvo; Category = Stocks }: SecurityCategorised)
                ]

            Assert.Equal<objnull list>(expected, List.ofSeq sent)

            // The caller that found the other's security left no unit of work open.
            let work = connection.beginTransaction ()
            work.Database.execute ("delete from se_price", []) |> ignore
            work.commit ())

    /// Creates a savings account in SEK with a name of its own.
    let private newAccount (database: DatabaseFixture) (name: string) : AccountId =
        let accountId = AccountNames().AccountOf name
        database.CreateAccount(accountId, SEK)
        accountId

    // The next three have a database with every module's tables. It is their own, because securities and
    // prices are shared by every account.

    [<Fact>]
    let ``two imports naming one new ISIN at once both store their transactions`` () =
        use tracker = new TrackerDatabase()
        use stub = WireMockServer.Start()
        use requests = new HeldRequests(2)
        let database = DatabaseFixture(lazy tracker)
        stubVolvo stub
        stubHeldVolvoQuote stub requests distinctPrice

        let importInto (accountId: AccountId) () =
            Import.parse (sourcesOf stub) database.Bus database.Connection accountId volvoCsv

        let first, second = newAccount database "First", newAccount database "Second"
        let outcomes = overlapping requests (importInto first) (importInto second)

        for outcome in outcomes do
            match outcome with
            | Ok written -> Assert.Equal(1, written)
            | Error errors -> failwithf "Expected the import to succeed but got: %A" errors

        Assert.Equal(1, countOf database.Connection "se_security")

    /// A savings account that holds eight Volvo shares, stored today at 100 SEK, in a database of its own.
    type private HeldVolvo() =
        let tracker = new TrackerDatabase()
        let stub = WireMockServer.Start()
        let database = DatabaseFixture(lazy tracker)
        let accountId = newAccount database "Refreshed"
        let announced = ConcurrentQueue<Price>()

        do
            stubVolvo stub
            stubQuote stub "VOLV-B.ST" "SEK" "100"
            Assert.Equal(Ok 1, Import.parse (sourcesOf stub) database.Bus database.Connection accountId volvoCsv)
            stub.Reset()

        /// The scenario's bus, which also records the prices it is sent.
        let bus =
            { new MessageBus with
                member _.send<'a> (work: Database) (message: 'a) =
                    match box message with
                    | :? PriceUpdated as update -> announced.Enqueue update.Price
                    | _ -> ()

                    database.Bus.send work message

                member _.subscribe<'a, 'error>(handler: Database -> 'a -> Result<unit, 'error>) : unit =
                    database.Bus.subscribe handler }

        member _.Stub = stub

        /// Refreshes Volvo's price as of tomorrow.
        member _.Refresh() : RefreshReport =
            Securities.refreshPrices (sourcesOf stub) bus database.Connection tomorrow [ isin volvo ]

        /// Checks the prices announced, in order, and that the last one is tomorrow's only price and
        /// the one the overview values the account at.
        member _.AssertAnnounced(expected: int list) =
            let prices = expected |> List.map (fun price -> Price.parse (string price) |> Result.defaultWith failwith)
            Assert.Equal<Price list>(prices, List.ofSeq announced)

            // Today's price and tomorrow's.
            Assert.Equal(2, countOf database.Connection "se_price")
            let stored = Securities.read database.ReadDatabase (isin volvo) |> Option.get
            Assert.Equal(Priced(List.last prices, SEK, tomorrow), stored.Quote)

            MessageQueue.waitUntilHandled database.Connection
            Assert.Empty(MessageQueue.errors database.Connection)

            match OverviewReading.caughtUp database.ReadDatabase accountId with
            | SavingsTracker.Accounts.Account.Savings account ->
                let position = Assert.Single account.Securities
                Assert.Equal(8m * decimal (List.last expected), Money.value position.CurrentValue.InAccountCurrency)
            | other -> failwithf "Expected a savings account but got: %A" other

        interface IDisposable with
            member _.Dispose() =
                stub.Dispose()
                (tracker :> IDisposable).Dispose()

    let private updatedReport = { emptyReport with Updated = [ isin volvo ] }

    [<Fact>]
    let ``two overlapping refreshes that fetch one new price store and announce it once`` () =
        use held = new HeldVolvo()
        use requests = new HeldRequests(2)
        stubHeldVolvoQuote held.Stub requests (fun _ -> 110)

        let reports = overlapping requests held.Refresh held.Refresh

        held.AssertAnnounced [ 110 ]

        // Which of the two saves first is up to the threads.
        Assert.Equal<Set<Isin list * Isin list>>(
            Set.ofList [ [ isin volvo ], []; [], [ isin volvo ] ],
            reports |> List.map (fun report -> report.Updated, report.Unchanged) |> Set.ofList
        )

    [<Fact>]
    let ``a refresh that fetches the price it started from replaces one stored in the meantime`` () =
        use held = new HeldVolvo()
        use requests = new HeldRequests(1)
        stubHeldVolvoQuote held.Stub requests (fun _ -> 100)
        let slow = Task.Run held.Refresh
        requests.WaitForAll()

        // The slow refresh has read 100 and waits for its quote.
        held.Stub.Reset()
        stubQuote held.Stub "VOLV-B.ST" "SEK" "110"
        Assert.Equal(updatedReport, held.Refresh())

        requests.Release()
        Assert.Equal(updatedReport, finished slow)
        held.AssertAnnounced [ 110; 100 ]

    /// Runs the check on a stored security while another unit of work holds the write lock.
    let private assertPassesWhileLocked (check: SecuritySources -> MessageBus -> Connection -> unit) =
        withServices (fun stub bus _ connection ->
            stubVolvo stub
            stubQuote stub "VOLV-B.ST" "SEK" "100"
            Securities.resolve (sourcesOf stub) bus connection (isin volvo) |> resolved |> ignore
            let writing = connection.beginTransaction ()

            try
                let checking = Task.Run(fun () -> check (sourcesOf stub) bus connection)

                // Far less than the 30 seconds a second unit of work waits for the lock.
                Assert.True(checking.Wait(TimeSpan.FromSeconds 10.0), "The action waited for the write lock.")
            finally
                writing.rollback ())

    [<Fact>]
    let ``a stored security resolves while another unit of work holds the write lock`` () =
        assertPassesWhileLocked (fun sources bus connection ->
            let security = Securities.resolve sources bus connection (isin volvo) |> resolved
            Assert.Equal(Price.parse "100", Ok(priceOf security)))

    [<Fact>]
    let ``a refresh looks up its securities while another unit of work holds the write lock`` () =
        assertPassesWhileLocked (fun sources bus connection ->
            let report = Securities.refreshPrices sources bus connection today [ isin volvo ]
            Assert.Equal({ emptyReport with AlreadyChecked = [ isin volvo ] }, report))
