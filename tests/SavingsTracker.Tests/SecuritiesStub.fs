namespace SavingsTracker.Tests

open System
open System.Collections.Concurrent
open System.Text.Json
open WireMock
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders

/// A stand-in for the listing service (OpenFIGI) and the quote service (Yahoo). Every ISIN has a
/// listing on every exchange a primary listing is taken from and a price of 100 SEK, unless a
/// scenario says otherwise, so no scenario reaches the real network.
type SecuritiesStub() =
    let server = WireMockServer.Start()
    let unlisted = ConcurrentDictionary<string, bool>()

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
            |> List.map (fun code -> sprintf """{ "name": "%s NAME", "ticker": "%s", "exchCode": "%s" }""" isin isin code)
            |> String.concat ","
            |> sprintf """{ "data": [ %s ] }"""

    let mapping (request: IRequestMessage) : string =
        isinsOf (textOf request.Body) |> List.map listingsOf |> String.concat "," |> sprintf "[%s]"

    let quote (_: IRequestMessage) : string =
        """{ "chart": { "result": [ { "meta": { "currency": "SEK", "regularMarketPrice": 100 } } ], "error": null } }"""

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

    /// The number of requests both services have received.
    member _.RequestCount = server.LogEntries.Count
