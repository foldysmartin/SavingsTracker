namespace SavingsTracker.Tests

open System
open System.Collections.Concurrent
open System.Text.Json
open WireMock
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Securities

/// What the tests that look up securities share.
module SecurityServices =
    /// Both services at one address, with a timeout long enough that no answer from a local stub
    /// reaches it, for tests that are not about the timeout.
    let sourcesAt (url: string) : SecuritySources =
        { OpenFigiUrl = url; YahooUrl = url; Timeout = TimeSpan.FromSeconds 30.0 }

    /// A chart answer with the meta object and the daily close. An earlier close comes before it and
    /// a day without a trade after it.
    let chartAnswer (meta: string) (close: string) : string =
        sprintf
            """{ "chart": { "result": [ { "meta": %s, "indicators": { "quote": [ { "close": [ 1, %s, null ] } ] } } ], "error": null } }"""
            meta
            close

/// A stand-in for the listing service (OpenFIGI) and the quote service (Yahoo). Every ISIN has a
/// listing on every exchange a primary listing is taken from and a price of 100 SEK, unless a
/// scenario says otherwise, so no scenario reaches the real network.
type SecuritiesStub() =
    let server = WireMockServer.Start()
    let unlisted = ConcurrentDictionary<string, bool>()
    let unpriced = ConcurrentDictionary<string, bool>()
    let prices = ConcurrentDictionary<string, string>()
    let currencies = ConcurrentDictionary<string, string>()
    let marketPrices = ConcurrentDictionary<string, string>()
    let securityTypes = ConcurrentDictionary<string, string>()
    let longNames = ConcurrentDictionary<string, string>()

    let exchangeCodes = [ "US"; "LN"; "GR"; "IM"; "NA"; "SM"; "SS"; "GY"; "FP"; "FH" ]

    let textOf (value: string | null) = value |> Option.ofObj |> Option.defaultValue ""

    /// The ISINs one mapping request asks about, in order.
    let isinsOf (body: string) : string list =
        use document = JsonDocument.Parse body

        [ for job in document.RootElement.EnumerateArray() -> textOf (job.GetProperty("idValue").GetString()) ]

    /// The ticker is the ISIN itself, so the quote request names the security it is for.
    let listingsOf (isin: string) : string =
        if unlisted.ContainsKey isin then
            """{ "warning": "No identifier found." }"""
        else
            exchangeCodes
            |> List.map (fun code ->
                let securityType =
                    match securityTypes.TryGetValue isin with
                    | true, kind -> sprintf """, "securityType": "%s" """ kind
                    | false, _ -> ""

                sprintf """{ "name": "%s NAME", "ticker": "%s", "exchCode": "%s"%s }""" isin isin code securityType)
            |> String.concat ","
            |> sprintf """{ "data": [ %s ] }"""

    let mapping (request: IRequestMessage) : string =
        isinsOf (textOf request.Body) |> List.map listingsOf |> String.concat "," |> sprintf "[%s]"

    /// The ISIN a quote path is for: its symbol without the exchange suffix.
    let quotedIsin (path: string) : string =
        path.Substring(path.LastIndexOf '/' + 1).Split('.').[0]

    let quote (request: IRequestMessage) : string =
        let isin = quotedIsin request.Path

        let longName =
            match longNames.TryGetValue isin with
            | true, name -> sprintf """, "longName": "%s" """ name
            | false, _ -> ""

        if unpriced.ContainsKey isin then
            sprintf """{ "chart": { "result": [ { "meta": { "currency": null%s } } ], "error": null } }""" longName
        else
            let close =
                match prices.TryGetValue isin with
                | true, changed -> changed
                | false, _ -> "100"

            let marketPrice =
                match marketPrices.TryGetValue isin with
                | true, stale -> stale
                | false, _ -> close

            let currency =
                match currencies.TryGetValue isin with
                | true, quoted -> quoted
                | false, _ -> "SEK"

            let meta = sprintf """{ "currency": "%s", "regularMarketPrice": %s%s }""" currency marketPrice longName
            SecurityServices.chartAnswer meta close

    /// Every request received, oldest first.
    let requests () : IRequestMessage list =
        [
            for entry in server.LogEntries |> Seq.sortBy (fun entry -> entry.RequestMessage |> Option.ofObj |> Option.map (fun message -> message.DateTime)) do
                match Option.ofObj entry.RequestMessage with
                | Some message -> yield message
                | None -> ()
        ]

    do
        server
            .Given(Request.Create().WithPath("/v3/mapping").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Func<IRequestMessage, string>(mapping)))

        server
            .Given(
                Request.Create()
                    .WithPath(Func<string, bool>(fun path -> path.StartsWith("/v8/finance/chart/", StringComparison.Ordinal)))
                    .UsingGet()
            )
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Func<IRequestMessage, string>(quote)))

    /// The base address both services are served from.
    member _.Url =
        server.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The securities stub has no URL.")

    /// Makes the listing service report that it knows no listing for the ISIN.
    member _.CannotFind(isin: string) = unlisted.[isin] <- true

    /// Lets the listing service know the ISIN again.
    member _.CanFind(isin: string) = unlisted.TryRemove isin |> ignore

    /// Makes the quote service know the ISIN's symbol but have neither a price nor a currency.
    member _.WithoutQuote(isin: string) = unpriced.[isin] <- true

    /// Makes the quote service answer the ISIN with another price.
    member _.Quotes(isin: string, price: string) = prices.[isin] <- price

    /// Makes the quote service report a market price for the ISIN that differs from its daily close.
    member _.ReportsMarketPrice(isin: string, price: string) = marketPrices.[isin] <- price

    /// Makes the quote service answer the ISIN's price in the currency.
    member _.QuotesIn(isin: string, currency: string) = currencies.[isin] <- currency

    /// Makes the listing service report the security type of the ISIN's listings. Left out by default.
    member _.HasSecurityType(isin: string, securityType: string) = securityTypes.[isin] <- securityType

    /// Makes the quote service report the ISIN's long name. Left out by default.
    member _.HasLongName(isin: string, longName: string) = longNames.[isin] <- longName

    /// Makes the quote service answer the ISIN's quote with the status.
    member _.QuoteFails(isin: string, status: int) =
        let symbol = "/v8/finance/chart/" + isin

        let namesIsin =
            Func<string, bool>(fun path ->
                path = symbol || path.StartsWith(symbol + ".", StringComparison.Ordinal))

        server
            .Given(Request.Create().WithPath(namesIsin).UsingGet())
            .AtPriority(-1)
            .RespondWith(Response.Create().WithStatusCode(status))

    /// Makes both services answer every request with the status.
    member _.Fail(status: int) =
        server.ResetMappings()

        server.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(status))

    /// The number of requests both services have received.
    member _.RequestCount = server.LogEntries.Count

    /// The ISINs the listing service was asked about, oldest first.
    member _.ListedIsins: string list =
        requests ()
        |> List.filter (fun request -> request.Path = "/v3/mapping")
        |> List.collect (fun request -> isinsOf (textOf request.Body))

    /// The ISINs the quote service was asked about, oldest first.
    member _.QuotedIsins: string list =
        requests ()
        |> List.filter (fun request -> request.Path <> "/v3/mapping")
        |> List.map (fun request -> quotedIsin request.Path)
